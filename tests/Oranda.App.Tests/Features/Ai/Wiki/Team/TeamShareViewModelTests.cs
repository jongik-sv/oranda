using Avalonia.Controls;
using Avalonia.VisualTree;
using Oranda.App.Features.Ai.Wiki;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Features.Ai.Wiki.Team;
using Oranda.App.Features.Localization;
using Oranda.App.Shell;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Tests.Features.Ai.Wiki.Team;

/// <summary>「팀에 올리기」 창: 팀 위키 고르기·방법·브랜치·미리 보기·push·닫기 정리. 서비스는 가짜(<see cref="ITeamShareActions"/>)다.</summary>
[Collection("UiLanguage")]
[ResetUiLanguage]
public sealed class TeamShareViewModelTests
{
    private const string Origin = "https://kim:s3cret@gitlab.example.com/team/sql-wiki.git";
    private const string MrUrl = "https://gitlab.example.com/team/sql-wiki/-/merge_requests/new?x=1";
    private static readonly Guid Conn = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly DateOnly Today = new(2026, 12, 15);
    private static readonly string TeamFolder = Path.Combine(Path.GetTempPath(), "oranda-team-vm", "team");
    private static readonly string OtherFolder = Path.Combine(Path.GetTempPath(), "oranda-team-vm", "other");

    private static readonly string[] ControlNames =
    [
        "WikiPicker", "NoWikiText", "TargetErrorText", "RemoteText", "KindText", "MethodPicker", "MethodNoteText", "AiNoteText", "BranchBox", "BranchErrorText",
        "QueriesHeader", "QueryList", "ChecksEmptyText", "CheckList", "ChangesHeaderText", "ChangesText", "DiffBox", "StepFetchText", "StepCommitText", "StepMergeText",
        "NoticeText", "StatusText", "PreviewButton", "CancelButton", "PushButton",
    ];

    // ---------- 가짜 ----------

    private sealed class FakeActions : ITeamShareActions
    {
        public Dictionary<string, TeamShareTarget?> Targets { get; } = new(StringComparer.Ordinal);

        public string? AiBlocked { get; set; }

        public List<string> Inspected { get; } = [];

        public List<(TeamShareTarget Target, string Branch, int Items)> Prepared { get; } = [];

        /// <summary>준비 결과. null 이면 <see cref="Ok"/> 로 만든다.</summary>
        public Func<TeamShareTarget, string, TeamSharePlan>? Plan { get; set; }

        /// <summary>준비를 붙잡는다(진행 중 상태를 보려고).</summary>
        public TaskCompletionSource? Hold { get; set; }

        /// <summary>단계를 알리기 전에 붙잡는다(사용 확인을 기다리는 동안).</summary>
        public TaskCompletionSource? HoldBeforeFetch { get; set; }

        /// <summary>던질 예외(살피기·준비·push).</summary>
        public Exception? InspectThrows { get; set; }

        public Exception? PrepareThrows { get; set; }

        public Exception? PushThrows { get; set; }

        public Queue<TeamShareResult> Pushes { get; } = new();

        /// <summary>push 를 붙잡는다(올리는 중에 창을 닫아 보려고).</summary>
        public TaskCompletionSource? PushHold { get; set; }

        public List<TeamSharePlan> Pushed { get; } = [];

        public List<TeamSharePlan> Cancelled { get; } = [];

        public Task<TeamShareTarget?> InspectAsync(string teamFolder, CancellationToken ct)
        {
            Inspected.Add(teamFolder);
            if (InspectThrows is { } ex)
            {
                return Task.FromException<TeamShareTarget?>(ex);
            }

            return Task.FromResult(Targets.TryGetValue(teamFolder, out var t) ? t : null);
        }

        public string? AiBlockedReason(TeamShareTarget target) => AiBlocked;

        public async Task<TeamSharePlan> PrepareAsync(TeamShareTarget target, SqlWikiArea area, IReadOnlyList<WikiQueryItem> items, string author, string branch, IProgress<TeamShareStage>? progress, CancellationToken ct)
        {
            Prepared.Add((target, branch, items.Count));
            if (HoldBeforeFetch is { } before)
            {
                await before.Task.WaitAsync(ct).ConfigureAwait(true);
            }

            if (PrepareThrows is { } ex)
            {
                throw ex;
            }

            progress?.Report(TeamShareStage.Fetching);
            progress?.Report(TeamShareStage.Converting);
            if (Hold is { } hold)
            {
                await hold.Task.WaitAsync(ct).ConfigureAwait(true);
            }

            return Plan?.Invoke(target, branch) ?? Ok(target, branch);
        }

        public async Task<TeamShareResult> PushAsync(TeamSharePlan plan, SqlWikiArea area, string author, CancellationToken ct)
        {
            Pushed.Add(plan);
            if (PushHold is { } hold)
            {
                await hold.Task.ConfigureAwait(true);
            }

            if (PushThrows is { } ex)
            {
                PushThrows = null; // 한 번만: 다시 올리기는 된다
                throw ex;
            }

            return Pushes.Count > 0 ? Pushes.Dequeue() : new TeamShareResult(true, "브랜치를 올렸습니다: " + plan.Branch, MrUrl);
        }

        public Task CancelAsync(TeamSharePlan plan, CancellationToken ct)
        {
            Cancelled.Add(plan);
            return Task.CompletedTask;
        }
    }

    private static TeamShareTarget Target(string folder, TeamShareMethod method = TeamShareMethod.PlainCopy, IReadOnlyList<string>? command = null, string kind = "graphify") =>
        new(folder, new TeamRepoInfo(folder, Origin, "main"), new TeamWikiConfig(kind, "queries/docs/contrib/{author}", command, null, true), method, null);

