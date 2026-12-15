using System.Runtime.CompilerServices;
using System.Text;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Features.Ai.Wiki.Team;
using Oranda.App.Features.Localization;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Settings;
using Oranda.Core.Storage;
using Oranda.Core.Transfer.Copy.ExternalLoad;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Wiki.Team;

/// <summary>팀 올리기 서비스: 방법 판별·준비(변환·검사·거부)·push·반영 확인. git·등록 명령·claude 는 모두 가짜다.</summary>
public sealed class TeamShareServiceTests : IDisposable
{
    private const string Origin = "https://user:secret@gitlab.example.com/team/sql-wiki.git";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "oranda-team-" + Guid.NewGuid().ToString("N"));

    public TeamShareServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private string TeamFolder => Path.Combine(_root, "team");

    private string DataDir => Path.Combine(_root, "data");

    // ---------- 가짜 ----------

    private sealed class FakeTeamGit(string root) : ITeamGit
    {
        public List<string> Calls { get; } = [];

        public TeamRepoInfo? Info { get; set; } = new(root, Origin, "main");

        public GitOutcome Fetch { get; set; } = new(true, "");

        public HashSet<string> Branches { get; } = new(StringComparer.Ordinal);

        public GitOutcome Commit { get; set; } = new(true, "");

        public Queue<GitOutcome> Pushes { get; } = new();

        public HashSet<string> OnDefault { get; } = new(StringComparer.Ordinal);

        public bool Committed { get; private set; }

        public string? WorktreePath { get; private set; }

        public string? StartPoint { get; private set; }

        /// <summary>origin 기본 브랜치의 <c>oranda-wiki.json</c>(worktree 에 놓인다). null 이면 사용자 체크아웃의 것을 그대로 쓴다.</summary>
        public string? WorktreeConfig { get; set; }

        /// <summary>파일 목록 밖의 변경(지움·고침 등).</summary>
        public List<TeamChange> Extra { get; } = [];

        /// <summary>true 면 ChangesAsync 가 조용히 실패한다(빈 목록).</summary>
        public bool ChangesFail { get; set; }

        public string Diff { get; set; } = "diff --git a b";

        public Task<TeamRepoInfo?> InspectAsync(string folder, CancellationToken ct) => Task.FromResult(Info);

        public Task<GitOutcome> FetchAsync(string r, CancellationToken ct)
        {
            Calls.Add("fetch");
            return Task.FromResult(Fetch);
        }

        public Task<bool> BranchExistsAsync(string r, string branch, CancellationToken ct) => Task.FromResult(Branches.Contains(branch));

        public Task<GitOutcome> AddWorktreeAsync(string r, string path, string branch, string startPoint, CancellationToken ct)
        {
            Calls.Add("add:" + branch);
            Directory.CreateDirectory(path);
            var config = WorktreeConfig ?? (File.Exists(Path.Combine(root, TeamWikiConfig.FileName)) ? File.ReadAllText(Path.Combine(root, TeamWikiConfig.FileName)) : null);
            if (config is not null) File.WriteAllText(Path.Combine(path, TeamWikiConfig.FileName), config);
            WorktreePath = path;
            StartPoint = startPoint;
            Committed = false;
            return Task.FromResult(new GitOutcome(true, ""));
        }

        public Task<IReadOnlyList<TeamChange>> ChangesAsync(string worktree, CancellationToken ct)
        {
            if (ChangesFail || Committed || !Directory.Exists(worktree)) return Task.FromResult<IReadOnlyList<TeamChange>>([]);
            IReadOnlyList<TeamChange> list = [.. Directory.EnumerateFiles(worktree, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(worktree, f).Replace('\\', '/'))
                .Where(p => p != TeamWikiConfig.FileName) // 받은 기본 브랜치에 이미 있는 파일
                .OrderBy(p => p, StringComparer.Ordinal)
                .Select(p => new TeamChange("A", p))
                .Concat(Extra)];
            return Task.FromResult(list);
        }

        public Task<string> DiffAsync(string worktree, CancellationToken ct) => Task.FromResult(Diff);

        public Task<GitOutcome> CommitAsync(string worktree, string message, string author, CancellationToken ct)
        {
            Calls.Add("commit:" + message);
            if (Commit.Ok) Committed = true;
            return Task.FromResult(Commit);
        }

        public Task<GitOutcome> PushAsync(string worktree, string branch, CancellationToken ct)
        {
            Calls.Add("push:" + branch);
            return Task.FromResult(Pushes.Count > 0 ? Pushes.Dequeue() : new GitOutcome(true, ""));
        }

        public Task<bool> ExistsOnBranchAsync(string r, string remoteBranch, string path, CancellationToken ct) =>
            Task.FromResult(remoteBranch == "main" && OnDefault.Contains(path));

        public Task<GitOutcome> RemoveWorktreeAsync(string r, string path, string branch, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls.Add("remove:" + branch);
            Removed.Add(path);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            return Task.FromResult(new GitOutcome(true, ""));
        }

        /// <summary>저장소에 붙은 worktree(사용자 체크아웃 포함). 지우면 목록에서도 빠진다.</summary>
        public List<TeamWorktree> Worktrees { get; } = [];

        public List<string> Removed { get; } = [];

        public int Listed { get; private set; }

        public Task<IReadOnlyList<TeamWorktree>> ListWorktreesAsync(string r, CancellationToken ct)
        {
            Listed++;
            IReadOnlyList<TeamWorktree> list = [.. Worktrees.Where(w => !Removed.Contains(w.Path))];
            return Task.FromResult(list);
        }
    }

    private sealed class FakeProcess : IExternalProcessRunner
    {
        public List<ExternalProcessStart> Starts { get; } = [];

        public Func<ExternalProcessStart, ExternalProcessResult> Reply { get; set; } = _ => new ExternalProcessResult(0, "{\"ok\":true,\"files\":[]}", "");

        public Task<ExternalProcessResult> RunAsync(ExternalProcessStart start, CancellationToken ct)
        {
            Starts.Add(start);
            return Task.FromResult(Reply(start));
        }
    }

    private sealed class FakeAgent : IWikiAgentRunner
    {
        public List<WikiRunRequest> Requests { get; } = [];

        public Func<WikiRunRequest, IEnumerable<AiEvent>> Script { get; set; } = _ => [new AiFinal("ok", null, null)];

        public async IAsyncEnumerable<AiEvent> RunAsync(WikiRunRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Requests.Add(request);
            await Task.Yield();
            foreach (var e in Script(request)) yield return e;
        }
    }

    private sealed class FakeConsent(bool allow) : IWikiConsentGate
    {
        public List<AiWikiEntry> Asked { get; } = [];

        public Action? OnAsk { get; set; }

        public Task<bool> EnsureConsentAsync(AiWikiEntry entry, CancellationToken ct)
        {
            Asked.Add(entry);
            OnAsk?.Invoke();
            return Task.FromResult(allow);
        }
    }

    private sealed class FakeMarks : ITeamShareMarks
    {
        public List<IReadOnlyList<(string RelativePath, string TeamPath)>> Shared { get; } = [];

        public List<IReadOnlyList<string>> Merged { get; } = [];

        /// <summary>주면 표시가 이 일이 끝날 때까지 기다린다(업무 잠금을 쥔 정리 흉내).</summary>
        public Task? Lock { get; set; }

        public WikiFileOutcome Outcome { get; set; } = new(true, "");

        public async Task<WikiFileOutcome> MarkSharedAsync(SqlWikiArea area, IReadOnlyList<(string RelativePath, string TeamPath)> items, string author, CancellationToken ct)
        {
            if (Lock is { } held) await held;
            lock (Shared) Shared.Add(items);
            return Outcome;
        }

        public Task<WikiFileOutcome> MarkMergedAsync(SqlWikiArea area, IReadOnlyList<string> relativePaths, string author, CancellationToken ct)
        {
            Merged.Add(relativePaths);
            return Task.FromResult(Outcome);
        }
    }

    internal sealed class Paths(string root) : IAppDataPaths
    {
        public string DataDirectory => root;

        public string SettingsFile => Path.Combine(root, "settings.json");

        public string ConnectionsFile => Path.Combine(root, "connections.json");

        public string LayoutFile => Path.Combine(root, "layout.json");

        public string FormatterDirectory => Path.Combine(root, "formatter");

        public string KeymapDirectory => Path.Combine(root, "keymaps");

        public string WorkspacesDirectory => Path.Combine(root, "workspaces");

        public string AutosaveDirectory => Path.Combine(root, "autosave");

        public string DatabaseFile => Path.Combine(root, "oranda.db");

        public string CredentialsDirectory => Path.Combine(root, "credentials");

        public string LogsDirectory => Path.Combine(root, "logs");

        public string BackupDirectory => Path.Combine(root, "backup");

        public string CopyJobsDirectory => Path.Combine(root, "copy-jobs");

        public string CopyRunsDirectory => Path.Combine(root, "logs", "copy-runs");
    }

    private sealed record Rig(TeamShareService Service, FakeTeamGit Git, FakeProcess Process, FakeAgent Agent, FakeConsent Consent, FakeMarks Marks, SqlWikiArea Area);

    private Rig Make(string? config = null, bool aiOn = true, bool consented = true, bool allowConsent = true, bool mask = false)
    {
        Directory.CreateDirectory(TeamFolder);
        if (config is not null) File.WriteAllText(Path.Combine(TeamFolder, TeamWikiConfig.FileName), config);
        var entries = consented
            ? new[] { new AiWikiEntry(Guid.NewGuid(), "팀 위키", TeamFolder, WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, "hash") }
            : [new AiWikiEntry(Guid.NewGuid(), "팀 위키", TeamFolder, WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, null)];
        var ai = new AiSettings { Driver = aiOn ? AiDriverKind.ClaudeCode : AiDriverKind.None, Wiki = new AiWikiSettings { Entries = entries, TimeoutSeconds = 300 }, MaskLiterals = mask };
        var store = new InMemorySettingsStore { Current = new AppSettings { Ai = ai } };
        var settings = new SettingsService(store);
        settings.LoadAsync().GetAwaiter().GetResult();
        var git = new FakeTeamGit(TeamFolder);
        var process = new FakeProcess();
        var agent = new FakeAgent();
        var consent = new FakeConsent(allowConsent);
        var marks = new FakeMarks();
        var area = new SqlWikiArea(Guid.NewGuid(), "반품", Path.Combine(_root, "home"));
        var service = new TeamShareService(settings, git, process, agent, new Paths(DataDir), consent, marks);
        return new Rig(service, git, process, agent, consent, marks, area);
    }

    private static WikiQueryItem Query(SqlWikiArea area, string question = "지난달 공장별 반품 건수", string file = "monthly-returns.md", QueryStatus status = QueryStatus.Personal, string sql = "SELECT COUNT(*) FROM TB_RTN_HDR")
    {
        var doc = new QueryDocument(question, "설명", "m26", ["TB_RTN_HDR"], [], [], "tester", new DateOnly(2026, 12, 15), "editor", "oracle", status, sql);
        var folder = Path.Combine(area.SqlFolder, "queries", "m26");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, file), QueryDocumentFormat.Write(doc), new UTF8Encoding(false));
        return new WikiQueryItem("queries/m26/" + file, "m26", doc, DateTime.Now);
    }

    private static string Abs(SqlWikiArea area, WikiQueryItem item) => Path.Combine(area.SqlFolder, item.RelativePath.Replace('/', Path.DirectorySeparatorChar));

    private const string Branch = "contrib/tester/20261215-returns";

    private const string RegisterConfig = """{"version":1,"kind":"graphify","contrib":{"folder":"queries/docs/contrib/{author}"},"register":{"command":["nl2sql/bin/py","queries/scripts/register.py"]},"afterMerge":"머지 뒤 graphify 재빌드: make graph"}""";

    // ---------- 방법 판별 ----------

    [Fact]
    public async Task Inspect_returns_null_when_folder_is_not_a_repository()
    {
        var rig = Make();
        rig.Git.Info = null;

        Assert.Null(await rig.Service.InspectAsync(TeamFolder, default));
    }

    [Fact]
    public async Task Inspect_prefers_the_register_command()
    {
        var rig = Make(RegisterConfig);

        var target = await rig.Service.InspectAsync(TeamFolder, default);

        Assert.NotNull(target);
        Assert.Equal(TeamShareMethod.RegisterCommand, target.Method);
        Assert.Equal("graphify", target.Config.Kind);
        Assert.Equal(TeamFolder, target.RepoFolder);
        Assert.Null(target.BlockedReason);
    }

    [Fact]
    public async Task Inspect_uses_ai_adapt_when_ai_is_on_and_the_team_wiki_is_consented()
    {
        var rig = Make();

        var target = await rig.Service.InspectAsync(TeamFolder, default);

        Assert.Equal(TeamShareMethod.AiAdapt, target!.Method);
        Assert.Null(target.BlockedReason);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Inspect_falls_back_to_plain_copy_without_ai(bool aiOn, bool consented)
    {
        var rig = Make(aiOn: aiOn, consented: consented);

        var target = await rig.Service.InspectAsync(TeamFolder, default);

        Assert.Equal(TeamShareMethod.PlainCopy, target!.Method);
        Assert.False(string.IsNullOrEmpty(target.BlockedReason));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public async Task Ai_gate_is_reported_even_when_a_register_command_wins(bool aiOn, bool consented, bool available)
    {
        var rig = Make(RegisterConfig, aiOn: aiOn, consented: consented);

        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;

        Assert.Equal(TeamShareMethod.RegisterCommand, target.Method);
        Assert.Null(target.BlockedReason);
        Assert.Equal(available, rig.Service.AiBlockedReasonFor(target) is null);
    }

    [Fact]
    public async Task Prepare_reports_fetching_then_converting()
    {
        var rig = Make(aiOn: false);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var stages = new List<TeamShareStage>();

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default, new SyncProgress(stages.Add));

        Assert.True(plan.CanPush, plan.Refusal);
        Assert.Equal([TeamShareStage.Fetching, TeamShareStage.Converting], stages);
    }

    private sealed class SyncProgress(Action<TeamShareStage> report) : IProgress<TeamShareStage>
    {
        public void Report(TeamShareStage value) => report(value);
    }

    // ---------- 준비: 거부 ----------

    [Fact]
    public async Task Prepare_refuses_pending_review_and_unreadable_queries_without_touching_git()
    {
        var rig = Make();
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var pending = Query(rig.Area, status: QueryStatus.PendingReview);
        var unreadable = new WikiQueryItem("queries/m26/broken.md", "m26", null, DateTime.Now);

        var a = await rig.Service.PrepareAsync(target, rig.Area, [pending], "tester", Branch, default);
        var b = await rig.Service.PrepareAsync(target, rig.Area, [unreadable], "tester", Branch, default);

        Assert.False(a.CanPush);
        Assert.False(b.CanPush);
        Assert.NotNull(a.Refusal);
        Assert.NotNull(b.Refusal);
        Assert.Empty(rig.Git.Calls);
    }

    [Fact]
    public async Task Prepare_refuses_when_fetch_fails()
    {
        var rig = Make();
        rig.Git.Fetch = new GitOutcome(false, "Authentication failed");
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.False(plan.CanPush);
        Assert.Contains("Authentication failed", plan.Refusal);
        Assert.DoesNotContain(rig.Git.Calls, c => c.StartsWith("add:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Prepare_adds_a_suffix_when_the_branch_exists()
    {
        var rig = Make(aiOn: false);
        rig.Git.Branches.Add(Branch);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.Equal(Branch + "-2", plan.Branch);
        Assert.Contains("add:" + Branch + "-2", rig.Git.Calls);
        Assert.Equal("origin/main", rig.Git.StartPoint);
        Assert.StartsWith(Path.Combine(DataDir, "team-wiki"), plan.WorktreePath, StringComparison.Ordinal);
        Assert.EndsWith("contrib_tester_20261215-returns-2", plan.WorktreePath, StringComparison.Ordinal);
        var hashFolder = Path.GetFileName(Path.GetDirectoryName(plan.WorktreePath)!);
        Assert.Matches("^[0-9a-f]{8}$", hashFolder);
    }

    // ---------- 그대로 복사 ----------

    [Fact]
    public async Task Plain_copy_puts_the_file_in_the_contrib_folder_marked_shared()
    {
        var rig = Make(aiOn: false);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var item = Query(rig.Area);

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [item], "tester", Branch, default);

        Assert.True(plan.CanPush, plan.Refusal);
        Assert.Null(plan.Refusal);
        var copied = Path.Combine(plan.WorktreePath, "contrib", "tester", "monthly-returns.md");
        Assert.True(File.Exists(copied));
        var text = File.ReadAllText(copied);
        Assert.Contains("\nstatus: shared\n", text);
        Assert.Equal(File.ReadAllText(Abs(rig.Area, item)).Replace("status: personal", "status: shared"), text);
        Assert.Equal([("queries/m26/monthly-returns.md", "contrib/tester/monthly-returns.md")], plan.Mapping);
        Assert.Equal([new TeamChange("A", "contrib/tester/monthly-returns.md")], plan.Changes);
        Assert.Equal("diff --git a b", plan.Diff);
        Assert.DoesNotContain(rig.Git.Calls, c => c.StartsWith("remove:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Plain_copy_gives_same_named_files_a_suffix()
    {
        var rig = Make(aiOn: false);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var a = Query(rig.Area, "가", "same.md");
        var docB = a.Document! with { Question = "나", Module = "m27" };
        Directory.CreateDirectory(Path.Combine(rig.Area.SqlFolder, "queries", "m27"));
        File.WriteAllText(Path.Combine(rig.Area.SqlFolder, "queries", "m27", "same.md"), QueryDocumentFormat.Write(docB));
        var b = new WikiQueryItem("queries/m27/same.md", "m27", docB, DateTime.Now);

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [a, b], "tester", Branch, default);

        Assert.True(plan.CanPush, plan.Refusal);
        Assert.Equal(
            [("queries/m26/same.md", "contrib/tester/same.md"), ("queries/m27/same.md", "contrib/tester/same-2.md")],
            plan.Mapping);
    }

    // ---------- 등록 명령 ----------

    [Fact]
    public async Task Register_command_runs_in_the_worktree_and_reads_its_json()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var item = Query(rig.Area);
        var source = Abs(rig.Area, item);
        rig.Process.Reply = start =>
        {
            var rel = "queries/docs/contrib/tester/m26-monthly-returns.md";
            var full = Path.Combine(start.WorkingDirectory, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, "x");
            var json = $$"""{"ok":true,"files":[{"source":{{Json(source)}},"target":{{Json(full)}},"checks":[{"level":"ok","message":"형식 맞음"},{"level":"warn","message":"설명이 짧음"}]}]}""";
            return new ExternalProcessResult(0, json, "");
        };

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [item], "tester", Branch, default);

        var start = Assert.Single(rig.Process.Starts);
        Assert.Equal(Path.Combine(plan.WorktreePath, "nl2sql", "bin", "py"), start.FileName);
        Assert.Equal(["queries/scripts/register.py", "--author", "tester", source], start.Arguments);
        Assert.Equal(plan.WorktreePath, start.WorkingDirectory);
        Assert.Equal(TimeSpan.FromSeconds(120), start.Timeout);
        Assert.True(plan.CanPush, plan.Refusal);
        Assert.Equal([("queries/m26/monthly-returns.md", "queries/docs/contrib/tester/m26-monthly-returns.md")], plan.Mapping);
        Assert.Equal(2, plan.Checks.Count);
        Assert.Equal(new TeamCheck("ok", "형식 맞음", "queries/m26/monthly-returns.md"), plan.Checks[0]);
        Assert.Equal("warn", plan.Checks[1].Level);
    }

    [Fact]
    public async Task Register_command_on_path_runs_as_is()
    {
        var rig = Make("""{"register":{"command":["register-sql"]}}""");
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;

        await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.Equal("register-sql", rig.Process.Starts.Single().FileName);
    }

    [Fact]
    public async Task Register_command_errors_block_the_push_and_remove_the_worktree()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var item = Query(rig.Area);
        rig.Process.Reply = _ => new ExternalProcessResult(1,
            $$"""{"ok":false,"files":[{"source":{{Json(Abs(rig.Area, item))}},"target":"queries/docs/contrib/tester/a.md","checks":[{"level":"error","message":"tables 가 비었습니다"}]}]}""", "");

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [item], "tester", Branch, default);

        Assert.False(plan.CanPush);
        Assert.NotNull(plan.Refusal);
        Assert.Contains(plan.Checks, c => c is { Level: "error", Message: "tables 가 비었습니다" });
        Assert.Contains("remove:" + Branch, rig.Git.Calls);
        Assert.False(Directory.Exists(plan.WorktreePath));
    }

    [Fact]
    public async Task Register_command_that_is_not_json_is_one_error_check_with_the_last_stderr_line()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        rig.Process.Reply = _ => new ExternalProcessResult(2, "usage: register.py", "Traceback\nModuleNotFoundError: yaml\n");

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.False(plan.CanPush);
        var check = Assert.Single(plan.Checks);
        Assert.Equal("error", check.Level);
        Assert.Contains("ModuleNotFoundError: yaml", check.Message);
        Assert.Contains("remove:" + Branch, rig.Git.Calls);
    }

    [Fact]
    public async Task Register_command_usage_error_json_shows_its_message()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        rig.Process.Reply = _ => new ExternalProcessResult(2, """{"ok":false,"error":"--author 가 없습니다"}""", "");

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.Contains("--author 가 없습니다", Assert.Single(plan.Checks).Message);
    }

    [Fact]
    public async Task Register_command_that_cannot_start_or_times_out_is_an_error_check()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        rig.Process.Reply = _ => throw new ExternalProcessException("not found");

        var missing = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);
        rig.Process.Reply = _ => new ExternalProcessResult(-1, "", "", TimedOut: true);
        var slow = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.Equal("error", Assert.Single(missing.Checks).Level);
        Assert.Equal("error", Assert.Single(slow.Checks).Level);
        Assert.False(missing.CanPush);
        Assert.False(slow.CanPush);
    }

    [Fact]
    public async Task Changes_outside_the_contrib_folder_are_refused()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        rig.Process.Reply = start =>
        {
            Directory.CreateDirectory(Path.Combine(start.WorkingDirectory, "queries", "docs", "contrib", "tester"));
            File.WriteAllText(Path.Combine(start.WorkingDirectory, "queries", "docs", "contrib", "tester", "a.md"), "x");
            File.WriteAllText(Path.Combine(start.WorkingDirectory, "index.md"), "x");
            return new ExternalProcessResult(0, """{"ok":true,"files":[]}""", "");
        };

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.False(plan.CanPush);
        Assert.Equal(WikiTextF(TeamText.OutsideContrib, "index.md"), plan.Refusal);
        Assert.Contains("remove:" + Branch, rig.Git.Calls);
    }

    [Fact]
    public async Task No_changes_are_refused()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.False(plan.CanPush);
        Assert.Equal(TeamText.NoChanges, plan.Refusal);
        Assert.Contains("remove:" + Branch, rig.Git.Calls);
    }

    // ---------- AI 맞춤 ----------

    [Fact]
    public async Task Ai_adapt_runs_in_the_worktree_with_the_files_attached()
    {
        var rig = Make();
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var item = Query(rig.Area);
        rig.Agent.Script = request =>
        {
            var dir = Path.Combine(request.Folder, "contrib", "tester");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "returns-by-plant.md"), "adapted");
            return [new AiFinal("ok", null, null)];
        };

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [item], "tester", Branch, default);

        var request = Assert.Single(rig.Agent.Requests);
        Assert.Equal(plan.WorktreePath, request.Folder);
        Assert.Equal(WikiToolProfile.Ingest, request.Profile);
        Assert.Equal(TimeSpan.FromSeconds(300), request.Timeout);
        Assert.Contains("contrib/tester", request.Prompt);
        var file = Assert.Single(request.Files!);
        Assert.Equal(File.ReadAllText(Abs(rig.Area, item)), file.Text);
        Assert.Single(rig.Consent.Asked);
        Assert.True(plan.CanPush, plan.Refusal);
        Assert.Equal([("queries/m26/monthly-returns.md", "contrib/tester/returns-by-plant.md")], plan.Mapping);
    }

    [Fact]
    public async Task Ai_adapt_asks_consent_before_any_git_work()
    {
        var rig = Make();
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        int? gitCallsAtAsk = null;
        rig.Consent.OnAsk = () => gitCallsAtAsk = rig.Git.Calls.Count;

        await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.Equal(0, gitCallsAtAsk); // 확인 창은 UI 문맥에서, fetch(스레드 풀로 넘어가는 첫 await) 전에 뜬다
    }

    [Fact]
    public async Task Ai_adapt_failure_falls_back_to_plain_copy_with_a_warning()
    {
        var rig = Make();
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        rig.Agent.Script = request =>
        {
            File.WriteAllText(Path.Combine(request.Folder, "half-written.md"), "x");
            return [new AiError("boom", "x")];
        };

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.True(plan.CanPush, plan.Refusal);
        Assert.Contains(plan.Checks, c => c.Level == "warn" && c.Message == TeamText.AiFailed);
        Assert.Equal([new TeamChange("A", "contrib/tester/monthly-returns.md")], plan.Changes);
        Assert.Equal(Branch, plan.Branch);
    }

    [Fact]
    public async Task Ai_adapt_without_consent_copies_as_is_with_a_warning()
    {
        var rig = Make(allowConsent: false);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.Empty(rig.Agent.Requests);
        Assert.True(plan.CanPush, plan.Refusal);
        Assert.Contains(plan.Checks, c => c.Level == "warn" && c.Message == TeamText.AiConsentRefused);
    }

    // ---------- push ----------

    [Fact]
    public async Task Push_commits_pushes_marks_shared_removes_the_worktree_and_builds_the_merge_request_url()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var a = Query(rig.Area, "지난달 공장별 반품 건수", "a.md");
        var b = Query(rig.Area, "반품 사유 상위 10", "b.md");
        rig.Process.Reply = start =>
        {
            var dir = Path.Combine(start.WorkingDirectory, "queries", "docs", "contrib", "tester");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "a.md"), "x");
            File.WriteAllText(Path.Combine(dir, "b.md"), "y");
            return new ExternalProcessResult(0,
                $$"""{"ok":true,"files":[{"source":{{Json(Abs(rig.Area, a))}},"target":"queries/docs/contrib/tester/a.md","checks":[]},{"source":{{Json(Abs(rig.Area, b))}},"target":"queries/docs/contrib/tester/b.md","checks":[]}]}""", "");
        };
        var plan = await rig.Service.PrepareAsync(target, rig.Area, [a, b], "tester", Branch, default);
        Assert.True(plan.CanPush, plan.Refusal);

        var result = await rig.Service.PushAsync(plan, rig.Area, "tester", default);

        Assert.True(result.Ok, result.Message);
        Assert.Contains("commit:share: 지난달 공장별 반품 건수 (+1)", rig.Git.Calls);
        Assert.Contains("push:" + Branch, rig.Git.Calls);
        Assert.Equal("remove:" + Branch, rig.Git.Calls[^1]);
        Assert.True((await result.Marking!).Ok);
        var marked = Assert.Single(rig.Marks.Shared);
        Assert.Equal(plan.Mapping, marked);
        Assert.NotNull(result.MergeRequestUrl);
        Assert.StartsWith("https://gitlab.example.com/team/sql-wiki/-/merge_requests/new?", result.MergeRequestUrl, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", result.MergeRequestUrl, StringComparison.Ordinal);
        var url = Uri.UnescapeDataString(result.MergeRequestUrl);
        Assert.Contains("merge_request[target_branch]=main", url);
        Assert.Contains("merge_request[title]=지난달 공장별 반품 건수 외 1건", url);
        Assert.Contains("- 지난달 공장별 반품 건수\n- 반품 사유 상위 10\n\n머지 뒤 graphify 재빌드: make graph\nOranda 에서 올림", url);
    }

    [Fact]
    public async Task Push_failure_keeps_the_worktree_and_a_retry_does_not_commit_twice()
    {
        var rig = Make(aiOn: false);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);
        rig.Git.Pushes.Enqueue(new GitOutcome(false, "remote: HTTP Basic: Access denied"));

        var first = await rig.Service.PushAsync(plan, rig.Area, "tester", default);

        Assert.False(first.Ok);
        Assert.Contains("Access denied", first.Message);
        Assert.True(Directory.Exists(plan.WorktreePath));
        Assert.DoesNotContain(rig.Git.Calls, c => c.StartsWith("remove:", StringComparison.Ordinal));
        Assert.Empty(rig.Marks.Shared);

        var second = await rig.Service.PushAsync(plan, rig.Area, "tester", default);

        Assert.True(second.Ok, second.Message);
        Assert.Single(rig.Git.Calls, c => c.StartsWith("commit:", StringComparison.Ordinal));
        await second.Marking!;
        Assert.Single(rig.Marks.Shared);
        Assert.False(Directory.Exists(plan.WorktreePath));
    }

    [Fact]
    public async Task Push_without_a_ready_plan_is_refused()
    {
        var rig = Make();
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area, status: QueryStatus.PendingReview)], "tester", Branch, default);

        var result = await rig.Service.PushAsync(plan, rig.Area, "tester", default);

        Assert.False(result.Ok);
        Assert.DoesNotContain(rig.Git.Calls, c => c.StartsWith("push:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Merge_request_description_uses_the_default_after_merge_sentence_by_kind()
    {
        var rig = Make(aiOn: false);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        var result = await rig.Service.PushAsync(plan, rig.Area, "tester", default);

        Assert.Contains(TeamText.AfterMergeKarpathy, Uri.UnescapeDataString(result.MergeRequestUrl!));
        Assert.Contains("commit:share: 지난달 공장별 반품 건수", rig.Git.Calls);
    }

    [Fact]
    public async Task Cancel_removes_the_worktree_and_branch()
    {
        var rig = Make(aiOn: false);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        await rig.Service.CancelAsync(plan, default);

        Assert.Equal("remove:" + Branch, rig.Git.Calls[^1]);
        Assert.False(Directory.Exists(plan.WorktreePath));
    }

    // ---------- 반영 확인 ----------

    [Fact]
    public async Task Refresh_merged_marks_shared_queries_found_on_the_default_branch()
    {
        var rig = Make();
        Query(rig.Area, "가", "a.md", QueryStatus.Personal);
        var shared = Query(rig.Area, "나", "b.md", QueryStatus.Shared);
        RewriteTeamPath(rig.Area, shared, "contrib/tester/b.md");
        var waiting = Query(rig.Area, "다", "c.md", QueryStatus.Shared);
        RewriteTeamPath(rig.Area, waiting, "contrib/tester/c.md");
        rig.Git.OnDefault.Add("contrib/tester/b.md");

        var changed = await rig.Service.RefreshMergedAsync(TeamFolder, rig.Area, default);

        Assert.Equal(new TeamMergeCheck(1, null), changed);
        Assert.Equal("fetch", rig.Git.Calls[0]);
        Assert.Equal(["queries/m26/b.md"], Assert.Single(rig.Marks.Merged));
    }

    [Fact]
    public async Task Refresh_merged_with_nothing_merged_does_not_mark()
    {
        var rig = Make();
        var shared = Query(rig.Area, "나", "b.md", QueryStatus.Shared);
        RewriteTeamPath(rig.Area, shared, "contrib/tester/b.md");

        Assert.Equal(0, (await rig.Service.RefreshMergedAsync(TeamFolder, rig.Area, default)).Changed);
        Assert.Empty(rig.Marks.Merged);
    }

    // ---------- 고침 1차 ----------

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // 쿼리 문서에는 접속이 없다: 등록 흐름이 알 수 없는 접속을 가리듯 설정과 관계없이 늘 살핀다
    public async Task Ai_adapt_is_skipped_when_the_value_scan_finds_values(bool mask)
    {
        var rig = Make(mask: mask);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var item = Query(rig.Area, sql: "SELECT * FROM TB_RTN_HDR WHERE X = 'A01'");

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [item], "tester", Branch, default);

        Assert.Empty(rig.Agent.Requests);
        Assert.Empty(rig.Consent.Asked);
        Assert.True(plan.CanPush, plan.Refusal);
        Assert.Contains(plan.Checks, c => c.Level == "warn" && c.Message == TeamText.AiValuesLeft);
        Assert.Equal([new TeamChange("A", "contrib/tester/monthly-returns.md")], plan.Changes);
    }

    [Fact]
    public async Task Ai_adapt_with_masking_and_clean_sql_still_runs()
    {
        var rig = Make(mask: true);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        rig.Agent.Script = request =>
        {
            Directory.CreateDirectory(Path.Combine(request.Folder, "contrib", "tester"));
            File.WriteAllText(Path.Combine(request.Folder, "contrib", "tester", "monthly-returns.md"), "x");
            return [new AiFinal("ok", null, null)];
        };

        await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.Single(rig.Agent.Requests);
    }

    [Fact]
    public async Task Ai_adapt_leaves_unmatched_queries_without_a_team_path()
    {
        var rig = Make();
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var a = Query(rig.Area, "가", "a.md");
        var b = Query(rig.Area, "나", "b.md");
        rig.Agent.Script = request =>
        {
            Directory.CreateDirectory(Path.Combine(request.Folder, "contrib", "tester"));
            File.WriteAllText(Path.Combine(request.Folder, "contrib", "tester", "merged-doc.md"), "x");
            return [new AiFinal("ok", null, null)];
        };

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [a, b], "tester", Branch, default);

        Assert.True(plan.CanPush, plan.Refusal);
        Assert.Equal([("queries/m26/a.md", ""), ("queries/m26/b.md", "")], plan.Mapping);
    }

    [Fact]
    public async Task Refresh_merged_never_marks_a_query_without_a_team_path()
    {
        var rig = Make();
        Query(rig.Area, "나", "b.md", QueryStatus.Shared);
        rig.Git.OnDefault.Add("contrib/tester");
        rig.Git.OnDefault.Add("");

        Assert.Equal(0, (await rig.Service.RefreshMergedAsync(TeamFolder, rig.Area, default)).Changed);
        Assert.Empty(rig.Marks.Merged);
    }

    [Fact]
    public async Task Push_refuses_when_the_change_list_comes_back_empty_without_an_earlier_commit()
    {
        var rig = Make(aiOn: false);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);
        rig.Git.ChangesFail = true;

        var result = await rig.Service.PushAsync(plan, rig.Area, "tester", default);

        Assert.False(result.Ok);
        Assert.Equal(TeamText.NothingCommitted, result.Message);
        Assert.DoesNotContain(rig.Git.Calls, c => c.StartsWith("push:", StringComparison.Ordinal) || c.StartsWith("commit:", StringComparison.Ordinal));
        Assert.True(Directory.Exists(plan.WorktreePath));
    }

    [Fact]
    public async Task Push_refuses_changes_outside_contrib_that_appeared_after_the_preview()
    {
        var rig = Make(aiOn: false);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);
        File.WriteAllText(Path.Combine(plan.WorktreePath, "index.md"), "x");

        var result = await rig.Service.PushAsync(plan, rig.Area, "tester", default);

        Assert.False(result.Ok);
        Assert.Equal(WikiTextF(TeamText.OutsideContrib, "index.md"), result.Message);
        Assert.DoesNotContain(rig.Git.Calls, c => c.StartsWith("commit:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Push_refuses_contrib_changes_that_differ_from_the_preview()
    {
        var rig = Make(aiOn: false);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);
        File.WriteAllText(Path.Combine(plan.WorktreePath, "contrib", "tester", "extra.md"), "x");

        var result = await rig.Service.PushAsync(plan, rig.Area, "tester", default);

        Assert.False(result.Ok);
        Assert.Equal(TeamText.ChangedSincePreview, result.Message);
        Assert.DoesNotContain(rig.Git.Calls, c => c.StartsWith("commit:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Prepare_refuses_when_the_preview_diff_is_empty()
    {
        var rig = Make(aiOn: false);
        rig.Git.Diff = "";
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.False(plan.CanPush);
        Assert.Equal(TeamText.NoPreview, plan.Refusal);
        Assert.Contains("remove:" + Branch, rig.Git.Calls);
        Assert.False(Directory.Exists(plan.WorktreePath));
    }

    [Fact]
    public async Task Register_output_with_noise_before_the_json_is_read()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var item = Query(rig.Area);
        rig.Process.Reply = start =>
        {
            var dir = Path.Combine(start.WorkingDirectory, "queries", "docs", "contrib", "tester");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "a.md"), "x");
            return new ExternalProcessResult(0, "loading model...\n" + $$"""{"ok":true,"files":[{"source":{{Json(Abs(rig.Area, item))}},"target":"queries/docs/contrib/tester/a.md","checks":[]}]}""" + "\n", "");
        };

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [item], "tester", Branch, default);

        Assert.True(plan.CanPush, plan.Refusal);
        Assert.Equal([("queries/m26/monthly-returns.md", "queries/docs/contrib/tester/a.md")], plan.Mapping);
    }

    [Fact]
    public async Task Register_ok_false_with_exit_zero_is_an_error()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var item = Query(rig.Area);
        rig.Process.Reply = _ =>
        {
            return new ExternalProcessResult(0, $$"""{"ok":false,"files":[{"source":{{Json(Abs(rig.Area, item))}},"target":"queries/docs/contrib/tester/a.md","checks":[]}]}""", "");
        };

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [item], "tester", Branch, default);

        Assert.False(plan.CanPush);
        Assert.Single(plan.Checks, c => c.Level == "error");
    }

    [Fact]
    public async Task Register_output_shown_in_checks_hides_credentials()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        rig.Process.Reply = _ => new ExternalProcessResult(1, "", "fatal: could not read https://kim:s3@cret@gitlab.example.com/team/x.git\n");

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        var check = Assert.Single(plan.Checks);
        Assert.DoesNotContain("s3", check.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("cret", check.Message, StringComparison.Ordinal);
        Assert.Contains("https://gitlab.example.com/team/x.git", check.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Register_warns_about_queries_missing_from_the_output_or_targets_outside_the_worktree()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var a = Query(rig.Area, "가", "a.md");
        var b = Query(rig.Area, "나", "b.md");
        rig.Process.Reply = start =>
        {
            Directory.CreateDirectory(Path.Combine(start.WorkingDirectory, "queries", "docs", "contrib", "tester"));
            File.WriteAllText(Path.Combine(start.WorkingDirectory, "queries", "docs", "contrib", "tester", "a.md"), "x");
            return new ExternalProcessResult(0, $$"""{"ok":true,"files":[{"source":{{Json(Abs(rig.Area, a))}},"target":"/elsewhere/a.md","checks":[]}]}""", "");
        };

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [a, b], "tester", Branch, default);

        Assert.Contains(plan.Checks, c => c.Level == "warn" && c.Source == "queries/m26/a.md" && c.Message.Contains("/elsewhere/a.md", StringComparison.Ordinal));
        Assert.Contains(plan.Checks, c => c is { Level: "warn", Source: "queries/m26/b.md" } && c.Message == TeamText.RegisterMissingFile);
        Assert.Empty(plan.Mapping);
    }

    [Fact]
    public async Task Register_ok_without_files_warns_for_every_query()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var a = Query(rig.Area, "가", "a.md");
        var b = Query(rig.Area, "나", "b.md");
        rig.Process.Reply = _ => new ExternalProcessResult(0, """{"ok":true}""", "");

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [a, b], "tester", Branch, default);

        Assert.Equal(["queries/m26/a.md", "queries/m26/b.md"],
            plan.Checks.Where(c => c.Level == "warn" && c.Message == TeamText.RegisterMissingFile).Select(c => c.Source).ToArray());
    }

    [Fact]
    public async Task Register_that_cannot_run_suggests_the_other_methods()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        rig.Process.Reply = _ => throw new ExternalProcessException("%1 is not a valid Win32 application");
        var start = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);
        rig.Process.Reply = _ => new ExternalProcessResult(127, "", "sh: nl2sql/bin/py: not found\n");
        var notFound = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.EndsWith(TeamText.RegisterOtherMethods, Assert.Single(start.Checks).Message, StringComparison.Ordinal);
        Assert.EndsWith(TeamText.RegisterOtherMethods, Assert.Single(notFound.Checks).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Prepare_uses_the_team_config_of_the_fetched_default_branch()
    {
        var rig = Make(RegisterConfig);
        rig.Git.WorktreeConfig = """{"contrib":{"folder":"team/{author}"},"register":{"command":["origin-register"]}}""";
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        rig.Process.Reply = start =>
        {
            Directory.CreateDirectory(Path.Combine(start.WorkingDirectory, "team", "tester"));
            File.WriteAllText(Path.Combine(start.WorkingDirectory, "team", "tester", "a.md"), "x");
            return new ExternalProcessResult(0, """{"ok":true,"files":[]}""", "");
        };

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.Equal("origin-register", rig.Process.Starts.Single().FileName);
        Assert.Equal("team/tester", plan.ContribFolder);
        Assert.True(plan.CanPush, plan.Refusal);
    }

    [Fact]
    public async Task Prepare_without_a_register_command_on_the_default_branch_is_an_error()
    {
        var rig = Make(RegisterConfig);
        rig.Git.WorktreeConfig = """{"kind":"graphify"}""";
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.Empty(rig.Process.Starts);
        Assert.False(plan.CanPush);
        Assert.StartsWith(TeamText.RegisterNoCommand, Assert.Single(plan.Checks).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("D", false)]
    [InlineData("M", false)]
    [InlineData("D", true)]
    [InlineData("M", true)]
    public async Task Deleted_or_modified_files_outside_contrib_are_refused(string status, bool ai)
    {
        var rig = Make(aiOn: ai);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        rig.Agent.Script = request =>
        {
            Directory.CreateDirectory(Path.Combine(request.Folder, "contrib", "tester"));
            File.WriteAllText(Path.Combine(request.Folder, "contrib", "tester", "monthly-returns.md"), "x");
            return [new AiFinal("ok", null, null)];
        };
        rig.Git.Extra.Add(new TeamChange(status, "index.md"));

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.Equal(ai ? 1 : 0, rig.Agent.Requests.Count);
        Assert.False(plan.CanPush);
        Assert.Equal(WikiTextF(TeamText.OutsideContrib, "index.md"), plan.Refusal);
        Assert.False(Directory.Exists(plan.WorktreePath));
    }

    [Fact]
    public async Task Prepare_cancellation_removes_the_worktree()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        using var cts = new CancellationTokenSource();
        string? worktree = null;
        rig.Process.Reply = start =>
        {
            worktree = start.WorkingDirectory;
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, cts.Token));

        Assert.NotNull(worktree);
        Assert.False(Directory.Exists(worktree));
        Assert.Equal("remove:" + Branch, rig.Git.Calls[^1]);
    }

    [Fact]
    public async Task Cancel_on_a_refused_plan_does_nothing()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var early = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area, status: QueryStatus.PendingReview)], "tester", Branch, default);
        var late = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default); // 변경 없음 → 거부(이미 지움)
        var before = rig.Git.Calls.Count;

        await rig.Service.CancelAsync(early, default);
        await rig.Service.CancelAsync(late, default);

        Assert.False(late.CanPush);
        Assert.Equal(before, rig.Git.Calls.Count);
    }

    [Fact]
    public async Task Cancel_removes_even_when_its_token_is_already_cancelled()
    {
        var rig = Make(aiOn: false);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await rig.Service.CancelAsync(plan, cts.Token);

        Assert.False(Directory.Exists(plan.WorktreePath));
    }

    // ---------- 글 ----------

    [Fact]
    public void Every_team_text_has_an_english_entry()
    {
        var korean = typeof(TeamText).GetFields()
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Where(s => s.Any(c => c is >= '가' and <= '힣'))
            .ToList();

        Assert.True(korean.Count > 10);
        Assert.Empty(korean.Where(s => !LiteralTranslator.Table.ContainsKey(s)));
    }

    [Fact]
    public void Adapt_prompt_names_the_contrib_folder_and_keeps_sql()
    {
        var prompt = TeamSharePrompts.Adapt("queries/docs/contrib/tester", ["a.md", "b.md"]);

        Assert.Contains("queries/docs/contrib/tester", prompt);
        Assert.Contains("a.md", prompt);
        Assert.Contains("b.md", prompt);
        Assert.Contains("SQL", prompt);
    }

    // ---------- 마지막 검토 고침 ----------

    [Fact]
    public async Task Register_command_gets_the_cleaned_author_name_used_for_the_contrib_folder()
    {
        var rig = Make(RegisterConfig);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var item = Query(rig.Area);
        var source = Abs(rig.Area, item);
        rig.Process.Reply = start =>
        {
            // 팀 register.py 처럼 받은 --author 로 기여 폴더를 만든다.
            var author = start.Arguments[start.Arguments.ToList().IndexOf("--author") + 1];
            var rel = $"queries/docs/contrib/{author}/m26-monthly-returns.md";
            var full = Path.Combine(start.WorkingDirectory, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, "x");
            return new ExternalProcessResult(0, $$"""{"ok":true,"files":[{"source":{{Json(source)}},"target":{{Json(rel)}},"checks":[]}]}""", "");
        };

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [item], "Hong Gildong", "contrib/Hong-Gildong/20261215-returns", default);

        Assert.Equal(["queries/scripts/register.py", "--author", "Hong-Gildong", source], Assert.Single(rig.Process.Starts).Arguments);
        Assert.True(plan.CanPush, plan.Refusal);
        Assert.Equal([new TeamChange("A", "queries/docs/contrib/Hong-Gildong/m26-monthly-returns.md")], plan.Changes);
    }

    [Theory]
    [InlineData(TeamShareMethod.RegisterCommand)]
    [InlineData(TeamShareMethod.AiAdapt)]
    [InlineData(TeamShareMethod.PlainCopy)]
    public async Task Literal_values_left_in_a_query_warn_but_do_not_block(TeamShareMethod method)
    {
        var rig = Make(method == TeamShareMethod.RegisterCommand ? RegisterConfig : null, aiOn: method == TeamShareMethod.AiAdapt);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))! with { Method = method };
        var item = Query(rig.Area, sql: "SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'A01'");
        var clean = Query(rig.Area, "반품 건수", "clean.md", sql: "SELECT COUNT(*) FROM TB_RTN_HDR WHERE PLANT_CD = :plant");
        var source = Abs(rig.Area, item);
        var cleanSource = Abs(rig.Area, clean);
        rig.Process.Reply = start =>
        {
            var dir = Path.Combine(start.WorkingDirectory, "queries", "docs", "contrib", "tester");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "a.md"), "x");
            File.WriteAllText(Path.Combine(dir, "b.md"), "y");
            return new ExternalProcessResult(0,
                $$"""{"ok":true,"files":[{"source":{{Json(source)}},"target":"queries/docs/contrib/tester/a.md","checks":[]},{"source":{{Json(cleanSource)}},"target":"queries/docs/contrib/tester/b.md","checks":[]}]}""", "");
        };

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [item, clean], "tester", Branch, default);

        Assert.True(plan.CanPush, plan.Refusal);
        var warn = Assert.Single(plan.Checks, c => c.Source == item.RelativePath && c.Message.StartsWith("값이 남아 있습니다", StringComparison.Ordinal));
        Assert.Equal("warn", warn.Level);
        Assert.Equal(WikiTextF(TeamText.ValuesLeftWarn, 1), warn.Message);
        Assert.DoesNotContain(plan.Checks, c => c.Source == clean.RelativePath && c.Message.StartsWith("값이 남아 있습니다", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Push_returns_while_the_area_lock_is_held_and_marks_after_it_is_released()
    {
        var rig = Make(aiOn: false);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Marks.Lock = held.Task; // 정리가 업무 잠금을 쥐고 AI 를 돌리는 중
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        var push = rig.Service.PushAsync(plan, rig.Area, "tester", default);
        var finished = await Task.WhenAny(push, Task.Delay(TimeSpan.FromSeconds(10)));

        Assert.Same(push, finished);
        var result = await push;
        Assert.True(result.Ok, result.Message);
        Assert.NotNull(result.MergeRequestUrl);
        Assert.False(Directory.Exists(plan.WorktreePath)); // worktree 는 표시를 기다리지 않고 지웠다
        Assert.NotNull(result.Marking);
        Assert.False(result.Marking.IsCompleted);
        Assert.Empty(rig.Marks.Shared);

        held.SetResult();
        var mark = await result.Marking.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(mark.Ok);
        Assert.Equal(plan.Mapping, Assert.Single(rig.Marks.Shared));
    }

    [Fact]
    public async Task A_failed_background_mark_reports_the_mark_failed_text()
    {
        var rig = Make(aiOn: false);
        rig.Marks.Outcome = new WikiFileOutcome(false, "파일을 처리하지 못했습니다: busy");
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        var result = await rig.Service.PushAsync(plan, rig.Area, "tester", default);
        var mark = await result.Marking!;

        Assert.True(result.Ok);
        Assert.False(mark.Ok);
        Assert.StartsWith("올렸으나 개인 위키에 올림 표시를 남기지 못했습니다", mark.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Git_failure_lines_shown_by_the_service_hide_passwords_with_an_at_sign()
    {
        var rig = Make(aiOn: false);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        rig.Git.Fetch = new GitOutcome(false, "fatal: unable to access 'https://u:p@ss@gitlab.example.com/team/sql-wiki.git/'");

        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);

        Assert.Contains("https://gitlab.example.com/team/sql-wiki.git/", plan.Refusal, StringComparison.Ordinal);
        Assert.DoesNotContain("ss@", plan.Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refresh_merged_counts_changed_files_even_without_a_git_record()
    {
        var rig = Make();
        rig.Marks.Outcome = new WikiFileOutcome(true, "", "바꿨습니다. git 이 없어 기록은 남기지 않았습니다");
        var shared = Query(rig.Area, "나", "b.md", QueryStatus.Shared);
        RewriteTeamPath(rig.Area, shared, "contrib/tester/b.md");
        rig.Git.OnDefault.Add("contrib/tester/b.md");

        var check = await rig.Service.RefreshMergedAsync(TeamFolder, rig.Area, default);

        Assert.Equal(new TeamMergeCheck(1, "바꿨습니다. git 이 없어 기록은 남기지 않았습니다"), check);
    }

    [Fact]
    public async Task Inspect_removes_stale_app_worktrees_of_this_repository_only()
    {
        var rig = Make(aiOn: false);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var active = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);
        Assert.True(active.CanPush, active.Refusal);
        var repoFolder = Path.GetDirectoryName(active.WorktreePath)!;
        var stale = Path.Combine(repoFolder, "contrib_tester_20261214-old");
        Directory.CreateDirectory(stale);
        var otherRepo = Path.Combine(DataDir, "team-wiki", "ffffffff", "contrib_tester_x");
        var outside = Path.Combine(_root, "elsewhere", "contrib_tester_y");
        rig.Git.Worktrees.AddRange(
        [
            new TeamWorktree(TeamFolder, "main"), // 사용자 체크아웃
            new TeamWorktree(active.WorktreePath, active.Branch), // 이 창이 미리 본 것
            new TeamWorktree(stale, "contrib/tester/20261214-old"), // 앞선 실행이 남긴 것
            new TeamWorktree(otherRepo, "contrib/tester/x"), // 다른 저장소의 앱 폴더
            new TeamWorktree(outside, "contrib/tester/y"), // 앱 폴더 밖
        ]);

        await rig.Service.InspectAsync(TeamFolder, default);

        Assert.Equal([stale], rig.Git.Removed);
        Assert.Contains("remove:contrib/tester/20261214-old", rig.Git.Calls);
        Assert.False(Directory.Exists(stale));
        Assert.True(Directory.Exists(active.WorktreePath));

        // 미리 본 것을 지운 뒤에는 남은 것이 아니다(다시 살펴도 지울 것이 없다).
        await rig.Service.CancelAsync(active, default);
        rig.Git.Removed.Clear();
        rig.Git.Worktrees.RemoveAll(w => w.Path == active.WorktreePath || w.Path == stale);
        await rig.Service.InspectAsync(TeamFolder, default);
        Assert.Empty(rig.Git.Removed);
    }

    [Fact]
    public async Task Inspect_sweep_never_deletes_a_non_contrib_branch()
    {
        var rig = Make(aiOn: false);
        var target = (await rig.Service.InspectAsync(TeamFolder, default))!;
        var plan = await rig.Service.PrepareAsync(target, rig.Area, [Query(rig.Area)], "tester", Branch, default);
        var repoFolder = Path.GetDirectoryName(plan.WorktreePath)!;
        await rig.Service.CancelAsync(plan, default);
        rig.Git.Removed.Clear();
        var detached = Path.Combine(repoFolder, "detached");
        var main = Path.Combine(repoFolder, "main-copy");
        rig.Git.Worktrees.AddRange([new TeamWorktree(detached, null), new TeamWorktree(main, "main")]);

        await rig.Service.InspectAsync(TeamFolder, default);

        Assert.Equal([detached, main], rig.Git.Removed);
        Assert.DoesNotContain("remove:main", rig.Git.Calls);
    }

    private static void RewriteTeamPath(SqlWikiArea area, WikiQueryItem item, string teamPath)
    {
        var path = Abs(area, item);
        File.WriteAllText(path, QueryDocumentFormat.Write(item.Document! with { TeamPath = teamPath }));
    }

    private static string WikiTextF(string template, params object[] args) => Oranda.App.Features.Ai.Wiki.WikiText.F(template, args);

    private static string Json(string s) => System.Text.Json.JsonSerializer.Serialize(s);
}
