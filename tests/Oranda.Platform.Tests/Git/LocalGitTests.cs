using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Transfer.Copy.ExternalLoad;
using Oranda.Platform.Git;

namespace Oranda.Platform.Tests.Git;

// 가짜 실행기만 쓴다(실제 git 을 띄우지 않는다). 저장소 확인은 파일 시스템의 .git 만 보므로 임시 폴더에 .git 을 만들어 둔다.
public sealed class LocalGitTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "oranda-git-" + Guid.NewGuid().ToString("N"));

    private readonly string _repo;

    private readonly string _plain;

    public LocalGitTests()
    {
        _repo = Path.Combine(_root, "repo", "SQL");
        _plain = Path.Combine(_root, "plain", "SQL");
        Directory.CreateDirectory(Path.Combine(_repo, ".git"));
        Directory.CreateDirectory(_plain);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private sealed class FakeRunner(Func<ExternalProcessStart, ExternalProcessResult> reply) : IExternalProcessRunner
    {
        public List<ExternalProcessStart> Calls { get; } = [];

        public Task<ExternalProcessResult> RunAsync(ExternalProcessStart start, CancellationToken ct)
        {
            Calls.Add(start);
            return Task.FromResult(reply(start));
        }
    }

    private static ExternalProcessResult Ok(string output = "") => new(0, output, "");

    [Fact]
    public async Task Commit_skips_when_clean()
    {
        var runner = new FakeRunner(_ => Ok(""));
        var result = await new LocalGit(runner).CommitAllAsync(_repo, "m", "a", CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Single(runner.Calls);
        Assert.Equal(["status", "--porcelain"], runner.Calls[0].Arguments);
    }

    [Fact]
    public async Task Commit_passes_identity_without_global_config()
    {
        var runner = new FakeRunner(s => Ok(s.Arguments[0] == "status" ? " M a.md" : ""));
        var result = await new LocalGit(runner).CommitAllAsync(_repo, "register: 지난달", "홍길동", CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Equal(3, runner.Calls.Count);
        Assert.Equal(["add", "-A"], runner.Calls[1].Arguments);
        Assert.Equal(
            ["-c", "user.name=홍길동", "-c", "user.email=oranda@localhost", "-c", "commit.gpgsign=false", "commit", "-m", "register: 지난달"],
            runner.Calls[2].Arguments);
        Assert.All(runner.Calls, c => Assert.Equal(_repo, c.WorkingDirectory));
        Assert.All(runner.Calls, c => Assert.Equal("git", c.FileName));
    }

    [Fact]
    public async Task Missing_git_returns_message()
    {
        var runner = new ThrowingRunner();
        var result = await new LocalGit(runner).CommitAllAsync(_repo, "m", "a", CancellationToken.None);
        Assert.False(result.Ok);
        Assert.StartsWith("git 을 찾을 수 없습니다", result.Message);
    }

    [Fact]
    public async Task Failed_commit_returns_last_stderr_line()
    {
        var runner = new FakeRunner(s => s.Arguments.Contains("commit")
            ? new ExternalProcessResult(1, "", "hint: one\nfatal: boom\n")
            : Ok(s.Arguments[0] == "status" ? "?? x" : ""));
        var result = await new LocalGit(runner).CommitAllAsync(_repo, "m", "a", CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Equal("fatal: boom", result.Message);
    }

    [Fact]
    public async Task Timeout_is_failure()
    {
        var runner = new FakeRunner(_ => new ExternalProcessResult(-1, "", "", TimedOut: true));
        var result = await new LocalGit(runner).ResetHardAsync(_repo, CancellationToken.None);
        Assert.False(result.Ok);
    }

    [Fact]
    public async Task Reset_runs_reset_then_clean()
    {
        var runner = new FakeRunner(_ => Ok());
        var result = await new LocalGit(runner).ResetHardAsync(_repo, CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Equal(["reset", "--hard", "HEAD"], runner.Calls[0].Arguments);
        Assert.Equal(["clean", "-fd"], runner.Calls[1].Arguments);
    }

    [Fact]
    public async Task No_terminal_prompt_and_timeout()
    {
        var runner = new FakeRunner(_ => Ok());
        await new LocalGit(runner).ResetHardAsync(_repo, CancellationToken.None);
        Assert.All(runner.Calls, c =>
        {
            Assert.Equal("0", c.Environment["GIT_TERMINAL_PROMPT"]);
            Assert.Equal(TimeSpan.FromSeconds(60), c.Timeout);
        });
    }

    [Fact]
    public async Task Init_runs_init_then_commits()
    {
        var runner = new FakeRunner(s =>
        {
            if (s.Arguments[0] == "init") Directory.CreateDirectory(Path.Combine(_plain, ".git")); // 진짜 git init 처럼 .git 을 만든다
            return Ok(s.Arguments[0] == "status" ? "?? index.md" : "");
        });
        var result = await new LocalGit(runner).InitAsync(_plain, CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Equal(["init"], runner.Calls[0].Arguments);
        Assert.Contains("user.name=oranda", runner.Calls[^1].Arguments);
        Assert.Contains("init SQL wiki", runner.Calls[^1].Arguments);
    }

    [Fact]
    public async Task UserName_trims_or_null()
    {
        var good = new FakeRunner(_ => Ok("  홍길동\n"));
        Assert.Equal("홍길동", await new LocalGit(good).UserNameAsync(CancellationToken.None));
        Assert.Equal(["config", "--global", "user.name"], good.Calls[0].Arguments);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), good.Calls[0].WorkingDirectory);

        var empty = new FakeRunner(_ => Ok("\n"));
        Assert.Null(await new LocalGit(empty).UserNameAsync(CancellationToken.None));
        var failed = new FakeRunner(_ => new ExternalProcessResult(1, "", "x"));
        Assert.Null(await new LocalGit(failed).UserNameAsync(CancellationToken.None));
        Assert.Null(await new LocalGit(new ThrowingRunner()).UserNameAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Every_call_sets_a_ceiling_at_the_parent_and_drops_inherited_git_dir()
    {
        var runner = new FakeRunner(s => Ok(s.Arguments[0] == "status" ? " M a.md" : ""));
        var git = new LocalGit(runner);
        await git.CommitAllAsync(_repo, "m", "a", CancellationToken.None);
        await git.ResetHardAsync(_repo, CancellationToken.None);
        await git.RestoreAsync(_repo, "queries", CancellationToken.None);

        Assert.All(runner.Calls, c =>
        {
            Assert.Equal(Path.GetDirectoryName(Path.GetFullPath(_repo)), c.Environment["GIT_CEILING_DIRECTORIES"]);
            Assert.True(c.Environment.ContainsKey("GIT_DIR"));
            Assert.Null(c.Environment["GIT_DIR"]);
            Assert.Null(c.Environment["GIT_WORK_TREE"]);
        });
    }

    [Fact]
    public async Task Init_also_gets_the_ceiling()
    {
        var runner = new FakeRunner(_ => Ok());
        await new LocalGit(runner).InitAsync(_plain, CancellationToken.None);
        Assert.Equal(Path.GetDirectoryName(Path.GetFullPath(_plain)), runner.Calls[0].Environment["GIT_CEILING_DIRECTORIES"]);
    }

    [Fact]
    public async Task Folder_without_git_never_runs_add_commit_reset_or_restore()
    {
        var runner = new FakeRunner(_ => Ok(" M a.md"));
        var git = new LocalGit(runner);

        var commit = await git.CommitAllAsync(_plain, "m", "a", CancellationToken.None);
        var reset = await git.ResetHardAsync(_plain, CancellationToken.None);
        var restore = await git.RestoreAsync(_plain, "queries", CancellationToken.None);

        Assert.Empty(runner.Calls);
        Assert.False(commit.Ok);
        Assert.False(reset.Ok);
        Assert.False(restore.Ok);
        Assert.Equal(LocalGit.NotRepository, commit.Message);
        Assert.False(await git.IsRepositoryAsync(_plain));
        Assert.True(await git.IsRepositoryAsync(_repo));
    }

    [Fact]
    public async Task Git_file_of_a_worktree_counts_as_repository()
    {
        var worktree = Path.Combine(_root, "wt", "SQL");
        Directory.CreateDirectory(worktree);
        File.WriteAllText(Path.Combine(worktree, ".git"), "gitdir: /example/repo/.git/worktrees/wt\n");
        Assert.True(await new LocalGit(new FakeRunner(_ => Ok())).IsRepositoryAsync(worktree));
    }

    [Fact]
    public async Task Restore_checks_out_then_cleans_only_that_path()
    {
        var runner = new FakeRunner(_ => Ok());
        var result = await new LocalGit(runner).RestoreAsync(_repo, "queries", CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Equal(["checkout", "HEAD", "--", "queries"], runner.Calls[0].Arguments);
        Assert.Equal(["clean", "-fd", "--", "queries"], runner.Calls[1].Arguments);
    }

    [Fact]
    public async Task Restore_stops_when_checkout_fails()
    {
        var runner = new FakeRunner(_ => new ExternalProcessResult(1, "", "error: pathspec 'queries' did not match"));
        var result = await new LocalGit(runner).RestoreAsync(_repo, "queries", CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Single(runner.Calls);
    }

    private sealed class ThrowingRunner : IExternalProcessRunner
    {
        public Task<ExternalProcessResult> RunAsync(ExternalProcessStart start, CancellationToken ct) =>
            throw new ExternalProcessException("no git");
    }
}
