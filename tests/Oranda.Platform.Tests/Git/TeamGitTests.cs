using System.Diagnostics;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Storage;
using Oranda.Core.Transfer.Copy.ExternalLoad;
using Oranda.Platform.ExternalLoad;
using Oranda.Platform.Git;

namespace Oranda.Platform.Tests.Git;

/// <summary>PATH 에 git 이 없으면 건너뛴다.</summary>
public sealed class RealGitFactAttribute : FactAttribute
{
    public RealGitFactAttribute()
    {
        if (!GitInstalled())
        {
            Skip = "git 이 없어 실제 저장소 시험을 건너뛴다.";
        }
    }

    private static bool GitInstalled()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("git", "--version") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
            p!.WaitForExit(10000);
            return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}

public sealed class TeamGitTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "oranda-teamgit-" + Guid.NewGuid().ToString("N"));

    public TeamGitTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(f, FileAttributes.Normal);
            }

            Directory.Delete(_root, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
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

    private sealed class ThrowingRunner : IExternalProcessRunner
    {
        public Task<ExternalProcessResult> RunAsync(ExternalProcessStart start, CancellationToken ct)
            => throw new ExternalProcessException("git 없음");
    }

    private sealed class FakePaths(string teamWiki) : IAppDataPaths
    {
        public string DataDirectory => Path.GetDirectoryName(teamWiki)!;
        public string SettingsFile => "";
        public string ConnectionsFile => "";
        public string LayoutFile => "";
        public string FormatterDirectory => "";
        public string KeymapDirectory => "";
        public string WorkspacesDirectory => "";
        public string AutosaveDirectory => "";
        public string DatabaseFile => "";
        public string CredentialsDirectory => "";
        public string LogsDirectory => "";
        public string BackupDirectory => "";
        public string CopyJobsDirectory => "";
        public string CopyRunsDirectory => "";
        public string TeamWikiDirectory => teamWiki;
    }

    private TeamGit Make(IExternalProcessRunner runner) => new(runner, new FakePaths(Path.Combine(_root, "data", "team-wiki")));

    private static ExternalProcessResult Ok(string output = "") => new(0, output, "");

    private static ExternalProcessResult Fail(string err = "fatal: x") => new(128, "", err);

    // ---- 가짜 실행기 ----

    [Fact]
    public async Task Fetch_runs_in_root_with_safe_environment()
    {
        var runner = new FakeRunner(_ => Ok());
        var result = await Make(runner).FetchAsync(_root, CancellationToken.None);
        Assert.True(result.Ok);
        var call = Assert.Single(runner.Calls);
        Assert.Equal("git", call.FileName);
        Assert.Equal(["fetch", "origin", "--prune"], call.Arguments);
        Assert.Equal(_root, call.WorkingDirectory);
        Assert.Equal("0", call.Environment["GIT_TERMINAL_PROMPT"]);
        Assert.Null(call.Environment["GIT_DIR"]);
        Assert.Null(call.Environment["GIT_WORK_TREE"]);
        Assert.Equal(TimeSpan.FromSeconds(60), call.Timeout);
    }

    [Fact]
    public async Task Push_uses_plain_refspec_with_long_timeout_and_never_forces()
    {
        var runner = new FakeRunner(_ => Ok());
        var result = await Make(runner).PushAsync("/wt", "contrib/a-1", CancellationToken.None);
        Assert.True(result.Ok);
        var call = Assert.Single(runner.Calls);
        Assert.Equal(["push", "-u", "origin", "contrib/a-1:contrib/a-1"], call.Arguments);
        Assert.Equal("/wt", call.WorkingDirectory);
        Assert.Equal(TimeSpan.FromSeconds(120), call.Timeout);
        Assert.Equal("0", call.Environment["GIT_TERMINAL_PROMPT"]);
    }

    [Fact]
    public async Task No_call_of_any_method_carries_force_flags()
    {
        var runner = new FakeRunner(s => Ok(s.Arguments.Contains("--show-toplevel") ? "/r" : "origin/main"));
        var git = Make(runner);
        var ct = CancellationToken.None;
        await git.InspectAsync(_root, ct);
        await git.FetchAsync("/r", ct);
        await git.BranchExistsAsync("/r", "b", ct);
        await git.AddWorktreeAsync("/r", "/w", "b", "origin/main", ct);
        await git.ChangesAsync("/w", ct);
        await git.DiffAsync("/w", ct);
        await git.CommitAsync("/w", "m", "a", ct);
        await git.PushAsync("/w", "contrib/b", ct);
        await git.ExistsOnBranchAsync("/r", "main", "a.md", ct);
        await git.RemoveWorktreeAsync("/r", "/w", "b", ct);
        Assert.NotEmpty(runner.Calls);
        foreach (var call in runner.Calls.Where(c => c.Arguments.Contains("push")))
        {
            Assert.DoesNotContain("--force", call.Arguments);
            Assert.DoesNotContain("--force-with-lease", call.Arguments);
            Assert.DoesNotContain("-f", call.Arguments);
            Assert.All(call.Arguments, a => Assert.False(a.StartsWith('+')));
        }
    }

    [Fact]
    public async Task Commit_passes_identity_arguments()
    {
        var runner = new FakeRunner(_ => Ok());
        await Make(runner).CommitAsync("/wt", "share: a", "홍길동", CancellationToken.None);
        Assert.Equal(
            ["-c", "user.name=홍길동", "-c", "user.email=oranda@localhost", "-c", "commit.gpgsign=false", "commit", "-m", "share: a"],
            Assert.Single(runner.Calls).Arguments);
    }

    [Fact]
    public async Task AddWorktree_prunes_then_adds_with_new_branch()
    {
        var runner = new FakeRunner(_ => Ok());
        var result = await Make(runner).AddWorktreeAsync("/r", "/w/x", "contrib/a", "origin/main", CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Equal(["worktree", "prune"], runner.Calls[0].Arguments);
        Assert.Equal(["worktree", "add", "-b", "contrib/a", "/w/x", "origin/main"], runner.Calls[1].Arguments);
        Assert.All(runner.Calls, c => Assert.Equal("/r", c.WorkingDirectory));
    }

    [Fact]
    public async Task Changes_stages_all_then_parses_status_with_forward_slashes()
    {
        var runner = new FakeRunner(s => Ok(s.Arguments.Contains("diff") ? "A\0queries/a b.md\0M\0docs\\x.md\0D\0old.md\0" : ""));
        var changes = await Make(runner).ChangesAsync("/w", CancellationToken.None);
        Assert.Equal(["add", "-A"], runner.Calls[0].Arguments);
        Assert.Equal(["-c", "core.quotepath=false", "diff", "--cached", "--name-status", "--no-renames", "-z"], runner.Calls[1].Arguments);
        Assert.Equal(
            [new TeamChange("A", "queries/a b.md"), new TeamChange("M", "docs/x.md"), new TeamChange("D", "old.md")],
            changes);
    }

    [Fact]
    public async Task Diff_is_cut_at_64KB()
    {
        var runner = new FakeRunner(_ => Ok(new string('x', 70_000)));
        var diff = await Make(runner).DiffAsync("/w", CancellationToken.None);
        Assert.EndsWith("…(잘림)", diff);
        Assert.Equal(64 * 1024 + "\n…(잘림)".Length, diff.Length);
    }

    [Fact]
    public async Task ExistsOnBranch_checks_cat_file_on_origin()
    {
        var runner = new FakeRunner(_ => Ok());
        Assert.True(await Make(runner).ExistsOnBranchAsync("/r", "main", "q/a.md", CancellationToken.None));
        Assert.Equal(["cat-file", "-e", "origin/main:q/a.md"], Assert.Single(runner.Calls).Arguments);
        Assert.False(await Make(new FakeRunner(_ => Fail())).ExistsOnBranchAsync("/r", "main", "q/a.md", CancellationToken.None));
    }

    [Fact]
    public async Task Inspect_reads_default_branch_from_origin_head()
    {
        var runner = new FakeRunner(s => s.Arguments[0] switch
        {
            "rev-parse" => Ok("/r\n"),
            "remote" => Ok("https://gitlab.example.com/t/w.git\n"),
            "symbolic-ref" => Ok("origin/develop\n"),
            _ => Fail(),
        });
        var info = await Make(runner).InspectAsync(_root, CancellationToken.None);
        Assert.Equal(new TeamRepoInfo("/r", "https://gitlab.example.com/t/w.git", "develop"), info);
        Assert.Equal(["remote", "get-url", "origin"], runner.Calls[1].Arguments);
    }

    [Fact]
    public async Task Inspect_falls_back_to_master_then_main()
    {
        ExternalProcessResult Reply(ExternalProcessStart s) => s.Arguments[0] switch
        {
            "rev-parse" when s.Arguments.Contains("--show-toplevel") => Ok("/r"),
            "rev-parse" => s.Arguments.Contains("origin/master") ? Ok("sha") : Fail(),
            "remote" => Ok("u"),
            _ => Fail(),
        };

        Assert.Equal("master", (await Make(new FakeRunner(Reply)).InspectAsync(_root, CancellationToken.None))!.DefaultBranch);

        var none = new FakeRunner(s => s.Arguments[0] switch
        {
            "rev-parse" when s.Arguments.Contains("--show-toplevel") => Ok("/r"),
            "remote" => Ok("u"),
            _ => Fail(),
        });
        Assert.Equal("main", (await Make(none).InspectAsync(_root, CancellationToken.None))!.DefaultBranch);
    }

    [Fact]
    public async Task Inspect_returns_null_without_repository_or_origin()
    {
        Assert.Null(await Make(new FakeRunner(_ => Fail())).InspectAsync(_root, CancellationToken.None));
        var noOrigin = new FakeRunner(s => s.Arguments[0] == "rev-parse" ? Ok("/r") : Fail("error: No such remote 'origin'"));
        Assert.Null(await Make(noOrigin).InspectAsync(_root, CancellationToken.None));
        Assert.Null(await Make(new FakeRunner(_ => Ok())).InspectAsync(Path.Combine(_root, "missing"), CancellationToken.None));
    }

    [Fact]
    public async Task Failure_messages_come_from_LocalGit_constants()
    {
        var failed = await Make(new FakeRunner(_ => Fail("a\nfatal: unable to access\n"))).FetchAsync(_root, CancellationToken.None);
        Assert.False(failed.Ok);
        Assert.Equal("fatal: unable to access", failed.Message);

        var empty = await Make(new FakeRunner(_ => new ExternalProcessResult(1, "", ""))).FetchAsync(_root, CancellationToken.None);
        Assert.Equal(LocalGit.Failed, empty.Message);

        var timeout = await Make(new FakeRunner(_ => new ExternalProcessResult(-1, "", "", TimedOut: true))).PushAsync("/w", "contrib/b", CancellationToken.None);
        Assert.Equal(LocalGit.TimedOut, timeout.Message);

        var missing = await Make(new ThrowingRunner()).FetchAsync(_root, CancellationToken.None);
        Assert.StartsWith("git 을 찾을 수 없습니다", missing.Message);
    }

    [Fact]
    public async Task RemoveWorktree_without_folder_prunes_and_ignores_missing_branch()
    {
        var runner = new FakeRunner(s => s.Arguments[0] == "rev-parse" ? Fail("") : Ok());
        var result = await Make(runner).RemoveWorktreeAsync("/r", Path.Combine(_root, "none"), "b", CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Equal(["worktree", "prune"], runner.Calls[0].Arguments);
        Assert.DoesNotContain(runner.Calls, c => c.Arguments.Contains("-D"));
    }

    [Fact]
    public async Task RemoveWorktree_removes_folder_then_deletes_local_branch()
    {
        var wt = Path.Combine(_root, "wt");
        Directory.CreateDirectory(wt);
        var runner = new FakeRunner(_ => Ok());
        var result = await Make(runner).RemoveWorktreeAsync("/r", wt, "contrib/a", CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Equal(["worktree", "remove", "--force", wt], runner.Calls[0].Arguments);
        Assert.Equal(["branch", "-D", "contrib/a"], runner.Calls[^1].Arguments);
    }

    [Fact]
    public async Task RemoveWorktree_deletes_by_hand_only_inside_team_wiki_directory()
    {
        var wt = Path.Combine(_root, "data", "team-wiki", "abcd1234", "contrib-a");
        Directory.CreateDirectory(wt);
        var root = Path.Combine(_root, "checkout");
        Directory.CreateDirectory(root);
        var runner = new FakeRunner(s => s.Arguments.Contains("remove") ? Fail("not a working tree") : Ok());
        var result = await Make(runner).RemoveWorktreeAsync(root, wt, "b", CancellationToken.None);
        Assert.True(result.Ok);
        Assert.False(Directory.Exists(wt));
        Assert.True(Directory.Exists(root));
        Assert.Contains(runner.Calls, c => c.Arguments is ["worktree", "prune"]);
    }

    [Fact]
    public async Task RemoveWorktree_never_deletes_the_checkout_itself()
    {
        var root = Path.Combine(_root, "data", "team-wiki", "x");
        Directory.CreateDirectory(root);
        var runner = new FakeRunner(s => s.Arguments.Contains("remove") ? Fail("fatal: is a main working tree") : Ok());
        var result = await Make(runner).RemoveWorktreeAsync(root, root, "b", CancellationToken.None);
        Assert.False(result.Ok);
        Assert.True(Directory.Exists(root));
    }

    [Fact]
    public async Task RemoveWorktree_never_deletes_a_folder_inside_the_checkout()
    {
        var root = Path.Combine(_root, "data", "team-wiki", "x");
        var sub = Path.Combine(root, "sub");
        Directory.CreateDirectory(sub);
        var runner = new FakeRunner(s => s.Arguments.Contains("remove") ? Fail("fatal: is not a working tree") : Ok());
        var result = await Make(runner).RemoveWorktreeAsync(root, sub, "b", CancellationToken.None);
        Assert.False(result.Ok);
        Assert.True(Directory.Exists(sub));
        Assert.True(Directory.Exists(root));
    }

    [Fact]
    public async Task RemoveWorktree_refuses_folders_outside_team_wiki_directory()
    {
        var outside = Path.Combine(_root, "elsewhere");
        Directory.CreateDirectory(outside);
        var runner = new FakeRunner(s => s.Arguments.Contains("remove") ? Fail("not a working tree") : Ok());
        var result = await Make(runner).RemoveWorktreeAsync(Path.Combine(_root, "checkout"), outside, "b", CancellationToken.None);
        Assert.False(result.Ok);
        Assert.True(Directory.Exists(outside));
    }

    [Fact]
    public async Task Failure_message_hides_credentials_in_urls()
    {
        var result = await Make(new FakeRunner(_ => Fail("fatal: unable to access 'https://u:p@h/x.git/'"))).FetchAsync(_root, CancellationToken.None);
        Assert.Equal("fatal: unable to access 'https://h/x.git/'", result.Message);
    }

    [Theory]
    [InlineData("+contrib/x")]
    [InlineData("main")]
    [InlineData("contrib/a:b")]
    [InlineData("-contrib/x")]
    public async Task Push_refuses_branches_other_than_contrib(string branch)
    {
        var runner = new FakeRunner(_ => Ok());
        var result = await Make(runner).PushAsync("/w", branch, CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Empty(runner.Calls);
    }

    // ---- 실제 git(임시 bare 원격 + clone) ----

    private static readonly string[] Identity = ["-c", "user.name=t", "-c", "user.email=t@localhost", "-c", "commit.gpgsign=false"];

    private static string G(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)}: {err}");
        return output;
    }

    private static string Real(string path)
        => new DirectoryInfo(path).ResolveLinkTarget(true)?.FullName ?? Path.GetFullPath(path).Replace("/private/var/", "/var/");

    [RealGitFact]
    public async Task Real_repository_round_trip_leaves_user_checkout_untouched()
    {
        var ct = CancellationToken.None;
        var origin = Path.Combine(_root, "origin.git");
        var clone = Path.Combine(_root, "clone");
        Directory.CreateDirectory(origin);
        G(origin, "init", "--bare", "--initial-branch=main");
        G(_root, "clone", origin, clone);
        G(clone, "checkout", "-b", "main");
        File.WriteAllText(Path.Combine(clone, "README.md"), "hello");
        G(clone, "add", "-A");
        G(clone, [.. Identity, "commit", "-m", "init"]);
        G(clone, "push", "-u", "origin", "main");
        G(clone, "remote", "set-head", "origin", "main");
        var before = G(clone, "status", "--porcelain=v1", "--branch");

        var git = Make(new ExternalProcessRunner());

        var info = await git.InspectAsync(Path.Combine(clone), ct);
        Assert.NotNull(info);
        Assert.Equal("main", info!.DefaultBranch);
        Assert.Equal(origin, info.OriginUrl);
        Assert.Equal(Real(clone), Real(info.Root));

        Assert.True((await git.FetchAsync(info.Root, ct)).Ok);
        Assert.True(await git.BranchExistsAsync(info.Root, "main", ct));
        Assert.False(await git.BranchExistsAsync(info.Root, "contrib/t", ct));

        var wt = Path.Combine(_root, "wts", "abcd1234", "contrib-t");
        var add = await git.AddWorktreeAsync(info.Root, wt, "contrib/t", "origin/main", ct);
        Assert.True(add.Ok, add.Message);
        Assert.True(await git.BranchExistsAsync(info.Root, "contrib/t", ct));

        Directory.CreateDirectory(Path.Combine(wt, "queries", "홍길동"));
        File.WriteAllText(Path.Combine(wt, "queries", "홍길동", "a.md"), "select 1");
        File.WriteAllText(Path.Combine(wt, "README.md"), "changed");
        var changes = await git.ChangesAsync(wt, ct);
        Assert.Equal(
            [new TeamChange("M", "README.md"), new TeamChange("A", "queries/홍길동/a.md")],
            changes.OrderBy(c => c.Path, StringComparer.Ordinal).ToList());
        Assert.Contains("select 1", await git.DiffAsync(wt, ct));

        Assert.True((await git.CommitAsync(wt, "share", "tester", ct)).Ok);
        var push = await git.PushAsync(wt, "contrib/t", ct);
        Assert.True(push.Ok, push.Message);
        Assert.Contains("contrib/t", G(origin, "branch", "--list"));
        Assert.DoesNotContain("share", G(origin, "log", "main", "--format=%s"));

        Assert.True((await git.FetchAsync(info.Root, ct)).Ok);
        Assert.True(await git.ExistsOnBranchAsync(info.Root, "contrib/t", "queries/홍길동/a.md", ct));
        Assert.False(await git.ExistsOnBranchAsync(info.Root, "main", "queries/홍길동/a.md", ct));

        var remove = await git.RemoveWorktreeAsync(info.Root, wt, "contrib/t", ct);
        Assert.True(remove.Ok, remove.Message);
        Assert.False(Directory.Exists(wt));
        Assert.DoesNotContain("contrib/t", G(clone, "branch", "--list", "contrib/t"));
        Assert.True((await git.RemoveWorktreeAsync(info.Root, wt, "contrib/t", ct)).Ok); // 이미 없어도 성공

        Assert.Equal(before, G(clone, "status", "--porcelain=v1", "--branch"));
        Assert.Equal("main", G(clone, "rev-parse", "--abbrev-ref", "HEAD").Trim());
        Assert.Equal("hello", File.ReadAllText(Path.Combine(clone, "README.md")));
    }
}