    private static TeamSharePlan Ok(TeamShareTarget target, string branch) => new(
        target,
        branch,
        "/tmp/oranda-team-vm/worktree",
        [new TeamChange("A", "queries/docs/contrib/tester/a.md")],
        "diff --git a/x b/x\n+question: 거래처별 미출하",
        [new TeamCheck("ok", "문법 검사 1/1 통과", null), new TeamCheck("warn", "사전에 없는 컬럼 RTN_RSN_CD", "queries/m26/a.md")],
        [("queries/m26/a.md", "queries/docs/contrib/tester/a.md")],
        true,
        null);

    private static TeamSharePlan Refused(TeamShareTarget target, string branch) => new(
        target,
        branch,
        "",
        [new TeamChange("A", "queries/docs/contrib/tester/a.md")],
        "diff",
        [new TeamCheck("error", "같은 SQL 이 이미 있습니다", "queries/m26/a.md")],
        [],
        false,
        "팀 위키 검사에 오류가 있어 올릴 수 없습니다");

    private static WikiQueryItem Item(string file, string question) =>
        new("queries/m26/" + file, "m26",
            new QueryDocument(question, null, "m26", ["EMP"], [], [], "tester", Today, "editor", "oracle", QueryStatus.Personal, "SELECT * FROM EMP"),
            DateTime.Now);

    private static readonly SqlWikiArea Area = new(Guid.NewGuid(), "원자재", Path.Combine(Path.GetTempPath(), "oranda-team-vm", "home"));

    private sealed record Rig(TeamShareViewModel Vm, FakeActions Actions, List<string> Opened, List<(string Text, bool Failure)> Notes, Func<int> Closes, Func<int> Refreshes);

    private static async Task<Rig> MakeAsync(
        FakeActions? actions = null,
        IReadOnlyList<TeamWikiChoice>? wikis = null,
        Func<string, bool>? open = null,
        bool load = true)
    {
        actions ??= new FakeActions();
        if (!actions.Targets.ContainsKey(TeamFolder))
        {
            actions.Targets[TeamFolder] = Target(TeamFolder);
        }

        wikis ??= [new TeamWikiChoice("팀 위키 · team", TeamFolder), new TeamWikiChoice("다른 위키 · other", OtherFolder)];
        var vm = new TeamShareViewModel(actions, Area, [Item("a.md", "거래처별 이번 달 미출하 주문 금액"), Item("b.md", "품목별 최근 3개월 반품률")], wikis, wikis.Count > 0 ? wikis[0] : null, "tester", Today);
        var opened = new List<string>();
        var notes = new List<(string, bool)>();
        var closes = 0;
        vm.OpenUrl = url =>
        {
            opened.Add(url);
            return open?.Invoke(url) ?? true;
        };
        vm.Notify = (text, failure) => notes.Add((text, failure));
        vm.Close = () => closes++;
        var refreshes = 0;
        vm.AfterPush = () =>
        {
            refreshes++;
            return Task.CompletedTask;
        };
        if (load)
        {
            await vm.LoadAsync();
        }

        return new Rig(vm, actions, opened, notes, () => closes, () => refreshes);
    }

    // ---------- 팀 위키 고르기 ----------

    [Fact]
    public void Wiki_choices_start_at_the_area_main_wiki_and_skip_area_wikis_and_duplicates()
    {
        var area = new SqlWikiArea(Guid.NewGuid(), "원자재", Path.Combine(Path.GetTempPath(), "oranda-team-vm", "home"));
        var wiki = new AiWikiSettings
        {
            Areas = [area],
            Entries =
            [
                new AiWikiEntry(Guid.NewGuid(), "원자재 · SQL", area.SqlFolder, WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, "h"),
                new AiWikiEntry(Guid.NewGuid(), "다른 위키", OtherFolder, WikiMode.Index, null, WikiAgentKind.ClaudeCode, "h"),
                new AiWikiEntry(Guid.NewGuid(), "영업팀 위키", TeamFolder, WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, "h"),
            ],
        };

        var (choices, initial) = TeamShareViewModel.WikiChoices(wiki, TeamFolder + Path.DirectorySeparatorChar, Conn);

        Assert.Equal(2, choices.Count); // 업무 SQL 위키 빠짐, 같은 폴더는 한 번
        Assert.Same(choices[0], initial);
        Assert.Contains("영업팀 위키", initial!.Label, StringComparison.Ordinal); // 붙인 위키 이름을 쓴다
        Assert.Contains("업무 설정", initial.Label, StringComparison.Ordinal);
        Assert.Equal(OtherFolder, choices[1].Folder);
    }

    [Fact]
    public void Wiki_choices_fall_back_to_the_connection_main_wiki_then_the_first()
    {
        var first = new AiWikiEntry(Guid.NewGuid(), "첫 위키", OtherFolder, WikiMode.Index, null, WikiAgentKind.ClaudeCode, "h");
        var active = new AiWikiEntry(Guid.NewGuid(), "영업팀 위키", TeamFolder, WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, "h");
        var wiki = new AiWikiSettings { Entries = [first, active], ByConnection = new Dictionary<Guid, Guid> { [Conn] = active.Id } };

        var (choices, initial) = TeamShareViewModel.WikiChoices(wiki, null, Conn);
        Assert.Equal(TeamFolder, initial!.Folder);
        Assert.Contains("지금 접속의 주 위키", initial.Label, StringComparison.Ordinal);

        var (_, noConnection) = TeamShareViewModel.WikiChoices(wiki, "  ", Guid.NewGuid());
        Assert.Equal(OtherFolder, noConnection!.Folder);
        Assert.Equal(2, choices.Count);
    }

