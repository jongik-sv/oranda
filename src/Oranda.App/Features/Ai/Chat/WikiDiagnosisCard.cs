using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.Localization;
using Oranda.Core.Ai.Gate;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>
/// 위키 실행 진단 카드(사용자 요청 2026-12-11): 위키 차례가 SQL 없이 또는 오류로 끝났고 <see cref="WikiRunDiagnosis"/> 가 문제를 찾았을 때 대화 창에 하나 남긴다.
/// 문제마다 한 줄 요약 · 무엇(오류 줄 그대로) · 어디서(도구 단계·명령) · 누가 고칠 수 있나, 아래에 「문제 보고서 저장…」 단추(기존 보고서 창을 연다).
/// 시간 초과로 끝난 차례면 「시간 늘려 다시 보내기」 단추도 있다(사용자 제보 2026-12-11): 한 번만 누를 수 있다.
/// 화면 글은 가리는 대화면 이 차례의 사전으로 자리표시를 되돌려 보인다(화면 전용). 보고서에는 받은 그대로의 글(<see cref="ReportLines"/>)을 남긴다.
/// 모양은 <c>AiChatView.axaml</c> 의 DataTemplate.
/// </summary>
public sealed partial class WikiDiagnosisCard
{
    private readonly Action _openReport;
    private readonly Func<Task<bool>>? _retry;
    private bool _retried;

    /// <param name="problems">찾은 문제(하나 이상).</param>
    /// <param name="vault">가리는 대화의 사전(화면 되돌림 전용). 가리지 않으면 null.</param>
    /// <param name="openReport">「문제 보고서 저장…」 을 누르면 부른다(대화 창이 보고서 창을 연다).</param>
    /// <param name="retry">「시간 늘려 다시 보내기」 를 누르면 부른다(시간 초과 차례만). 보냈으면 true. 없으면 단추를 숨긴다.</param>
    public WikiDiagnosisCard(IReadOnlyList<WikiProblem> problems, LiteralVault? vault, Action openReport, Func<Task<bool>>? retry = null)
    {
        ArgumentNullException.ThrowIfNull(problems);
        _openReport = openReport ?? throw new ArgumentNullException(nameof(openReport));
        _retry = retry;
        if (problems.Count == 0)
        {
            throw new ArgumentException("문제가 하나 이상 있어야 합니다.", nameof(problems));
        }

        Problems = problems;
        Items = [.. problems.Select(p => WikiDiagnosisItem.From(p, vault is null ? t => t : vault.RestoreForDisplay))];
        ReportLines = [.. problems.Select(p => WikiDiagnosisItem.From(p, t => t).ReportLine)];
    }

    /// <summary>찾은 문제(받은 그대로).</summary>
    public IReadOnlyList<WikiProblem> Problems { get; }

    /// <summary>화면에 보일 문제들(되돌린 글).</summary>
    public IReadOnlyList<WikiDiagnosisItem> Items { get; }

    /// <summary>문제 보고서·「Oranda 가 한 일」 에 남길 줄(받은 그대로의 글, 문제마다 한 줄).</summary>
    public IReadOnlyList<string> ReportLines { get; }

    /// <summary>카드 머리 한 줄.</summary>
    public string Title { get; } = WikiDiagnosisText.L(WikiDiagnosisText.CardTitle);

    [RelayCommand]
    private void OpenReport() => _openReport();

    /// <summary>「시간 늘려 다시 보내기」 단추를 보인다(시간 초과로 끝난 차례).</summary>
    public bool CanRetry => _retry is not null;

    private bool CanRetryNow() => _retry is not null && !_retried;

    /// <summary>
    /// 제한을 두 배로 늘려 저장하고 같은 질문을 새 위키 세션으로 다시 보낸다. 보냈으면 꺼진다(두 번 보내지 않게).
    /// 보내지 못했으면(실행 중·위키가 꺼짐·저장 실패) 다시 누를 수 있게 둔다.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRetryNow))]
    private async Task RetryAsync()
    {
        if (_retry is null || _retried)
        {
            return;
        }

        _retried = true;
        RetryCommand.NotifyCanExecuteChanged();
        if (!await _retry().ConfigureAwait(true))
        {
            _retried = false;
            RetryCommand.NotifyCanExecuteChanged();
        }
    }
}

/// <summary>진단 카드의 문제 하나(화면 글).</summary>
public sealed record WikiDiagnosisItem(string Headline, string What, string Where, string Who)
{
    /// <summary>보고서 한 줄: 「요약 · 무엇: … · 어디서: … · 누가 고칠 수 있나: …」.</summary>
    public string ReportLine => Headline + " · " + What + " · " + Where + " · " + Who;

