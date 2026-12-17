using System.Runtime.CompilerServices;
using System.Text;
using Oranda.App.Features.Ai.Wiki;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.App.Features.Localization;
using Oranda.Core.Settings;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Wiki.Register;

/// <summary>등록 파일 쓰기 · 넣기(ingest) · 커밋/되돌리기 흐름. 실제 git·claude 는 부르지 않는다.</summary>
public sealed class WikiRegisterServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "oranda-reg-" + Guid.NewGuid().ToString("N"));

    public WikiRegisterServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private sealed class FakeGit : ILocalGit
    {
        public List<string> Calls { get; } = [];

        public bool CommitOk { get; set; } = true;

        public Func<string, bool>? CommitOkFor { get; set; }

        public Action? OnReset { get; set; }

        public bool IsRepo { get; set; } = true;

        public bool RestoreOk { get; set; } = true;

        public Action? OnRestore { get; set; }

        public Task<bool> IsRepositoryAsync(string folder) => Task.FromResult(IsRepo);

        public Task<GitOutcome> RestoreAsync(string folder, string relativePath, CancellationToken ct)
        {
            Calls.Add("restore:" + relativePath);
            if (RestoreOk) OnRestore?.Invoke();
            return Task.FromResult(new GitOutcome(RestoreOk, RestoreOk ? "" : "restore 실패"));
        }

        public Task<GitOutcome> InitAsync(string folder, CancellationToken ct) => Task.FromResult(new GitOutcome(true, ""));

        public Task<GitOutcome> CommitAllAsync(string folder, string message, string author, CancellationToken ct)
        {
            Calls.Add("commit:" + message);
            var ok = CommitOkFor?.Invoke(message) ?? CommitOk;
            return Task.FromResult(new GitOutcome(ok, ok ? "" : "git 실패"));
        }

        public Task<GitOutcome> ResetHardAsync(string folder, CancellationToken ct)
        {
            Calls.Add("reset");
            OnReset?.Invoke();
            return Task.FromResult(new GitOutcome(true, ""));
        }

        public Task<string?> UserNameAsync(CancellationToken ct) => Task.FromResult<string?>("tester");
    }

    private sealed class FakeRunner : IWikiAgentRunner
    {
        public List<WikiRunRequest> Requests { get; } = [];

        public Func<WikiRunRequest, IEnumerable<AiEvent>> Script { get; set; } = _ => [new AiStarted(null), new AiFinal("ok", null, null)];

        public int Concurrent { get; private set; }

        public int MaxConcurrent { get; private set; }

        public TimeSpan Delay { get; set; } = TimeSpan.Zero;

        public async IAsyncEnumerable<AiEvent> RunAsync(WikiRunRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Requests.Add(request);
            Concurrent++;
            MaxConcurrent = Math.Max(MaxConcurrent, Concurrent);
            try
            {
                if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
                foreach (var e in Script(request)) yield return e;
            }
            finally
            {
                Concurrent--;
            }
        }
    }

    private sealed record Rig(WikiRegisterService Service, FakeGit Git, FakeRunner Runner, SqlWikiArea Area);

    private Rig Make(AiSettings? ai = null, bool createWiki = true)
    {
        var store = new InMemorySettingsStore { Current = new AppSettings { Ai = ai ?? new AiSettings { Driver = AiDriverKind.ClaudeCode } } };
        var settings = new SettingsService(store);
        settings.LoadAsync().GetAwaiter().GetResult();
        var home = Path.Combine(_root, "home");
        if (createWiki)
            SqlWikiScaffold.Create(new SqlWikiSetup("반품", home, WikiAgentKind.ClaudeCode, WikiMode.Skill, "oracle", ["m26"], null, 600, null), new DateOnly(2026, 12, 15));
        var git = new FakeGit();
        var runner = new FakeRunner();
        return new Rig(new WikiRegisterService(settings, git, runner), git, runner, new SqlWikiArea(Guid.NewGuid(), "반품", home));
    }

    private static QueryDocument Doc(string question = "지난달 공장별 반품 건수") =>
        new(question, "설명", "m26", ["TB_RTN_HDR"], [], [], "tester", new DateOnly(2026, 12, 15), "editor", "oracle", QueryStatus.Personal, "SELECT 1 FROM DUAL");

    [Fact]
    public async Task Save_writes_file_and_commits()
    {
        var rig = Make();
        var doc = Doc();

        var saved = await rig.Service.SaveAsync(rig.Area, doc, default);

        Assert.Equal("queries/m26/지난달-공장별-반품-건수.md", saved.RelativePath);
        var path = Path.Combine(rig.Area.SqlFolder, "queries", "m26", "지난달-공장별-반품-건수.md");
        Assert.Equal(QueryDocumentFormat.Write(doc), File.ReadAllText(path));
        Assert.False(File.ReadAllBytes(path).AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        Assert.Equal(["commit:register: 지난달 공장별 반품 건수"], rig.Git.Calls);
        Assert.True(saved.Commit.Ok);
    }

    private static QueryOrigin? OriginOf(Rig rig, string relative) => QueryOrigins.Read(rig.Area.SqlFolder).Queries.GetValueOrDefault(relative);

    [Fact]
    public async Task Update_rewrites_the_file_in_place_and_moves_the_origin_forward()
    {
        var rig = Make();
        var old = QueryOrigin.Of("/src/a.sql", "조회", "OLD");
        var saved = await rig.Service.SaveAsync(rig.Area, Doc(), null, default, origin: old);
        Assert.Equal(old, OriginOf(rig, saved.RelativePath));
        var path = Path.Combine(rig.Area.SqlFolder, saved.RelativePath);
        File.WriteAllText(path, QueryDocumentFormat.Write(Doc() with { Description = "그 사이 사람이 고친 설명" }));
        var origin = QueryOrigin.Of("/src/a.sql", "조회", "NEW");

        var updated = await rig.Service.UpdateAsync(
            rig.Area, saved.RelativePath, current => current with { Question = "다른 질문", Module = "m99", Sql = "SELECT 2 FROM DUAL" }, "update", "tester", _ => true, origin, null, default);

        Assert.Equal((saved.RelativePath, true), (updated.RelativePath, updated.Commit.Ok)); // 질문이 바뀌어도 파일 이름은 그대로
        var doc = QueryDocumentFormat.Read(File.ReadAllText(path))!;
        Assert.Equal(("다른 질문", "그 사이 사람이 고친 설명", "m26", "SELECT 2 FROM DUAL"), (doc.Question, doc.Description, doc.Module, doc.Sql));
        Assert.Equal(origin, OriginOf(rig, saved.RelativePath));
        Assert.Equal([saved.RelativePath], PendingIngest.Read(rig.Area.SqlFolder));
        Assert.Equal("commit:update: 다른 질문", rig.Git.Calls[^1]);
    }

    [Fact]
    public async Task Update_of_a_missing_file_throws_and_writes_nothing()
    {
        var rig = Make();

        await Assert.ThrowsAsync<WikiRegisterException>(() => rig.Service.UpdateAsync(
            rig.Area, "queries/m26/없음.md", current => current, "update", "tester", _ => true, null, null, default));

        Assert.Empty(rig.Git.Calls);
        Assert.Empty(PendingIngest.Read(rig.Area.SqlFolder));
        await rig.Service.SaveAsync(rig.Area, Doc(), default); // 차례를 놓았다
    }

    [Fact]
    public async Task Origins_are_recorded_once_and_follow_delete()
    {
        var rig = Make();
        var saved = await rig.Service.SaveAsync(rig.Area, Doc(), default);
        Assert.Null(OriginOf(rig, saved.RelativePath));
        var origins = new Dictionary<string, QueryOrigin> { [saved.RelativePath] = QueryOrigin.Of("/src/a.sql", null, "K"), ["../밖.md"] = QueryOrigin.Of("/src/b.sql", null, "K") };

        Assert.True((await rig.Service.RecordOriginsAsync(rig.Area, origins, ["/src"], "tester", default)).Ok);
        Assert.True((await rig.Service.RecordOriginsAsync(rig.Area, origins, ["/src"], "tester", default)).Ok);

        Assert.Equal([saved.RelativePath], QueryOrigins.Read(rig.Area.SqlFolder).Queries.Keys);
        Assert.Single(rig.Git.Calls, c => c == "commit:origin: 1 queries"); // 바뀐 것이 없으면 기록하지 않는다
        await rig.Service.DeleteAsync(rig.Area, saved.RelativePath, "tester", default);
        Assert.Empty(QueryOrigins.Read(rig.Area.SqlFolder).Queries);
    }

    [Fact]
    public async Task Save_twice_gets_suffix()
    {
        var rig = Make();
        await rig.Service.SaveAsync(rig.Area, Doc(), default);

        var second = await rig.Service.SaveAsync(rig.Area, Doc(), default);

        Assert.Equal("queries/m26/지난달-공장별-반품-건수-2.md", second.RelativePath);
    }

    [Fact]
    public async Task Save_missing_home_throws_message()
    {
        var rig = Make(createWiki: false);

        var ex = await Assert.ThrowsAsync<WikiRegisterException>(() => rig.Service.SaveAsync(rig.Area, Doc(), default));

        Assert.Contains(rig.Area.Home, ex.Message);
        Assert.Empty(rig.Git.Calls);
    }

    [Fact]
    public async Task Save_survives_commit_failure()
    {
        var rig = Make();
        rig.Git.CommitOk = false;

        var saved = await rig.Service.SaveAsync(rig.Area, Doc(), default);

        Assert.False(saved.Commit.Ok);
        Assert.True(File.Exists(Path.Combine(rig.Area.SqlFolder, "queries", "m26", "지난달-공장별-반품-건수.md")));
    }

    [Fact]
    public async Task Ingest_success_commits()
    {
        var rig = Make();
        var states = new List<WikiIngestState>();
        var progress = new SyncProgress(o => states.Add(o.State));

        var outcome = await rig.Service.IngestAsync(rig.Area, ["queries/m26/a.md"], progress, default);

        Assert.Equal(WikiIngestState.Done, outcome.State);
        Assert.Equal(["commit:wiki: before ingest", "restore:queries", "commit:ingest: 1 queries"], rig.Git.Calls);
        var req = Assert.Single(rig.Runner.Requests);
        Assert.Equal(WikiToolProfile.Ingest, req.Profile);
        Assert.Equal(WikiMode.Skill, req.Mode);
        Assert.Equal(rig.Area.SqlFolder, req.Folder);
        Assert.Equal("/sql-ingest \"queries/m26/a.md\"", req.Prompt.Split('\n')[0]);
        Assert.Equal(TimeSpan.FromSeconds(600), req.Timeout);
        Assert.Equal([WikiIngestState.Running, WikiIngestState.Done], states);
    }

    [Fact]
    public async Task Ingest_failure_resets_and_keeps_raw()
    {
        var rig = Make();
        await rig.Service.SaveAsync(rig.Area, Doc(), default);
        var index = Path.Combine(rig.Area.SqlFolder, "index.md");
        var original = File.ReadAllText(index);
        rig.Git.OnReset = () => File.WriteAllText(index, original);
        rig.Runner.Script = _ =>
        {
            File.WriteAllText(index, "망가진 내용");
            return [new AiStarted(null), new AiError("실패했습니다")];
        };

        var outcome = await rig.Service.IngestAsync(rig.Area, ["queries/m26/지난달-공장별-반품-건수.md"], null, default);

        Assert.Equal(WikiIngestState.Failed, outcome.State);
        Assert.Contains("실패했습니다", outcome.Message);
        Assert.Equal(["commit:register: 지난달 공장별 반품 건수", "commit:wiki: before ingest", "reset"], rig.Git.Calls);
        Assert.Equal(original, File.ReadAllText(index));
        Assert.True(File.Exists(Path.Combine(rig.Area.SqlFolder, "queries", "m26", "지난달-공장별-반품-건수.md")));
    }

    [Fact]
    public async Task Ingest_runs_one_at_a_time_per_area()
    {
        var rig = Make();
        rig.Runner.Delay = TimeSpan.FromMilliseconds(80);

        var a = rig.Service.IngestAsync(rig.Area, ["queries/m26/a.md"], null, default);
        var b = rig.Service.IngestAsync(rig.Area, ["queries/m26/b.md"], null, default);
        await Task.WhenAll(a, b);

        Assert.Equal(1, rig.Runner.MaxConcurrent);
        Assert.Equal(2, rig.Runner.Requests.Count);
    }

    [Fact]
    public async Task Ingest_skipped_without_ai()
    {
        var rig = Make(new AiSettings { Driver = AiDriverKind.None });

        var outcome = await rig.Service.IngestAsync(rig.Area, ["queries/m26/a.md"], null, default);

        Assert.Equal(WikiIngestState.Skipped, outcome.State);
        Assert.Equal(WikiText.L(RegisterText.NoAi), outcome.Message);
        Assert.Equal("AI 설정이 없어 개인 위키 정리를 건너뛰었습니다. 쿼리 파일은 저장되었습니다.", RegisterText.NoAi);
        Assert.Empty(rig.Runner.Requests);
        Assert.Empty(rig.Git.Calls);
    }

    [Fact]
    public async Task Ingest_caller_cancellation_resets_and_returns_failed()
    {
        var rig = Make();
        rig.Runner.Delay = TimeSpan.FromSeconds(30);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var outcome = await rig.Service.IngestAsync(rig.Area, ["queries/m26/a.md"], null, cts.Token);

        Assert.Equal(WikiIngestState.Failed, outcome.State);
        Assert.Equal(["commit:wiki: before ingest", "reset"], rig.Git.Calls);
    }

    [Fact]
    public async Task Ingest_refuses_to_run_when_the_pre_commit_fails_and_keeps_the_raw_file()
    {
        var rig = Make();
        rig.Git.CommitOk = false;
        var saved = await rig.Service.SaveAsync(rig.Area, Doc(), default);
        Assert.False(saved.Commit.Ok);
        rig.Runner.Script = _ => [new AiError("실패")];

        var outcome = await rig.Service.IngestAsync(rig.Area, [saved.RelativePath], null, default);

        Assert.Equal(WikiIngestState.Skipped, outcome.State);
        Assert.Contains("git 실패", outcome.Message);
        Assert.Empty(rig.Runner.Requests);
        Assert.DoesNotContain("reset", rig.Git.Calls);
        Assert.True(File.Exists(Path.Combine(rig.Area.SqlFolder, "queries", "m26", "지난달-공장별-반품-건수.md")));
    }

    [Fact]
    public async Task Save_waits_for_a_running_ingest_of_the_same_area()
    {
        var rig = Make();
        var target = Path.Combine(rig.Area.SqlFolder, "queries", "m26", "지난달-공장별-반품-건수.md");
        var existedWhileRunning = true;
        rig.Runner.Delay = TimeSpan.FromMilliseconds(150);
        rig.Runner.Script = _ =>
        {
            existedWhileRunning = File.Exists(target);
            return [new AiFinal("ok", null, null)];
        };

        var ingest = rig.Service.IngestAsync(rig.Area, ["queries/m26/a.md"], null, default);
        while (rig.Runner.Requests.Count == 0) await Task.Delay(5);
        var save = rig.Service.SaveAsync(rig.Area, Doc(), default);
        await Task.WhenAll(ingest, save);
        var ingested = await ingest;

        Assert.False(existedWhileRunning);
        Assert.Equal(WikiIngestState.Done, ingested.State);
        Assert.True(File.Exists(target));
    }

    // ---- git 이 없는 폴더(C1) ----

    [Fact]
    public async Task Save_without_git_writes_the_file_but_never_commits()
    {
        var rig = Make();
        rig.Git.IsRepo = false;

        var saved = await rig.Service.SaveAsync(rig.Area, Doc(), default);

        Assert.True(File.Exists(Path.Combine(rig.Area.SqlFolder, "queries", "m26", "지난달-공장별-반품-건수.md")));
        Assert.Empty(rig.Git.Calls);
        Assert.False(saved.Commit.Ok);
    }

    [Fact]
    public async Task Ingest_without_git_is_skipped_with_a_notice_and_touches_nothing()
    {
        var rig = Make();
        rig.Git.IsRepo = false;

        var outcome = await rig.Service.IngestAsync(rig.Area, ["queries/m26/a.md"], null, default);

        Assert.Equal(WikiIngestState.Skipped, outcome.State);
        Assert.Equal(WikiText.L(RegisterText.NoRepository), outcome.Message);
        Assert.Equal("이 SQL 위키 폴더에 git 이 없어 AI 정리를 건너뜁니다", RegisterText.NoRepository);
        Assert.Empty(rig.Runner.Requests);
        Assert.Empty(rig.Git.Calls); // add·commit·reset·restore 어느 것도 없다
    }

    // ---- 넣기가 쿼리 파일을 고쳐도 되돌린다(I3) ----

    [Fact]
    public async Task Ingest_that_edits_a_query_file_gets_it_restored_before_the_commit()
    {
        var rig = Make();
        var saved = await rig.Service.SaveAsync(rig.Area, Doc(), default);
        var query = Path.Combine(rig.Area.SqlFolder, saved.RelativePath);
        var original = File.ReadAllText(query);
        var extra = Path.Combine(rig.Area.SqlFolder, "queries", "m26", "ai-made.md");
        rig.Runner.Script = _ =>
        {
            File.WriteAllText(query, "AI 가 고친 쿼리");
            File.WriteAllText(extra, "AI 가 만든 쿼리");
            return [new AiFinal("ok", null, null)];
        };
        rig.Git.OnRestore = () =>
        {
            File.WriteAllText(query, original); // 가짜 git: checkout HEAD -- queries · clean -fd -- queries
            File.Delete(extra);
        };

        var outcome = await rig.Service.IngestAsync(rig.Area, [saved.RelativePath], null, default);

        Assert.Equal(WikiIngestState.Done, outcome.State);
        Assert.Equal(original, File.ReadAllText(query));
        Assert.False(File.Exists(extra));
        Assert.Equal(["commit:register: 지난달 공장별 반품 건수", "commit:wiki: before ingest", "restore:queries", "commit:ingest: 1 queries"], rig.Git.Calls);
    }

    [Fact]
    public async Task Ingest_whose_query_restore_fails_is_reset_and_not_committed()
    {
        var rig = Make();
        rig.Git.RestoreOk = false;

        var outcome = await rig.Service.IngestAsync(rig.Area, ["queries/m26/a.md"], null, default);

        Assert.Equal(WikiIngestState.Failed, outcome.State);
        Assert.Contains("restore 실패", outcome.Message, StringComparison.Ordinal);
        Assert.Equal(["commit:wiki: before ingest", "restore:queries", "reset"], rig.Git.Calls);
    }

    // ---- 앞선 정리를 기다릴 때 알린다(I4) ----

    [Fact]
    public async Task Save_tells_the_caller_when_it_must_wait_for_a_running_ingest()
    {
        var rig = Make();
        rig.Runner.Delay = TimeSpan.FromMilliseconds(150);
        var waits = new List<string>();

        var ingest = rig.Service.IngestAsync(rig.Area, ["queries/m26/a.md"], null, default);
        while (rig.Runner.Requests.Count == 0) await Task.Delay(5);
        var save = rig.Service.SaveAsync(rig.Area, Doc(), waits.Add, default);
        Assert.Equal([WikiText.L(RegisterText.WaitingForIngest)], waits); // 기다리기 전에 바로 알린다
        await Task.WhenAll(ingest, save);

        Assert.Equal("앞선 위키 정리가 끝나면 저장합니다", RegisterText.WaitingForIngest);
        Assert.True(File.Exists(Path.Combine(rig.Area.SqlFolder, (await save).RelativePath)));
    }

    [Fact]
    public async Task Save_with_a_free_gate_says_nothing()
    {
        var rig = Make();
        var waits = new List<string>();

        await rig.Service.SaveAsync(rig.Area, Doc(), waits.Add, default);

        Assert.Empty(waits);
    }

    // ---- 모듈 이름(I5) ----

    [Theory]
    [InlineData("../x")]
    [InlineData("a b")]
    [InlineData("")]
    public async Task Save_falls_back_to_common_for_a_module_that_is_not_a_plain_name(string module)
    {
        var rig = Make();

        var saved = await rig.Service.SaveAsync(rig.Area, Doc() with { Module = module }, default);

        Assert.Equal("queries/common/지난달-공장별-반품-건수.md", saved.RelativePath);
        var doc = QueryDocumentFormat.Read(File.ReadAllText(Path.Combine(rig.Area.SqlFolder, saved.RelativePath)))!;
        Assert.Equal(SqlWikiLayout.DefaultModule, doc.Module);
        Assert.False(Directory.Exists(Path.Combine(rig.Area.SqlFolder, "x")));
    }

    // ---- git 글 번역(M1) ----

    [Fact]
    public void Local_git_messages_have_english_entries()
    {
        string[] korean = [Oranda.Platform.Git.LocalGit.MissingGit, Oranda.Platform.Git.LocalGit.TimedOut, Oranda.Platform.Git.LocalGit.Failed, Oranda.Platform.Git.LocalGit.NotRepository];
        Assert.Empty(korean.Where(s => !LiteralTranslator.Table.ContainsKey(s)));
    }

    private sealed class SyncProgress(Action<WikiIngestOutcome> on) : IProgress<WikiIngestOutcome>
    {
        public void Report(WikiIngestOutcome value) => on(value);
    }
}
