using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.ExecutionPlan;
using Oranda.App.Features.Localization;
using Oranda.App.Features.Navigation;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Features.Rollback;

namespace Oranda.App.Features.Ai.Assistant.Commands;

/// <summary>
/// AI 가 부탁한 확인 등급 명령의 카드(설계 2026-12-16 ai-menu-help §3.3): 명령 이름 · 메뉴 경로 · 대상 · 「그만두기」·「실행」. 사람이 「실행」 을 눌러야 실행한다.
/// 누를 때 등급·대상·쓸 수 있는지를 다시 보고, 대상이 바뀌었거나 쓸 수 없으면 까닭만 보이고 단추를 남긴다. 한 번 실행했거나 그만두면 단추가 꺼진다.
/// 오래 걸리는 명령은 시작했다고만 하고, 나중에 실패하면 글을 실패로, 앱이 하지 않았으면 그 까닭으로 바꾼다(이때는 단추가 다시 켜진다).
/// 대화가 답하는 중에도 누를 수 있다. 모양은 <c>AiChatView.axaml</c> 의 DataTemplate.
/// </summary>
public sealed partial class AssistantCommandCard : ObservableObject, IAssistantRequestCard
{
    private readonly Func<CancellationToken, Task<AssistantRunResult>> _run;

    /// <summary>지금 알림이 실행하지 않은 까닭이다. 까닭에는 탭 이름이 들 수 있다.</summary>
    private bool _showsReason;

    /// <param name="title">명령 이름(지금 화면 언어).</param>
    /// <param name="menuPath">메뉴 막대의 자리. 메뉴에 없으면 null.</param>
    /// <param name="run">다시 검사하고 실행한다(<see cref="AssistantMenuCommands.RunConfirmedAsync"/>).</param>
    /// <param name="note">누르기 전에 알아야 할 것 한 문장(화면 언어). 없으면 null.</param>
    /// <param name="target">명령이 적용될 탭·결과 탭·접속의 이름. 대상이 하나뿐인 명령이면 null.</param>
    internal AssistantCommandCard(string title, string? menuPath, Func<CancellationToken, Task<AssistantRunResult>> run, string? note = null, string? target = null)
    {
        Title = title ?? throw new ArgumentNullException(nameof(title));
        MenuPath = menuPath;
        Note = note;
        TargetText = target is null ? null : AssistantCommandText.F(AssistantCommandText.Target, target);
        _run = run ?? throw new ArgumentNullException(nameof(run));
    }

    /// <summary>무엇을 부탁받은 카드인지(명령·원하는 상태·대상). 같은 부탁이 되풀이되면 카드를 또 남기지 않는다.</summary>
    public object? Request { get; init; }

    public bool IsWaiting => !IsFinished;

    public string Title { get; }

    public string? MenuPath { get; }

    public bool HasMenuPath => !string.IsNullOrEmpty(MenuPath);

    /// <summary>「대상: 기본 / 쿼리 1 / 결과 1」. 대상이 하나뿐인 명령이면 null.</summary>
    public string? TargetText { get; }

    public bool HasTarget => !string.IsNullOrEmpty(TargetText);

    /// <summary>누르기 전에 알아야 할 것(예: 지금 상태를 몰라 뒤집힌다).</summary>
    public string? Note { get; }

    public bool HasNote => !string.IsNullOrEmpty(Note);

    /// <summary>단추를 누른 뒤의 알림. 없으면 빈 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _status = string.Empty;

    public bool HasStatus => Status.Length > 0;