    internal static WikiDiagnosisItem From(WikiProblem problem, Func<string, string> show)
    {
        var subject = show(problem.Subject);
        var headline = problem.Kind switch
        {
            WikiProblemKind.PythonModule when problem.PythonPath is { Length: > 0 } python => WikiDiagnosisText.F(WikiDiagnosisText.PythonModuleWithPath, subject, show(python)),
            WikiProblemKind.PythonModule => WikiDiagnosisText.F(WikiDiagnosisText.PythonModule, subject),
            WikiProblemKind.CommandNotFound => WikiDiagnosisText.F(WikiDiagnosisText.CommandNotFound, subject),
            WikiProblemKind.PermissionDenied => WikiDiagnosisText.F(WikiDiagnosisText.PermissionDenied, subject),
            WikiProblemKind.Timeout => WikiDiagnosisText.L(WikiDiagnosisText.Timeout),
            WikiProblemKind.NotLoggedIn => WikiDiagnosisText.L(WikiDiagnosisText.NotLoggedIn),
            _ => WikiDiagnosisText.L(WikiDiagnosisText.Unknown),
        };
        var who = problem.Kind switch
        {
            WikiProblemKind.PythonModule or WikiProblemKind.CommandNotFound => WikiDiagnosisText.WhoEnvironment,
            WikiProblemKind.PermissionDenied => WikiDiagnosisText.WhoPermission,
            WikiProblemKind.Timeout => WikiDiagnosisText.WhoTimeout,
            WikiProblemKind.NotLoggedIn => WikiDiagnosisText.WhoLogin,
            _ => WikiDiagnosisText.WhoUnknown,
        };
        return new WikiDiagnosisItem(
            headline,
            WikiDiagnosisText.F(WikiDiagnosisText.What, show(problem.ErrorLine)),
            WikiDiagnosisText.F(WikiDiagnosisText.Where, show(problem.Where)),
            WikiDiagnosisText.F(WikiDiagnosisText.Who, WikiDiagnosisText.L(who)));
    }
}

/// <summary>
/// 진단 카드 글. 바인딩으로 보이거나 값이 섞여 <see cref="LiteralTranslator"/> 가 바꾸지 않으므로, 영어 화면이면 만들 때 문구 표(literals-en.json)의 영어를 쓴다.
/// </summary>
public static class WikiDiagnosisText
{
    public const string CardTitle = "위키 실행 문제";
    public const string PythonModuleWithPath = "위키 실행 환경 문제: Python 패키지 {0} 가 없습니다 (python3 = {1}). 위키 관리자나 이 PC 설정을 고쳐야 합니다.";
    public const string PythonModule = "위키 실행 환경 문제: Python 패키지 {0} 가 없습니다. 위키 관리자나 이 PC 설정을 고쳐야 합니다.";
    public const string CommandNotFound = "위키 실행 환경 문제: 명령 {0} 를 찾지 못했습니다(PATH). 위키 관리자나 이 PC 설정을 고쳐야 합니다.";
    public const string PermissionDenied = "위키 실행 환경 문제: 권한이 없어 {0} 를 쓰지 못했습니다. 이 PC 설정(파일 권한)을 고쳐야 합니다.";
    public const string Timeout = "위키 실행이 제한 시간 안에 끝나지 않았습니다. 위키 칩 ▾ > 시간 제한 또는 설정 > AI > 위키 시간 제한에서 늘리거나 아래 「시간 늘려 다시 보내기」 를 누르세요. 자주 그러면 위키 관리자에게 느린 단계를 알리세요.";
    public const string NotLoggedIn = "Claude Code 에 로그인되어 있지 않아 위키를 실행하지 못했습니다. 이 PC 에서 claude 로그인을 해야 합니다.";
    public const string Unknown = "위키 실행 중 문제가 생겼습니다. 아래 오류를 위키 관리자에게 알리거나 문제 보고서를 Oranda 개발자에게 보내세요.";
    public const string What = "무엇: {0}";
    public const string Where = "어디서: {0}";
    public const string Who = "누가 고칠 수 있나: {0}";
    public const string WhereTool = "위키 도구 {0}번째 단계 · {1} · {2}";
    public const string WhereToolOnly = "위키 도구 {0}번째 단계 · {1}";
    public const string WhereAnswer = "위키 답";
    public const string WhereRun = "위키 실행(claude)";
    public const string WhoEnvironment = "위키 관리자(필요한 도구 안내) · 이 PC 설정(설치·PATH)";
    public const string WhoPermission = "이 PC 설정(파일 권한) · 위키 관리자";
    public const string WhoTimeout = "위키 칩 ▾ > 시간 제한 또는 설정 > AI > 위키 시간 제한 · 위키 관리자(느린 단계)";
    public const string Retry = "시간 늘려 다시 보내기";
    public const string RetryTip = "위키 시간 제한을 두 배(10분 이상, 30분까지)로 늘려 저장하고 같은 질문을 새 위키 세션으로 다시 보냅니다";
    public const string WhoLogin = "이 PC 설정(터미널에서 claude 로그인)";
    public const string WhoUnknown = "위키 관리자 · Oranda 개발자(문제 보고서)";
    public const string ReportTip = "이 대화의 위키 기록·도구 출력·실행 환경을 담은 문제 보고서를 저장합니다";

    /// <summary>시험이 영어 표를 확인하는 글 전부.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        CardTitle, PythonModuleWithPath, PythonModule, CommandNotFound, PermissionDenied, Timeout, NotLoggedIn, Unknown, What, Where, Who,
        WhereTool, WhereToolOnly, WhereAnswer, WhereRun, WhoEnvironment, WhoPermission, WhoTimeout, WhoLogin, WhoUnknown, ReportTip, Retry, RetryTip,
    ];

    /// <summary>영어 화면이면 표의 영어로, 아니면(또는 표에 없으면) 그대로.</summary>
    public static string L(string korean) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(korean, out var english) ? english : korean;

    /// <summary>틀(<c>{0}</c>)을 언어에 맞게 고른 뒤 값을 채운다.</summary>
    public static string F(string template, params object?[] args) => string.Format(CultureInfo.CurrentCulture, L(template), args);
}
