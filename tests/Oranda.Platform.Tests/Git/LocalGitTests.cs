using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Transfer.Copy.ExternalLoad;
using Oranda.Platform.Git;

namespace Oranda.Platform.Tests.Git;

// 가짜 실행기만 쓴다(실제 git 을 띄우지 않는다).
public class LocalGitTests
{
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
        var result = await new LocalGit(runner).CommitAllAsync("/w", "m", "a", CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Single(runner.Calls);
        Assert.Equal(["status", "--porcelain"], runner.Calls[0].Arguments);
    }

    [Fact]
    public async Task Commit_passes_identity_without_global_config()
    {
        var runner = new FakeRunner(s => Ok(s.Arguments[0] == "status" ? " M a.md" : ""));
        var result = await new LocalGit(runner).CommitAllAsync("/w", "register: 지난달", "홍길동", CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Equal(3, runner.Calls.Count);
        Assert.Equal(["add", "-A"], runner.Calls[1].Arguments);
        Assert.Equal(
            ["-c", "user.name=홍길동", "-c", "user.email=oranda@localhost", "-c", "commit.gpgsign=false", "commit", "-m", "register: 지난달"],
            runner.Calls[2].Arguments);
        Assert.All(runner.Calls, c => Assert.Equal("/w", c.WorkingDirectory));
        Assert.All(runner.Calls, c => Assert.Equal("git", c.FileName));
    }

    [Fact]
    public async Task Missing_git_returns_message()
    {
        var runner = new ThrowingRunner();
        var result = await new LocalGit(runner).CommitAllAsync("/w", "m", "a", CancellationToken.None);
        Assert.False(result.Ok);
        Assert.StartsWith("git 을 찾을 수 없습니다", result.Message);
    }

    [Fact]
    public async Task Failed_commit_returns_last_stderr_line()
    {
        var runner = new FakeRunner(s => s.Arguments.Contains("commit")
            ? new ExternalProcessResult(1, "", "hint: one\nfatal: boom\n")
            : Ok(s.Arguments[0] == "status" ? "?? x" : ""));
        var result = await new LocalGit(runner).CommitAllAsync("/w", "m", "a", CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Equal("fatal: boom", result.Message);
    }

    [Fact]
    public async Task Timeout_is_failure()
    {
        var runner = new FakeRunner(_ => new ExternalProcessResult(-1, "", "", TimedOut: true));
        var result = await new LocalGit(runner).ResetHardAsync("/w", CancellationToken.None);
        Assert.False(result.Ok);
    }

    [Fact]
    public async Task Reset_runs_reset_then_clean()
    {
        var runner = new FakeRunner(_ => Ok());
        var result = await new LocalGit(runner).ResetHardAsync("/w", CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Equal(["reset", "--hard", "HEAD"], runner.Calls[0].Arguments);
        Assert.Equal(["clean", "-fd"], runner.Calls[1].Arguments);
    }

    [Fact]
    public async Task No_terminal_prompt_and_timeout()
    {
        var runner = new FakeRunner(_ => Ok());
        await new LocalGit(runner).ResetHardAsync("/w", CancellationToken.None);
        Assert.All(runner.Calls, c =>
        {
            Assert.Equal("0", c.Environment["GIT_TERMINAL_PROMPT"]);
            Assert.Equal(TimeSpan.FromSeconds(60), c.Timeout);
        });
    }

    [Fact]
    public async Task Init_runs_init_then_commits()
    {
        var runner = new FakeRunner(s => Ok(s.Arguments[0] == "status" ? "?? index.md" : ""));
        var result = await new LocalGit(runner).InitAsync("/w", CancellationToken.None);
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

    private sealed class ThrowingRunner : IExternalProcessRunner
    {
        public Task<ExternalProcessResult> RunAsync(ExternalProcessStart start, CancellationToken ct) =>
            throw new ExternalProcessException("no git");
    }
}