    /// <summary>실행했거나 그만두었다. 단추가 꺼진다.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(DismissCommand))]
    private bool _isFinished;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(DismissCommand))]
    private bool _isRunning;

    /// <summary>문제 보고서의 한 줄: 메뉴 자리(없으면 이름)와 마지막 알림. 대상(접속·객체 이름)과 실행하지 않은 까닭(탭 이름이 들 수 있다)은 넣지 않는다.</summary>
    internal string ReportLine => (HasMenuPath ? MenuPath : Title)
        + (HasStatus ? " · " + (_showsReason ? AssistantCommandText.F(AssistantCommandText.NotRun, string.Empty).TrimEnd() : Status) : string.Empty);

    private bool CanAct() => !IsFinished && !IsRunning;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task RunAsync(CancellationToken ct)
    {
        if (!CanAct())
        {
            return;
        }

        IsRunning = true;
        try
        {
            var result = await _run(ct).ConfigureAwait(true);
            _showsReason = result.Status == AssistantRunStatus.NotUsable;
            Status = result.Status switch
            {
                AssistantRunStatus.Done => AssistantCommandText.L(result.Running ? AssistantCommandText.Started : AssistantCommandText.Ran),
                AssistantRunStatus.AlreadyThere => AssistantCommandText.L(AssistantCommandText.AlreadyThere),
                AssistantRunStatus.Unchanged => AssistantCommandText.L(AssistantCommandText.Unchanged),
                AssistantRunStatus.NotUsable => AssistantCommandText.F(AssistantCommandText.NotRun, result.Reason),
                AssistantRunStatus.AskAgain => AssistantCommandText.L(AssistantCommandText.StateUnknown),
                _ => AssistantCommandText.L(AssistantCommandText.Failed),
            };
            IsFinished = result.Status is not (AssistantRunStatus.NotUsable or AssistantRunStatus.AskAgain);
            if (result.Pending is { } pending)
            {
                _ = ShowLaterFailureAsync(pending);
            }
        }
        finally
        {
            IsRunning = false;
        }
    }

    /// <summary>「시작했습니다」 로 남긴 실행이 나중에 실패하면 글을 바꾼다. 끝나거나 취소되면 그대로 둔다(예외 글은 실행기가 기록에 남긴다).</summary>
    private async Task ShowLaterFailureAsync(Task pending)
    {
        await pending.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        if (pending.Exception?.InnerException is AssistantNotDoneException refused)
        {
            _showsReason = true;
            Status = AssistantCommandText.F(AssistantCommandText.NotRun, refused.Message);
            IsFinished = false; // 까닭을 고친 뒤 다시 누를 수 있다
        }
        else if (pending.IsFaulted)
        {
            _showsReason = false;
            Status = AssistantCommandText.L(AssistantCommandText.Failed);
        }
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Dismiss()
    {
        if (!CanAct())
        {
            return;
        }

        _showsReason = false;
        Status = AssistantCommandText.L(AssistantCommandText.Dismissed);
        IsFinished = true;
    }
}

/// <summary>
/// 명령 카드와 「지금 쓸 수 없는 까닭」 의 글. 바인딩으로 보이거나 값이 섞이므로 <see cref="LiteralTranslator"/> 가 바꾸지 않는다:
/// 영어 화면이면 만들 때 문구 표(literals-en.json)의 영어를 쓴다.
/// </summary>
public static class AssistantCommandText
{
    public const string Ran = "실행했습니다.";

    /// <summary>기다리는 시간 안에 끝나지 않았다(긴 조회, 사람이 닫을 대화상자).</summary>
    public const string Started = "실행을 시작했습니다.";
    public const string Unchanged = "실행했지만 켜짐·꺼짐이 바뀌지 않았습니다.";
    public const string AlreadyThere = "이미 그 상태라 실행하지 않았습니다.";
    public const string NotRun = "실행하지 않았습니다. {0}";
    public const string Failed = "실행하다 오류가 났습니다. 화면을 확인하세요.";
    public const string Dismissed = "그만두었습니다. 실행하지 않았습니다.";

    /// <summary>모달 창이 떠 있어 메뉴를 쓸 수 없다.</summary>
    public const string ModalOpen = "열려 있는 창이 있어 메뉴를 쓸 수 없습니다. 그 창을 먼저 닫으세요.";

    /// <summary>명령의 탭이 없는데 그 탭의 문구도 없을 때.</summary>
    public const string TabNotOpen = "이 명령이 쓰이는 탭(예: SQL 편집기)이 열려 있지 않습니다.";

    /// <summary>{0} = 「SQL 편집기 탭에서 쓸 수 있습니다」 같은 메뉴의 이유 문구.</summary>
    public const string TabNotOpenWhere = "이 명령이 쓰이는 탭이 열려 있지 않습니다. {0}";

    public const string NotUsableNow = "지금은 쓸 수 없는 명령입니다.";

    /// <summary>앞에 있는 탭에 쓸 수 없는 명령(<see cref="AssistantVisibleDocument"/>). {0} = <see cref="SqlEditor"/>·<see cref="AnyEditor"/>, {1} = 앞으로 가져올 탭 이름.</summary>
    public const string EditorBehind = "{0} 탭에서 쓰는 명령입니다. 「{1}」 탭을 앞으로 가져온 뒤 다시 하세요.";

