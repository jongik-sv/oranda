using System.Runtime.InteropServices;
using Oranda.App.Features.Ai.ProblemReport;
using Oranda.App.Features.Localization;
using Oranda.App.Features.Update;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>
/// 「문제 보고서 저장…」(제목 줄 단추): 이 대화의 줄·위키 차례 기록(<see cref="ProblemLog"/>)·오늘 앱 로그·환경 요약으로 보고서 창의 모델을 만든다.
/// </summary>
public sealed partial class AiChatViewModel
{
    /// <summary>이 대화의 보고서 재료(대화 줄의 때·위키 차례). 새 대화가 열리면 비운다.</summary>
    public ChatProblemLog ProblemLog { get; }

    /// <summary>지금 접속의 DBMS·환경 라벨과 가릴 값(접속 사용자·호스트 등)을 읽는 쪽. AI 에 이을 때 셸이 연결한다. 없으면 접속 없음·가릴 값 없음.</summary>
    internal Func<CancellationToken, Task<ProblemReportConnection>>? ProblemReportConnectionProvider { get; set; }

    /// <summary>오늘 앱 로그에서 고른 줄을 읽는다. 시험이 바꾼다.</summary>
    internal Func<IReadOnlyList<string>?> AppLogReader { get; set; } = () => ProblemReportLog.ReadToday();

    /// <summary>보고서 창의 모델을 만든다(재료는 이때 한 번 받아 둔다).</summary>
    public async Task<ProblemReportViewModel> CreateProblemReportAsync(CancellationToken ct = default)
    {
        var connection = ProblemReportConnectionProvider is { } provider ? await provider(ct).ConfigureAwait(true) : ProblemReportConnection.None;
        var settings = SettingsProvider();
        var environment = new ProblemReportEnvironment
        {
            AppVersion = AppVersion.Display,
            Os = RuntimeInformation.OSDescription + " (" + RuntimeInformation.OSArchitecture + ")",
            DotNet = RuntimeInformation.FrameworkDescription,
            UiLanguage = LiteralTranslator.Language,
            AiTarget = ModelLabel,
            Model = settings?.Model,
            Effort = settings?.Effort,
            MaskLiterals = settings?.MaskLiterals ?? false,
            WikiTimeoutSeconds = settings?.Wiki.TimeoutSeconds ?? Oranda.Core.Ai.Wiki.AiWikiSettings.DefaultTimeoutSeconds,
            Wikis = settings?.Wiki.Entries ?? [],
            ConnectionDbms = connection.Dbms,
            ConnectionEnvironment = connection.Environment,
        };
        var input = new ProblemReportInput
        {
            CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(UtcNow(), DateTimeKind.Utc)).ToLocalTime(),
            Environment = environment,
            Conversation = ProblemLog.Conversation(),
            WikiTurns = [.. ProblemLog.WikiTurns],
            AppLog = AppLogReader(),
            Secrets = connection.Secrets,
        };
        return new ProblemReportViewModel(input);
    }
}