    [Fact]
    public async Task No_team_wiki_shows_how_to_attach_one_and_preview_is_off()
    {
        var (choices, initial) = TeamShareViewModel.WikiChoices(new AiWikiSettings(), null, null);
        Assert.Empty(choices);
        Assert.Null(initial);

        var rig = await MakeAsync(wikis: choices);

        Assert.False(rig.Vm.HasWikis);
        Assert.Equal("팀 위키가 없습니다. 위키 칩의 「위키 붙이기…」로 팀 위키를 붙이세요", rig.Vm.NoWikiText);
        Assert.False(rig.Vm.PreviewCommand.CanExecute(null));
        Assert.Empty(rig.Actions.Inspected);
    }

    [Fact]
    public async Task Folder_without_repository_or_origin_shows_why_and_preview_is_off()
    {
        var actions = new FakeActions();
        actions.Targets[TeamFolder] = null;

        var rig = await MakeAsync(actions);

        Assert.True(rig.Vm.HasTargetError);
        Assert.Contains(TeamFolder, rig.Vm.TargetError, StringComparison.Ordinal);
        Assert.False(rig.Vm.HasTarget);
        Assert.False(rig.Vm.PreviewCommand.CanExecute(null));
    }

    [Fact]
    public async Task Remote_line_hides_credentials_and_shows_the_default_branch()
    {
        var rig = await MakeAsync();

        Assert.Equal("https://gitlab.example.com/team/sql-wiki.git · 기본 브랜치 main", rig.Vm.RemoteText);
        Assert.DoesNotContain("s3cret", rig.Vm.RemoteText, StringComparison.Ordinal);
        Assert.Equal("graphify 위키", rig.Vm.KindText);
        Assert.Contains("graphify 재빌드", rig.Vm.StepMerge, StringComparison.Ordinal);
        Assert.Equal("쿼리 2개 넣고 커밋 → 브랜치 푸시 (강제 푸시 안 함)", rig.Vm.StepCommit);
        Assert.Equal("올릴 쿼리 2개", rig.Vm.QueriesHeader);
        Assert.All(rig.Vm.Rows, r => Assert.Equal("→ queries/docs/contrib/tester/", r.Target)); // 준비 전에는 기여 폴더
    }

    [Fact]
    public async Task Karpathy_wiki_says_ingest_after_merge()
    {
        var actions = new FakeActions();
        actions.Targets[TeamFolder] = Target(TeamFolder, kind: "karpathy");

        var rig = await MakeAsync(actions);

        Assert.Contains("위키 넣기(ingest)", rig.Vm.StepMerge, StringComparison.Ordinal);
        Assert.Equal("karpathy 위키", rig.Vm.KindText);
    }

    // ---------- 방법 ----------

    [Fact]
    public async Task Methods_offer_register_ai_and_copy_and_start_at_the_inspected_one()
    {
        var actions = new FakeActions();
        actions.Targets[TeamFolder] = Target(TeamFolder, TeamShareMethod.RegisterCommand, ["nl2sql/bin/py", "queries/scripts/register.py"]);

        var rig = await MakeAsync(actions);

        Assert.Equal([TeamShareMethod.RegisterCommand, TeamShareMethod.AiAdapt, TeamShareMethod.PlainCopy], rig.Vm.Methods.Select(m => m.Method));
        Assert.Equal(["등록 명령", "AI 로 맞추기", "그대로 복사"], rig.Vm.Methods.Select(m => m.Label));
        Assert.Equal(TeamShareMethod.RegisterCommand, rig.Vm.SelectedMethod!.Method);
        Assert.Equal("register.py으로 팀 형식에 맞춤", rig.Vm.MethodNote);
        Assert.Equal("AI 가 팀 쿼리 문서 형식에 맞춤", rig.Vm.Methods[1].Note);
        Assert.Equal("파일을 그대로 넣음", rig.Vm.Methods[2].Note);
        Assert.False(rig.Vm.HasAiNote);
    }

    [Fact]
    public async Task Blocked_ai_is_not_offered_and_the_reason_is_shown()
    {
        var actions = new FakeActions { AiBlocked = "이 팀 위키를 위키 칩에 붙이고 사용 확인을 받으면 AI 가 팀 형식에 맞춥니다" };

        var rig = await MakeAsync(actions);

        Assert.Equal([TeamShareMethod.PlainCopy], rig.Vm.Methods.Select(m => m.Method));
        Assert.Equal(actions.AiBlocked, rig.Vm.AiNote);
    }

    [Fact]
    public async Task Preview_uses_the_chosen_method_and_branch()
    {
        var actions = new FakeActions();
        actions.Targets[TeamFolder] = Target(TeamFolder, TeamShareMethod.RegisterCommand, ["register"]);
        var rig = await MakeAsync(actions);

        rig.Vm.SelectedMethod = rig.Vm.Methods.Single(m => m.Method == TeamShareMethod.PlainCopy);
        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        var prepared = Assert.Single(actions.Prepared);
        Assert.Equal(TeamShareMethod.PlainCopy, prepared.Target.Method);
        Assert.Equal(TeamShareNames.Branch("tester", Today, "거래처별 이번 달 미출하 주문 금액"), prepared.Branch);
        Assert.Equal(2, prepared.Items);
    }