    /// <summary>{0} = <see cref="SqlEditor"/>·<see cref="AnyEditor"/>.</summary>
    public const string EditorNotOpen = "{0} 탭에서 쓰는 명령인데, 열린 탭이 없습니다.";

    /// <summary>모니터는 열려 있는데 접속이 없다. 메뉴에서 다시 열면 접속한다. {0} = 그 화면 이름(모두 「모니터」 로 끝난다).</summary>
    public const string ScreenNotConnected = "{0} 탭에 접속이 없습니다. 메뉴에서 {0}를 다시 열면 접속합니다.";

    /// <summary>모니터를 떼어 내면 앱이 세션을 닫는다. 메뉴에서 열면 도킹된 새 모니터가 열린다. {0} = 그 화면 이름.</summary>
    public const string ScreenDetached = "떼어 낸 {0}는 접속이 끊겨 멈춰 있습니다. 메뉴에서 {0}를 다시 여세요.";

    /// <summary>결과 그리드 명령인데 앞에 있는 SQL 탭에 고른 조회 결과가 없다. {0} = 그 탭 이름.</summary>
    public const string NoVisibleResult = "「{0}」 탭에 보이는 조회 결과가 없습니다. 먼저 조회를 실행하거나 결과 탭을 고르세요.";

    /// <summary>카드의 대상 줄. {0} = 탭·결과 탭·접속의 이름.</summary>
    public const string Target = "대상: {0}";

    /// <summary>「실행」 을 눌렀는데 카드의 대상이 앞에 없다. {0} = 앞으로 가져올 탭.</summary>
    public const string TargetBehind = "이 명령의 대상이 앞에 없습니다. 「{0}」 탭을 앞으로 가져온 뒤 다시 누르세요.";
    public const string TargetGone = "이 명령의 대상이 닫혔거나 새로 바뀌었습니다. 필요하면 AI 에게 다시 부탁하세요.";
    public const string TargetConnectionChanged = "지금 접속이 카드의 접속과 다릅니다. 카드의 접속으로 바꾼 뒤 다시 누르세요.";
    public const string TargetConnected = "카드의 접속은 이미 열려 있습니다. 다시 접속하지 않아도 됩니다.";
    public const string TargetNodeChanged = "스키마 브라우저에서 고른 객체가 카드의 대상과 다릅니다. 그 객체를 다시 고른 뒤 누르세요.";

    /// <summary>카드의 대상 가운데 고른 칸. {0} = 열 이름, {1} = 화면의 행 번호.</summary>
    public const string TargetColumn = "{0} 열";
    public const string TargetCell = "{0} 열 {1}행";
    public const string TargetRow = "{0}행";
    public const string TargetCellChanged = "고른 칸이 카드의 칸과 다릅니다. 그 칸을 다시 고른 뒤 누르거나 AI 에게 다시 부탁하세요.";
    public const string TargetWaiterChanged = "고른 대기 세션이 카드의 세션과 다릅니다. 그 세션을 다시 고른 뒤 누르거나 AI 에게 다시 부탁하세요.";

    public const string DisconnectsAll = "이 접속으로 연 세션이 모두 닫힙니다({0}개).";
    public const string DisconnectsOne = "이 작업 공간이 따로 연 세션만 닫힙니다.";

    /// <summary>「기본 배치로」 카드: 누르면 무엇이 바뀌는지.</summary>
    public const string ResetsLayout = "도구 창의 위치와 크기가 기본 배치로 돌아갑니다. 나눈 문서 영역과 떼어 낸 문서는 한 영역으로 모입니다. 이 대화 창은 다시 열립니다.";

    /// <summary>실행 방식을 바꾸는 명령의 카드(<see cref="AssistantCommandGrades.ChangesHowSqlRuns"/>).</summary>
    public const string ChangesRuns = "모든 SQL 탭의 실행에 적용되고, 앱을 끝낼 때까지 남습니다.";
    public const string SplitsOnBlankLine = "켜면 빈 줄도 문장의 끝이 됩니다. UPDATE 와 WHERE 사이에 빈 줄이 있으면 조건 없는 UPDATE 가 실행될 수 있습니다. 모든 SQL 탭의 실행에 적용되고, 앱을 끝낼 때까지 남습니다.";

    /// <summary>「튜닝 도우미」 카드: 열려 있는 도우미가 다른 문장의 벤치마크를 갖고 있다.</summary>
    public const string ClearsBenchmark = "열려 있는 튜닝 도우미가 이 문장으로 바뀌면서 벤치마크 결과가 지워집니다. 벤치마크가 돌고 있으면 멈춥니다.";