    [Fact]
    public async Task Changing_the_method_after_a_preview_cancels_it_and_clears_the_checks()
    {
        var actions = new FakeActions();
        actions.Targets[TeamFolder] = Target(TeamFolder, TeamShareMethod.AiAdapt);
        var rig = await MakeAsync(actions);
        await rig.Vm.PreviewCommand.ExecuteAsync(null);
        var plan = rig.Vm.Plan;
        Assert.True(rig.Vm.HasChecks);

        rig.Vm.SelectedMethod = rig.Vm.Methods.Single(m => m.Method == TeamShareMethod.PlainCopy);
        await rig.Vm.CancelTask;

        Assert.Same(plan, Assert.Single(actions.Cancelled));
        Assert.Null(rig.Vm.Plan);
        Assert.False(rig.Vm.HasChecks);
        Assert.False(rig.Vm.HasPreview);
        Assert.False(rig.Vm.PushCommand.CanExecute(null));
    }

    [Fact]
    public async Task Changing_the_team_wiki_after_a_preview_cancels_it_and_inspects_again()
    {
        var actions = new FakeActions();
        actions.Targets[OtherFolder] = Target(OtherFolder);
        var rig = await MakeAsync(actions);
        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        rig.Vm.SelectedWiki = rig.Vm.Wikis[1];
        await rig.Vm.InspectTask;
        await rig.Vm.CancelTask;

        Assert.Single(actions.Cancelled);
        Assert.Equal([TeamFolder, OtherFolder], actions.Inspected);
        Assert.Null(rig.Vm.Plan);
        Assert.True(rig.Vm.PreviewCommand.CanExecute(null));
    }

    // ---------- 브랜치 ----------

    [Fact]
    public async Task Branch_must_be_a_valid_contrib_branch_to_preview()
    {
        var rig = await MakeAsync();
        Assert.StartsWith("contrib/tester/20261215-", rig.Vm.Branch, StringComparison.Ordinal);
        Assert.False(rig.Vm.HasBranchError);
        Assert.True(rig.Vm.PreviewCommand.CanExecute(null));

        rig.Vm.Branch = "main";

        Assert.True(rig.Vm.HasBranchError);
        Assert.Contains("contrib/", rig.Vm.BranchError, StringComparison.Ordinal);
        Assert.False(rig.Vm.PreviewCommand.CanExecute(null));

        rig.Vm.Branch = "contrib/tester/fix";
        Assert.False(rig.Vm.HasBranchError);
        Assert.True(rig.Vm.PreviewCommand.CanExecute(null));
    }

    [Fact]
    public async Task Editing_the_branch_after_a_preview_cancels_it()
    {
        var rig = await MakeAsync();
        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        rig.Vm.Branch = "contrib/tester/other";
        await rig.Vm.CancelTask;

        Assert.Single(rig.Actions.Cancelled);
        Assert.False(rig.Vm.PushCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_suffixed_branch_from_the_service_is_shown_and_keeps_the_preview()
    {
        var actions = new FakeActions { Plan = (t, b) => Ok(t, b + "-2") };
        var rig = await MakeAsync(actions);
        var asked = rig.Vm.Branch;

        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        Assert.Equal(asked + "-2", rig.Vm.Branch);
        Assert.NotNull(rig.Vm.Plan);
        Assert.Empty(actions.Cancelled);
        Assert.True(rig.Vm.PushCommand.CanExecute(null));
    }

    // ---------- 미리 보기 ----------

    [Fact]
    public async Task Push_is_off_until_a_preview_that_can_push()
    {
        var rig = await MakeAsync();
        Assert.False(rig.Vm.PushCommand.CanExecute(null));

        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        Assert.True(rig.Vm.PushCommand.CanExecute(null));
        Assert.True(rig.Vm.HasPreview);
        Assert.Equal("바뀐 파일 1개", rig.Vm.ChangesHeader);
        Assert.Contains("queries/docs/contrib/tester/a.md", rig.Vm.ChangesText, StringComparison.Ordinal);
        Assert.Contains("+question", rig.Vm.Diff, StringComparison.Ordinal);
        Assert.Equal(["통과", "경고"], rig.Vm.Checks.Select(c => c.Badge));
        Assert.True(rig.Vm.Checks[0].IsOk);
        Assert.True(rig.Vm.Checks[1].IsWarn);
        Assert.Equal("거래처별 이번 달 미출하 주문 금액", rig.Vm.Checks[1].Query); // 출처 경로 → 질문
        Assert.Equal("→ queries/docs/contrib/tester/a.md", rig.Vm.Rows[0].Target); // 준비 뒤 대상 경로
        Assert.Equal("→ queries/docs/contrib/tester/", rig.Vm.Rows[1].Target); // 맞춘 파일을 모르면 기여 폴더
    }

    [Fact]
    public async Task Error_checks_keep_push_off_and_show_the_refusal()
    {
        var actions = new FakeActions { Plan = Refused };
        var rig = await MakeAsync(actions);

        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        Assert.False(rig.Vm.PushCommand.CanExecute(null));
        Assert.True(rig.Vm.NoticeIsError);
        Assert.Equal("팀 위키 검사에 오류가 있어 올릴 수 없습니다", rig.Vm.Notice);
        var check = Assert.Single(rig.Vm.Checks);
        Assert.True(check.IsError);
        Assert.Equal("오류", check.Badge);
    }

    [Fact]
    public async Task Preview_shows_progress_and_turns_buttons_off_while_running()
    {
        var actions = new FakeActions { Hold = new TaskCompletionSource() };
        var rig = await MakeAsync(actions);

        var running = rig.Vm.PreviewCommand.ExecuteAsync(null);

        Assert.True(rig.Vm.IsBusy);
        Assert.Equal("변환 중…", rig.Vm.Status);
        Assert.False(rig.Vm.PreviewCommand.CanExecute(null));
        Assert.False(rig.Vm.PushCommand.CanExecute(null));
        actions.Hold.SetResult();
        await running;
        Assert.False(rig.Vm.IsBusy);
        Assert.Equal(string.Empty, rig.Vm.Status);
    }

    // ---------- push ----------

    [Fact]
    public async Task Successful_push_opens_the_merge_request_once_and_closes()
    {
        var rig = await MakeAsync();
        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        await rig.Vm.PushCommand.ExecuteAsync(null);

        Assert.Equal([MrUrl], rig.Opened);
        Assert.Equal(1, rig.Closes());
        Assert.Equal(1, rig.Refreshes());
        Assert.True(rig.Vm.Pushed);
        Assert.Single(rig.Actions.Pushed);
        rig.Vm.OnClosed();
        await rig.Vm.CancelTask;
        Assert.Empty(rig.Actions.Cancelled); // 올린 뒤에는 지우지 않는다(서비스가 지웠다)
    }

    [Fact]
    public async Task Push_without_a_merge_request_url_tells_where_to_make_one()
    {
        var actions = new FakeActions();
        actions.Pushes.Enqueue(new TeamShareResult(true, "브랜치를 올렸습니다: x", null));
        var rig = await MakeAsync(actions);
        await rig.Vm.PreviewCommand.ExecuteAsync(null);
        var branch = rig.Vm.Branch;

        await rig.Vm.PushCommand.ExecuteAsync(null);

        Assert.Empty(rig.Opened);
        var note = Assert.Single(rig.Notes);
        Assert.Equal($"브랜치를 올렸습니다: {branch}. 팀 위키 저장소에서 머지 요청을 만드세요", note.Text);
        Assert.False(note.Failure);
        Assert.Equal(1, rig.Closes());
    }

    [Fact]
    public async Task Push_that_could_not_mark_the_queries_reports_the_extra_line()
    {
        var actions = new FakeActions();
        actions.Pushes.Enqueue(new TeamShareResult(true, "브랜치를 올렸습니다: x", MrUrl,
            Task.FromResult(new WikiFileOutcome(false, "올렸으나 개인 위키에 올림 표시를 남기지 못했습니다: busy"))));
        var rig = await MakeAsync(actions);
        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        await rig.Vm.PushCommand.ExecuteAsync(null);

        var note = Assert.Single(rig.Notes);
        Assert.True(note.Failure);
        Assert.Contains("올림 표시를 남기지 못했습니다", note.Text, StringComparison.Ordinal);
        Assert.Single(rig.Opened);
        Assert.Equal(1, rig.Refreshes());
    }

    [Fact]
    public async Task Push_with_the_mark_left_without_git_shows_the_note_as_information()
    {
        var actions = new FakeActions();
        actions.Pushes.Enqueue(new TeamShareResult(true, "브랜치를 올렸습니다: x", MrUrl,
            Task.FromResult(new WikiFileOutcome(true, "", "바꿨습니다. git 이 없어 기록은 남기지 않았습니다"))));
        var rig = await MakeAsync(actions);
        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        await rig.Vm.PushCommand.ExecuteAsync(null);

        var note = Assert.Single(rig.Notes);
        Assert.False(note.Failure);
        Assert.Contains("git 이 없어 기록은 남기지 않았습니다", note.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("남기지 못했습니다", note.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Push_while_the_mark_waits_for_an_ingest_reports_pending_then_finishes_later()
    {
        var mark = new TaskCompletionSource<WikiFileOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var actions = new FakeActions();
        actions.Pushes.Enqueue(new TeamShareResult(true, "브랜치를 올렸습니다: x", MrUrl, mark.Task));
        var rig = await MakeAsync(actions);
        rig.Vm.MarkGrace = TimeSpan.Zero;
        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        await rig.Vm.PushCommand.ExecuteAsync(null);

        var first = Assert.Single(rig.Notes);
        Assert.False(first.Failure);
        Assert.Contains(TeamText.MarkPending, first.Text, StringComparison.Ordinal);
        Assert.Equal(0, rig.Refreshes()); // 표시가 끝나기 전에는 목록을 새로 고치지 않는다
        Assert.Equal(1, rig.Closes());

        mark.SetResult(new WikiFileOutcome(true, ""));
        await rig.Vm.AfterPushTask;

        Assert.Equal(2, rig.Notes.Count);
        Assert.Equal((TeamText.MarkDone, false), rig.Notes[1]);
        Assert.Equal(1, rig.Refreshes());
    }

    [Fact]
    public async Task Failed_push_keeps_the_window_open_for_a_retry()
    {
        var actions = new FakeActions();
        actions.Pushes.Enqueue(new TeamShareResult(false, "팀 위키에 올리지 못했습니다: Authentication failed", null));
        var rig = await MakeAsync(actions);
        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        await rig.Vm.PushCommand.ExecuteAsync(null);

        Assert.Equal(0, rig.Closes());
        Assert.Equal(0, rig.Refreshes());
        Assert.True(rig.Vm.NoticeIsError);
        Assert.Contains("Authentication failed", rig.Vm.Notice, StringComparison.Ordinal);
        Assert.True(rig.Vm.PushCommand.CanExecute(null));

        await rig.Vm.PushCommand.ExecuteAsync(null);

        Assert.Equal(2, actions.Pushed.Count);
        Assert.Same(actions.Pushed[0], actions.Pushed[1]); // 같은 계획으로 다시
        Assert.Equal(1, rig.Closes());
        Assert.Equal([MrUrl], rig.Opened);
    }

    [Fact]
    public async Task Closing_during_a_push_lets_it_finish_and_still_refreshes_the_list()
    {
        var actions = new FakeActions { PushHold = new TaskCompletionSource() };
        var rig = await MakeAsync(actions);
        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        var running = rig.Vm.PushCommand.ExecuteAsync(null);
        Assert.False(rig.Vm.CancelCommand.CanExecute(null)); // 올리는 중에는 「취소」가 꺼진다
        rig.Vm.OnClosed(); // 창의 닫기 단추
        actions.PushHold.SetResult();
        await running;
        await rig.Vm.AfterPushTask;
        await rig.Vm.CancelTask;

        Assert.Equal(1, rig.Refreshes());
        Assert.Equal([MrUrl], rig.Opened);
        Assert.Empty(actions.Cancelled);
        Assert.Equal(0, rig.Closes()); // 이미 닫힌 창을 다시 닫지 않는다
    }

    [Fact]
    public async Task Closing_during_a_failed_push_cancels_the_preview_afterwards()
    {
        var actions = new FakeActions { PushHold = new TaskCompletionSource() };
        actions.Pushes.Enqueue(new TeamShareResult(false, "팀 위키에 올리지 못했습니다: rejected", null));
        var rig = await MakeAsync(actions);
        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        var running = rig.Vm.PushCommand.ExecuteAsync(null);
        rig.Vm.OnClosed();
        Assert.Empty(actions.Cancelled); // 올리는 중에는 지우지 않는다
        actions.PushHold.SetResult();
        await running;
        await rig.Vm.CancelTask;

        Assert.Single(actions.Cancelled);
        Assert.Equal(0, rig.Refreshes());
        Assert.True(Assert.Single(rig.Notes).Failure);
    }

    // ---------- 뜻밖의 실패·겹친 실행 ----------

    [Fact]
    public async Task Unexpected_inspect_failure_shows_why_and_returns_to_idle()
    {
        var actions = new FakeActions { InspectThrows = new System.Text.Json.JsonException("bad https://kim:s3cret@gitlab.example.com/x") };

        var rig = await MakeAsync(actions);

        Assert.False(rig.Vm.IsBusy);
        Assert.StartsWith("팀 위키를 살피지 못했습니다: ", rig.Vm.TargetError, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", rig.Vm.TargetError, StringComparison.Ordinal);
        Assert.False(rig.Vm.PreviewCommand.CanExecute(null));
    }

    [Fact]
    public async Task Unexpected_prepare_failure_shows_why_and_preview_can_run_again()
    {
        var actions = new FakeActions { PrepareThrows = new System.Text.Json.JsonException("bad json") };
        var rig = await MakeAsync(actions);

        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        Assert.False(rig.Vm.IsBusy);
        Assert.True(rig.Vm.NoticeIsError);
        Assert.Equal("올릴 준비를 하지 못했습니다: bad json", rig.Vm.Notice);
        Assert.False(rig.Vm.PushCommand.CanExecute(null));
        Assert.True(rig.Vm.PreviewCommand.CanExecute(null));

        actions.PrepareThrows = null;
        await rig.Vm.PreviewCommand.ExecuteAsync(null);
        Assert.True(rig.Vm.PushCommand.CanExecute(null));
    }

    [Fact]
    public async Task Unexpected_push_failure_shows_why_and_push_can_be_retried()
    {
        var actions = new FakeActions { PushThrows = new System.Text.Json.JsonException("bad push") };
        var rig = await MakeAsync(actions);
        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        await rig.Vm.PushCommand.ExecuteAsync(null);

        Assert.False(rig.Vm.IsBusy);
        Assert.Equal("팀 위키에 올리지 못했습니다: bad push", rig.Vm.Notice);
        Assert.Equal(0, rig.Closes());
        Assert.True(rig.Vm.PushCommand.CanExecute(null));

        await rig.Vm.PushCommand.ExecuteAsync(null);
        Assert.Equal(1, rig.Closes());
        Assert.Equal([MrUrl], rig.Opened);
    }

    [Fact]
    public async Task Preview_says_preparing_until_the_fetch_starts()
    {
        var actions = new FakeActions { HoldBeforeFetch = new TaskCompletionSource(), Hold = new TaskCompletionSource() };
        var rig = await MakeAsync(actions);

        var running = rig.Vm.PreviewCommand.ExecuteAsync(null);
        Assert.Equal("올릴 준비 중…", rig.Vm.Status); // 사용 확인을 기다리는 동안은 받는 중이 아니다

        actions.HoldBeforeFetch.SetResult();
        await Task.Yield();
        Assert.Equal("변환 중…", rig.Vm.Status);
        actions.Hold.SetResult();
        await running;
    }

    [Fact]
    public async Task Overlapping_previews_prepare_once()
    {
        var actions = new FakeActions { Hold = new TaskCompletionSource() };
        var rig = await MakeAsync(actions);

        var first = rig.Vm.PreviewCommand.ExecuteAsync(null);
        var second = rig.Vm.PreviewCommand.ExecuteAsync(null);
        actions.Hold.SetResult();
        await Task.WhenAll(first, second);

        Assert.Single(actions.Prepared);
        Assert.NotNull(rig.Vm.Plan);
    }

    [Fact]
    public async Task Overlapping_pushes_push_once()
    {
        var actions = new FakeActions { PushHold = new TaskCompletionSource() };
        var rig = await MakeAsync(actions);
        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        var first = rig.Vm.PushCommand.ExecuteAsync(null);
        var second = rig.Vm.PushCommand.ExecuteAsync(null);
        actions.PushHold.SetResult();
        await Task.WhenAll(first, second);

        Assert.Single(actions.Pushed);
        Assert.Equal([MrUrl], rig.Opened);
        Assert.Equal(1, rig.Closes());
    }

    [Fact]
    public async Task Url_that_could_not_be_opened_stays_in_the_window_to_copy()
    {
        var rig = await MakeAsync(open: _ => false);
        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        await rig.Vm.PushCommand.ExecuteAsync(null);

        Assert.Equal([MrUrl], rig.Opened);
        Assert.Contains(MrUrl, rig.Vm.Notice, StringComparison.Ordinal);
        Assert.Contains(MrUrl, Assert.Single(rig.Notes).Text, StringComparison.Ordinal);
        Assert.Equal(0, rig.Closes()); // 주소를 복사할 수 있게 창을 남긴다
        Assert.Equal(1, rig.Refreshes());
        Assert.False(rig.Vm.PushCommand.CanExecute(null));
        Assert.False(rig.Vm.PreviewCommand.CanExecute(null));
        rig.Vm.OnClosed();
        await rig.Vm.CancelTask;
        Assert.Empty(rig.Actions.Cancelled);
    }

    // ---------- 이미 열린 창 ----------

    [Fact]
    public async Task Reopening_with_other_queries_replaces_an_idle_window_and_keeps_a_working_one()
    {
        var rig = await MakeAsync();
        var same = rig.Vm.Items.ToList();
        IReadOnlyList<WikiQueryItem> other = [Item("c.md", "다른 질문")];

        Assert.Equal(TeamShareReuse.Activate, TeamShareCommands.Reuse(rig.Vm, rig.Vm.Area, same));
        Assert.Equal(TeamShareReuse.Replace, TeamShareCommands.Reuse(rig.Vm, rig.Vm.Area, other));

        await rig.Vm.PreviewCommand.ExecuteAsync(null);
        Assert.Equal(TeamShareReuse.Busy, TeamShareCommands.Reuse(rig.Vm, rig.Vm.Area, other));
        Assert.Equal(TeamShareReuse.Activate, TeamShareCommands.Reuse(rig.Vm, rig.Vm.Area, same));

        rig.Vm.ShowAlreadyOpen();
        Assert.Equal("팀에 올리기 창이 이미 열려 있습니다. 끝내거나 닫은 뒤 다시 고르세요", rig.Vm.Notice);
        Assert.False(rig.Vm.NoticeIsError);
    }

    [Fact]
    public async Task Reopening_for_another_area_with_the_same_paths_is_not_the_same_window()
    {
        var rig = await MakeAsync();
        var same = rig.Vm.Items.ToList();
        var otherArea = new SqlWikiArea(Guid.NewGuid(), "물류", Path.Combine(Path.GetTempPath(), "oranda-team-vm", "other-home"));

        Assert.Equal(TeamShareReuse.Activate, TeamShareCommands.Reuse(rig.Vm, rig.Vm.Area, same));
        Assert.Equal(TeamShareReuse.Replace, TeamShareCommands.Reuse(rig.Vm, otherArea, same));

        await rig.Vm.PreviewCommand.ExecuteAsync(null);
        Assert.Equal(TeamShareReuse.Busy, TeamShareCommands.Reuse(rig.Vm, otherArea, same));
    }

    [Fact]
    public async Task Already_open_notice_after_a_push_keeps_the_unopened_merge_request_url()
    {
        var rig = await MakeAsync(open: _ => false);
        await rig.Vm.PreviewCommand.ExecuteAsync(null);
        await rig.Vm.PushCommand.ExecuteAsync(null);
        Assert.Contains(MrUrl, rig.Vm.Notice, StringComparison.Ordinal);

        rig.Vm.ShowAlreadyOpen();
        rig.Vm.ShowAlreadyOpen();

        Assert.Contains(MrUrl, rig.Vm.Notice, StringComparison.Ordinal);
        Assert.EndsWith("\n팀에 올리기 창이 이미 열려 있습니다. 끝내거나 닫은 뒤 다시 고르세요", rig.Vm.Notice, StringComparison.Ordinal);
        Assert.Single(rig.Vm.Notice.Split('\n'), l => l.StartsWith("팀에 올리기 창이 이미", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Missing_git_is_told_apart_from_a_folder_that_is_not_a_repository()
    {
        var actions = new FakeActions { InspectThrows = new TeamGitMissingException() };
        var rig = await MakeAsync(actions);

        Assert.Equal("git 을 찾지 못했습니다. git 을 설치한 뒤 다시 여세요", rig.Vm.TargetError);
        Assert.False(rig.Vm.HasTarget);

        actions.InspectThrows = null;
        rig.Vm.SelectedWiki = rig.Vm.Wikis[1]; // origin 없는 폴더
        await rig.Vm.InspectTask;
        Assert.StartsWith("팀 위키 폴더가 git 저장소가 아니거나", rig.Vm.TargetError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reopening_while_previewing_keeps_the_window()
    {
        var actions = new FakeActions { Hold = new TaskCompletionSource() };
        var rig = await MakeAsync(actions);
        var running = rig.Vm.PreviewCommand.ExecuteAsync(null);

        Assert.Equal(TeamShareReuse.Busy, TeamShareCommands.Reuse(rig.Vm, rig.Vm.Area, [Item("c.md", "다른 질문")]));
        actions.Hold.SetResult();
        await running;
    }

    // ---------- 닫기 ----------

    [Fact]
    public async Task Closing_after_a_preview_without_pushing_cancels_it()
    {
        var rig = await MakeAsync();
        await rig.Vm.PreviewCommand.ExecuteAsync(null);
        var plan = rig.Vm.Plan;

        rig.Vm.CancelCommand.Execute(null);
        Assert.Equal(1, rig.Closes());
        rig.Vm.OnClosed(); // 창의 Closed
        await rig.Vm.CancelTask;

        Assert.Same(plan, Assert.Single(rig.Actions.Cancelled));
        rig.Vm.OnClosed();
        Assert.Single(rig.Actions.Cancelled); // 두 번 지우지 않는다
    }

    [Fact]
    public async Task Closing_without_a_preview_cancels_nothing()
    {
        var rig = await MakeAsync();

        rig.Vm.OnClosed();
        await rig.Vm.CancelTask;

        Assert.Empty(rig.Actions.Cancelled);
    }

    [Fact]
    public async Task Closing_a_refused_preview_cancels_nothing()
    {
        var rig = await MakeAsync(new FakeActions { Plan = Refused });
        await rig.Vm.PreviewCommand.ExecuteAsync(null);

        rig.Vm.OnClosed();
        await rig.Vm.CancelTask;

        Assert.Empty(rig.Actions.Cancelled); // 서비스가 이미 지웠다
    }

    [Fact]
    public async Task Closing_while_preparing_stops_it_quietly()
    {
        var actions = new FakeActions { Hold = new TaskCompletionSource() };
        var rig = await MakeAsync(actions);
        var running = rig.Vm.PreviewCommand.ExecuteAsync(null);

        rig.Vm.OnClosed();
        await running; // 취소는 조용히 끝난다

        Assert.Null(rig.Vm.Plan);
        Assert.Empty(actions.Cancelled);
        Assert.False(rig.Vm.PreviewCommand.CanExecute(null));
    }

    // ---------- 글·창 ----------

    [Fact]
    public void Every_window_text_has_an_english_entry()
    {
        var korean = typeof(TeamShareWindowText).GetFields()
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Where(s => s.Any(c => c is >= '가' and <= '힣'))
            .ToList();

        Assert.True(korean.Count > 20);
        Assert.Empty(korean.Where(s => !LiteralTranslator.Table.ContainsKey(s)));
        Assert.Empty(TeamShareLabels.Keys.Where(s => !LiteralTranslator.Table.ContainsKey(s)));
    }

    [Fact]
    public void Short_labels_use_window_specific_keys_and_leave_shared_ones_alone()
    {
        Assert.Equal("원격", TeamShareLabels.Remote);
        Assert.Equal("경고", TeamShareLabels.BadgeWarn);
        foreach (var generic in new[] { "원격", "팀 위키", "새 브랜치", "하는 일", "업무 설정", "경고", "등록 명령", "그대로 복사", "변환 중…", "올리는 중…" })
        {
            Assert.False(LiteralTranslator.Table.ContainsKey(generic), generic); // 다른 화면의 같은 글을 바꾸지 않는다
        }

        LiteralTranslator.Install(new ShellText(language: "en"));
        Assert.Equal("Remote", TeamShareLabels.Remote);
        Assert.Equal("Warning", TeamShareLabels.BadgeWarn);
        Assert.Equal("Error", TeamShareLabels.BadgeError);
        Assert.Equal("Pass", TeamShareLabels.BadgeOk);
    }

    [Fact]
    public Task Window_renders_headless_with_a_preview() => HeadlessHost.Run(async () =>
    {
        var rig = await MakeAsync();
        await rig.Vm.PreviewCommand.ExecuteAsync(null);
        var window = new TeamShareWindow { DataContext = rig.Vm };
        window.Show();
        await Task.Yield();
        HeadlessHost.Settle(window);

        foreach (var name in ControlNames)
        {
            Assert.NotNull(window.FindControl<Control>(name));
        }

        Assert.Equal(2, window.FindControl<ItemsControl>("QueryList")!.ItemCount);
        Assert.Equal(2, window.FindControl<ItemsControl>("CheckList")!.ItemCount);
        Assert.True(window.FindControl<TextBox>("DiffBox")!.IsReadOnly);
        Assert.True(window.FindControl<Button>("PushButton")!.IsEffectivelyEnabled);
        Assert.True(window.FindControl<Button>("PreviewButton")!.IsEffectivelyEnabled);
        window.Close();
        await rig.Vm.CancelTask;
        Assert.Single(rig.Actions.Cancelled); // 창을 닫으면 준비를 지운다
    });

    [Fact]
    public Task Window_renders_headless_in_english() => HeadlessHost.Run(async () =>
    {
        LiteralTranslator.Install(new ShellText(language: "en"));
        var rig = await MakeAsync();
        var window = new TeamShareWindow { DataContext = rig.Vm };
        window.Show();
        await Task.Yield();
        HeadlessHost.Settle(window);

        Assert.Equal("Share to Team", window.Title);
        Assert.Equal("Preview Changed Files", window.FindControl<Button>("PreviewButton")!.Content);
        Assert.Equal("Push and Open Merge Request", window.FindControl<Button>("PushButton")!.Content);
        Assert.Equal("Cancel", window.FindControl<Button>("CancelButton")!.Content);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Remote");
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "New branch");
        Assert.False(window.FindControl<Button>("PushButton")!.IsEffectivelyEnabled);
        Assert.Equal("Copy as is", rig.Vm.SelectedMethod!.Label);
        Assert.Equal("2 queries to share", rig.Vm.QueriesHeader);
        Assert.StartsWith("https://gitlab.example.com/team/sql-wiki.git · default branch main", rig.Vm.RemoteText, StringComparison.Ordinal);
        window.Close();
    });
}