    public const string SqlEditor = "SQL 편집기";
    public const string PlsqlEditor = "PL/SQL 편집기";
    public const string MyBatisEditor = "MyBatis";
    public const string AnyEditor = "SQL·PL/SQL 편집기";
    public const string SessionMonitor = "세션 모니터";
    public const string LockMonitor = "Lock 모니터";
    public const string SqlMonitor = "SQL 모니터";
    public const string TuningAssistant = "튜닝 도우미";
    public const string TableStats = "통계 보기";

    /// <summary>스키마 브라우저 명령인데 그 창을 보일 수 없다(사이드바로 접어 둔 창은 처리기가 찾지 못한다).</summary>
    public const string BrowserNotOpen = "스키마 브라우저 창을 펼치지 못했습니다. 창을 고정해 연 뒤 다시 하세요.";

    public const string CompareFromJournal = PointCompare.PointCompareCommandHandler.NeedsJournalEntry;
    public const string NoCellSelected = "결과 그리드에서 셀을 고르세요";

    /// <summary>정렬 명령이 끝났는데 차례가 그대로다(묻는 창에서 그만두었거나, 남은 행을 가져오지 못했다).</summary>
    public const string NotSorted = "정렬이 바뀌지 않았습니다. 결과의 상태 줄을 확인하세요.";

    /// <summary>실행 취소인데 앞에 있는 것이 컴파일 중인 PL/SQL 탭이다.</summary>
    public const string CompileRunning = "컴파일은 그 PL/SQL 탭의 「컴파일 취소」 단추로 멈춥니다.";

    /// <summary>원하는 상태를 말했는데 지금 상태를 읽을 수 없는 명령의 카드에 붙는다.</summary>
    public const string StateUnknown = "지금 켜져 있는지 읽을 수 없습니다. 「실행」 을 누르면 지금 상태가 반대로 바뀝니다.";

    /// <summary>카드 모양(<c>AiChatView.axaml</c>)에 바로 적은 글.</summary>
    public const string Ask = "AI 가 이 메뉴 명령을 실행하려 합니다. 「실행」 을 눌러야 실행됩니다.";
    public const string Run = "실행";
    public const string RunTip = "메뉴에서 고른 것과 같이 이 명령을 실행합니다";
    public const string Dismiss = "그만두기";
    public const string DismissTip = "이 명령을 실행하지 않습니다";

    /// <summary>시험이 영어 표를 확인하는 글 전부.</summary>
    public static IReadOnlyList<string> All { get; } =
        [Ran, Started, Unchanged, AlreadyThere, NotRun, Failed, Dismissed, TabNotOpen, TabNotOpenWhere, NotUsableNow, EditorBehind, EditorNotOpen, ScreenNotConnected, ScreenDetached, NoVisibleResult, Target, TargetBehind, TargetGone, TargetConnectionChanged, TargetConnected, TargetNodeChanged, TargetColumn, TargetCell, TargetRow, TargetCellChanged, TargetWaiterChanged, DisconnectsAll, DisconnectsOne, ResetsLayout, ClearsBenchmark, ModalOpen, PlsqlEditor, BrowserNotOpen, RollbackCommandHandler.NeedsGroup, CompareFromJournal, NoCellSelected, NotSorted,
        PlanViewModel.NoPlanToPin, PlanViewModel.NoPinnedPlan, PlanViewModel.NoPlanToCompare, ResultGridModel.SortBlockedNotice, ResultGridModel.FilterBlockedNotice, NavigationCommandHandler.NoName, NavigationCommandHandler.NoObject, NavigationCommandHandler.LookupFailed,
        ObjectNavigationCommandHandler.NothingToReveal, ObjectNavigationCommandHandler.NotInTree, ChangesRuns, SplitsOnBlankLine, ConnectionManagerCommands.TabNotConnected, CompileRunning, SessionMonitor, LockMonitor, SqlMonitor, TuningAssistant, TableStats, SqlEditor, AnyEditor, StateUnknown, Ask, Run, RunTip, Dismiss, DismissTip];

    /// <summary>영어 화면이면 표의 영어로, 아니면(또는 표에 없으면) 그대로.</summary>
    public static string L(string korean) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(korean, out var english) ? english : korean;

    /// <summary>틀(<c>{0}</c>)을 언어에 맞게 고른 뒤 값을 채운다.</summary>
    public static string F(string template, params object?[] args) => string.Format(CultureInfo.CurrentCulture, L(template), args);
}
