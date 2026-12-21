using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Report;
using Oranda.App.Features.Ai.Tuning.Commands;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Execution;
using Oranda.Core.Extensibility;
using Oranda.Core.Settings;
using Oranda.Core.Text;
using Oranda.Core.Tuning;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>
/// 「이 문장 튜닝」 실행 흐름(u5): 시작 확인 창의 선택으로 <see cref="AiRequest"/> 를 만들고, <see cref="IAiDriver"/> 사건을 대화 창에 옮기고,
/// 끝의 구조 결과(<see cref="TuningResult"/>)를 반영한다. 반영 규칙은 둘뿐이다.
/// <list type="bullet">
/// <item>재작성 후보 → 차이 미리보기(<c>previewEdit</c>)에서 사용자가 받아들일 때만, 원래 탭은 그대로 두고 「원래 탭명 (튜닝)」 새 탭에 넣는다.</item>
/// <item>인덱스 CREATE 문안 → 새 탭에 글로만 넣는다. 실행하지 않는다.</item>
/// </list>
/// 멈춤은 진행 중인 요청을 취소하고, 이어 말하기는 앞 요청의 <c>ResumeId</c> 로 다음 요청을 보낸다.
/// </summary>
/// <param name="editor">활성 편집기(문장 읽기와 제안 넣기).</param>
/// <param name="driver">AI 호출 경로.</param>
/// <param name="chat">대화 창 모델.</param>
/// <param name="openTab">글을 새 탭으로 연다(제목, 글, 접속 프로필 — 없으면 null). <paramref name="tabs"/> 가 없을 때만 쓴다.</param>
/// <param name="refreshContext">이어 말하기 때 접속의 지금 설정으로 문맥을 다시 만든다(옛 허용 수준으로 새 요청이 열리지 않게). null 을 돌려주면 이어 말하지 않는다.</param>
/// <param name="sessionFactory">도구 호출의 실행 범위를 만든다(문맥, 이 대화의 값 사전). null 이거나 null 을 돌려주면 도구 없이 보낸다.</param>
/// <param name="masker">SQL 글의 리터럴을 가리고 되돌리는 구현. 가림이 필요한데 null 이면 시작하지 않는다.</param>
/// <param name="maskRequired">이 문맥의 접속에서 리터럴 가림이 필요한가(운영 접속이거나 설정이 켜짐). null 이면 가리지 않는다.</param>
/// <param name="tabs">
/// 시작한 탭을 기억해 그 탭 기준으로 제안을 새 「(튜닝)」 탭에 넣고, 인덱스 후보 탭을 대화당 하나만 열고 바꾼다. null 이면 활성 탭의 문장으로 비교하고 (튜닝) 탭·인덱스 후보 탭을 매번 <paramref name="openTab"/> 으로 연다.
/// </param>
/// <param name="showComparison">적용한 제안을 보기만 하는 비교 창(제목, 원본, 적용한 글). null 이면 적용한 카드에 「비교 보기」 가 없다.</param>
/// <param name="previewEdit">
/// 제안을 보이는 비교 창(고칠 수 있음): 제안 편집, 바뀌는 자리의 원래 글 → 받아들이면 고친 최종 글, 거절하면 null. 편집기의 글은 바꾸지 않는다(제안은 새 탭에 들어간다).
/// null 이면 비교 창을 쓸 수 없어 제안을 넣지 않는다.
/// </param>
/// <param name="settings">지금 설정의 <c>ai</c> 섹션. 대화를 시작할 때 보낼 곳(프로필 id·주소·형식·모델)을 기억하고 이어 말할 때 달라졌는지 확인하며, 라우터에 넘기는 <see cref="AiRequest.Expected"/> 를 채운다. null 이면 확인·기대값 없이 보낸다(시험).</param>
/// <param name="confirmImages">가리는 대화에 새 이미지를 보낼 때 띄우는 확인 창(참이면 보냄). 이 대화가 가리는 중인데 null 이면 이미지는 보내지 않는다(확인 없이 나가지 않게).</param>
/// <param name="auditImages">새 이미지를 보낸다는 사실(장수·크기·받는 곳)을 감사 기록에 남긴다. 실패해도 보내기를 막지 않고 대화 창에 알린다(게이트의 감사와 같은 규칙).</param>
/// <param name="generalContext">
/// 일반 대화(튜닝 없이 보내는 글)의 접속 정보를 보낼 때마다 만든다(<see cref="AiGeneralScope"/>): 활성 접속의 지금 설정과 가리는 대화인지.
/// 연결이 없으면 문맥이 null 이고 DB 도구 없이 답한다. 이 인자 자체가 null 이면 항상 연결 없음·가리지 않음으로 본다(시험).
/// </param>
/// <param name="generalSessionFactory">일반 대화의 도구 실행 범위를 만든다(튜닝의 바인드 값을 싣지 않는다). null 이면 <paramref name="sessionFactory"/> 를 쓴다.</param>
/// <param name="confirmText">가리는 일반 대화에서 입력한 글이 가려지지 않고 나간다는 확인 창(대화당 한 번, 참이면 보냄). 가리는 대화인데 null 이면 보내지 않는다(확인 없이 나가지 않게).</param>
/// <param name="readIndexes">표의 실제 기존 인덱스 열 구성(소유자 — 모르면 빈 글, 표). AI 인덱스 후보를 받은 뒤 대조에 쓴다. null 이거나 못 읽으면 대조를 건너뛴다(「확인 못함」).</param>
/// <param name="gate">
/// 도구 호출 관문. 기타 CLI 에는 도구가 없어 AI 명령의 문맥을 프롬프트 전에 앱이 이 관문으로 미리 읽는다(감사·허용 수준·취소·제한 시간은 관문 그대로).
/// null 이면 미리 읽을 길이 없으므로 미리 읽어야 하는 기타 CLI 명령은 보내지 않는다.
/// </param>
/// <param name="wikiRunner">위키 폴더에서 에이전트를 띄우는 실행기(설계 2026-12-10-llm-wiki-connection §6). null 이면 위키 칩이 켜져 있어도 위키로 보내지 않는다.</param>
/// <param name="wikiConsent">위키로 보내기 전의 확인(<see cref="IWikiConsentGate"/>). null 이면 확인할 길이 없으므로 위키로 보내지 않는다.</param>
/// <param name="wikiTabs">위키 답의 SQL 을 새 SQL 탭으로 열고 실행하는 곳(사용자 결정 2026-12-11). null 이면 열지 않고 답에만 둔다.</param>
/// <param name="resultExport">
/// 일반 대화의 결과 저장 요청(「엑셀로 저장해줘」, <see cref="ChatExportRequest"/>)을 내보내기 창으로 넘기는 곳. null 이면 그 글도 AI 에게 그대로 보낸다.
/// </param>
/// <param name="wikiDirectoryExists">업무·참고 위키 폴더가 있는가(<see cref="Oranda.App.Features.Ai.Wiki.WikiScopePlanner"/>). null 이면 <see cref="System.IO.Directory.Exists(string)"/>.</param>
/// <param name="assistantCards">앱 도구 처리자가 만든 카드를 이 대화에 받는 자리. 일반 대화의 실행 동안만 붙인다. null 이면 카드를 받지 않는다.</param>
/// <param name="isAppRequest">위키를 켠 대화에서 이 글이 앱에 대한 부탁인가(<see cref="Oranda.App.Features.Ai.Assistant.AppRequestRoute"/>). 참이면 위키 대신 일반 대화로 보낸다. null 이면 모두 위키로 보낸다.</param>
/// <param name="shownConnection">지금 접속(보이는 접속)의 id. 접속에 묶이지 않은 탭은 이 접속에서 실행되므로 「편집기에 적용」 이 답의 접속과 견준다. null 이면 묶이지 않은 탭은 견주지 않는다.</param>
public sealed partial class AiTuningFlow(
    IEditorContext editor,
    IAiDriver driver,
    AiChatViewModel chat,
    Action<string, string, Guid?> openTab,
    Func<AiContext, LiteralVault?, AgentSession?>? sessionFactory = null,
    Func<AiContext, CancellationToken, Task<AiContext?>>? refreshContext = null,
    ISqlLiteralMasker? masker = null,
    Func<AiContext, bool>? maskRequired = null,
    IEditorTabs? tabs = null,
    Func<string, string, string, Task>? showComparison = null,
    Func<string, string, CancellationToken, Task<IReadOnlyList<IndexColumnsRow>?>>? readIndexes = null,
    Func<TextEdit, string, CancellationToken, Task<string?>>? previewEdit = null,
    Func<AiSettings?>? settings = null,
    Func<AiImageSendNotice, CancellationToken, Task<bool>>? confirmImages = null,
    Func<AiImageSendNotice, CancellationToken, Task>? auditImages = null,
    Func<CancellationToken, Task<AiGeneralScope>>? generalContext = null,
    Func<AiContext, LiteralVault?, AgentSession?>? generalSessionFactory = null,
    Func<AiImageSendNotice, CancellationToken, Task<bool>>? confirmText = null,
    IAgentGate? gate = null,
    Oranda.Core.Ai.Wiki.IWikiAgentRunner? wikiRunner = null,
    IWikiConsentGate? wikiConsent = null,
    IWikiSqlTabs? wikiTabs = null,
    IChatResultExport? resultExport = null,
    Func<string, bool>? wikiDirectoryExists = null,
    Oranda.App.Features.Ai.Assistant.AssistantCardHost? assistantCards = null,
    Func<string, bool>? isAppRequest = null,
    Func<Guid?>? shownConnection = null)
{
    /// <summary>도구를 부르는 횟수 예산(프롬프트로 알린다).</summary>
    public const int ToolBudget = 12;

    /// <summary>가림이 필요한데 가림 구현이 없을 때 대화 창에 남기는 안내.</summary>
    public const string MaskerMissingText = "이 접속은 SQL 의 리터럴 값을 가려서 보내야 하는데 가림 기능을 쓸 수 없어 튜닝을 시작하지 않았습니다.";

    /// <summary>이어 말하는 사이 보낼 곳(프로필·주소·형식·모델)이 바뀌었을 때 대화 창에 남기는 안내.</summary>
    public const string ProfileChangedText = "모델이 바뀌어 이어 말할 수 없습니다. 「AI 튜닝」 으로 다시 시작하세요.";

    /// <summary>이어 말하는 사이 보낼 곳이 기타 CLI 로 바뀌었을 때의 안내(기타 CLI 는 튜닝을 거절하므로 실제 출구인 새 대화를 알린다).</summary>
    public const string ProfileChangedToCustomCliText = "모델이 기타 CLI 로 바뀌어 이어 말할 수 없습니다. 기타 CLI 는 튜닝을 지원하지 않으므로 「새 대화」 로 시작하세요.";

    private static string ProfileChangedTextFor(AiConversationTarget? now) =>
        AiTuningCustomCli.IsCustom(now) ? ProfileChangedToCustomCliText : ProfileChangedText;

    /// <summary>이어 말하는 중 예외가 났을 때 화면에 보이는 고정 글(상세는 가린 뒤 추적 기록에만 남긴다).</summary>
    public const string FollowUpFailedText = "이어 말하는 중 오류가 났습니다. 자세한 원인은 로그에 남겼습니다.";

    /// <summary>가리는 대화인데 이미지 확인 창을 열 수 없을 때의 안내(확인 없이 보내지 않는다).</summary>
    public const string ImageConfirmMissingText = "이미지는 가려지지 않아 확인이 필요한데 확인 창을 열 수 없어 보내지 않았습니다.";

    /// <summary>문장을 가리지 못했을 때 대화 창에 남기는 안내.</summary>
    public const string MaskFailedText = "문장의 리터럴 값을 가리지 못해(닫히지 않은 문자열 등) 튜닝을 시작하지 않았습니다. 문장을 고친 뒤 다시 시도하세요.";

    private AiContext? _context;
    private AiConversationTarget? _route; // 대화를 시작할 때의 보낼 곳. 이어 말하기·이미지 경고·라우터 기대값의 기준이다
    private TuningStartChoice? _choice;
    private AiCommandSpec? _command; // 이 대화를 연 AI 명령(튜닝 대화면 null). 수명: 새 튜닝·새 명령 시작이 확정될 때 바뀌고, 일반 대화로 넘어가면 지운다
    private SqlStatement? _target;
    private LiteralVault? _vault;
    private Guid? _startTabId;
    private Guid? _indexTabId;
    private Guid? _tuneTabId;
    private CancellationTokenSource? _running;
    private TuningResult? _lastResult;
    private string _promptStatement = string.Empty; // 대화에 보낸 대상 문장(가린 대화면 가린 글): 레포트용
    private DateTimeOffset _startedAt;
    private readonly List<AiTuningReportTurn> _reportTurns = []; // 차례별 구조 결과(레포트용): 이어 말하기가 앞 차례 결과를 덮지 않게 모은다
    private int _generation;
    private bool _preparing; // 이어 말하기가 확인·감사를 거치는 중(요청이 시작되기 전)이다: 겹쳐 시작하지 않는다

    /// <summary>
    /// 대화 창의 멈춤·이어 말하기를 이 흐름에 잇는다(창당 한 번). <paramref name="followUps"/> 가 거짓이면 이어 말하기는 잇지 않는다
    /// (대화 창 앞에서 보낼 곳을 먼저 확인하는 쪽이 <see cref="FollowUpAsync(ChatFollowUp, CancellationToken)"/> 를 직접 부른다).
    /// </summary>
    public void Attach(bool followUps = true)
    {
        chat.StopRequested += (_, _) => Stop();
        if (!followUps)
        {
            return;
        }

        chat.FollowUpRequested += async (_, followUp) =>
        {
            try
            {
                await FollowUpAsync(followUp).ConfigureAwait(true);
            }
#pragma warning disable CA1031 // 이벤트 처리기라 예외를 밖으로 내면 앱 전역 미처리 예외가 된다: 대화 창에 알린다.
            catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
            {
                System.Diagnostics.Trace.TraceError("이어 말하기 중 예외: {0}", AiErrorText.Redact(ex.GetType().Name + ": " + ex.Message));
                chat.AddAssistantText(FollowUpFailedText);
            }
        };
    }

    /// <summary>
    /// 지금 대화를 연 AI 명령(없으면 null = 튜닝). 대화 창이 튜닝 대화가 아니게 되면(새 대화·일반 대화) 앞 명령을 물려받지 않도록 null 로 본다.
    /// 시험·이어 말하기 확인용.
    /// </summary>
    internal AiCommandSpec? Command => chat.IsTuning ? _command : null;

    /// <summary>마지막으로 반영한 구조 결과(시험·이어 말하기 확인용).</summary>
    public TuningResult? LastResult => _lastResult;

    /// <summary>
    /// 대화가 새로 확정될 때마다 늘어난다(시작이 문장 없음·가림 불가로 거부되면 그대로). 호출하는 쪽이 이 값으로 「이번 시작이 앞 대화를 바꿨는지」 를 안다:
    /// 거부된 시작이 대화에 딸린 상태(접속 프로필 등)를 바꿔 두면 앞 대화의 이어 말하기가 엉뚱한 접속으로 간다.
    /// </summary>
    public int Generation => _generation;

    /// <summary>요청이 진행 중이다(다시 시작하거나 이어 말할 수 없다).</summary>
    public bool IsRunning => _running is not null;

    /// <summary>진행 중인 요청을 멈춘다.</summary>
    /// <summary>「로컬 AI」 로 시작한 실행이 도는 중에 지정이 풀렸거나 보낼 곳이 바뀌어 멈췄을 때의 안내.</summary>
    public const string LocalAiLapsedText = "「로컬 AI」 지정이나 AI 모델이 바뀌어 실행을 멈췄습니다. 값을 가리지 않은 결과를 더 보내지 않습니다.";

    /// <summary>
    /// 「로컬 AI」 로 시작한 실행이 도는 중에 설정이 바뀌어 보낼 곳이 달라졌으면 실행을 멈춘다(D-045). 앞으로의 도구 결과가 가리지 않은 채 나가지 않게 한다.
    /// 설정을 다시 읽는 곳은 여기뿐이고, 게이트는 시작 때 담은 값만 본다. 멈췄으면 true.
    /// </summary>
    public bool StopIfLocalAiLapsed()
    {
        if (!IsRunning || _route is not { LocalAi: true } started || CurrentTarget(started.Tier) is not { } now || started.IsSameAs(now))
        {
            return false;
        }

        Stop();
        chat.AddAssistantText(LocalAiLapsedText);
        return true;
    }

    public void Stop()
    {
        _running?.Cancel();
        if (_preloading is { } preloading)
        {
            _preloadStopRequested = true;
            preloading.Cancel(); // 기타 CLI 명령의 문맥 미리 읽기도 멈춘다
        }
    }

    /// <summary>
    /// 새 튜닝을 시작한다. 시작할 문장이 없으면(커서가 문장 밖) 대화 창에 안내만 남기고 끝낸다.
    /// </summary>
    public async Task StartAsync(TuningStartChoice choice, AiContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(choice);
        ArgumentNullException.ThrowIfNull(context);
        if (IsRunning || _preparing)
        {
            chat.AddAssistantText("튜닝이 진행 중입니다. 멈춤을 누른 뒤 다시 시작하세요.");
            return;
        }

        // 기타 CLI 는 DB 도구가 없어 튜닝에 쓰지 않는다. 아래 _route 와 같은 값으로 판단해, 확인한 뒤 설정이 바뀌어도 어긋나지 않게 한다.
        var route = CurrentTarget(TierFor(AiCommandTiers.Tune));
        if (AiTuningCustomCli.IsCustom(route))
        {
            chat.AddAssistantText(AiTuningCustomCli.TuningText);
            return;
        }

        context = context with { LocalAi = route?.LocalAi == true }; // 값을 가릴지도 실제 전송처(_route)와 같은 값으로 정한다(D-045)

        var statement = editor.GetCurrentStatement();
        if (statement is null)
        {
            chat.AddAssistantText("튜닝할 문장을 찾지 못했습니다. 커서를 문장 안에 두고 다시 시도하세요.");
            return;
        }

        // 가림이 필요하면 대화 하나에 쓸 사전을 만들고 문장을 가린다. 못 하면 원래 글을 보내지 않고 시작을 거부한다.
        if (!TryMaskStatement(context, statement, MaskerMissingText, MaskFailedText, out var vault, out var promptStatement))
        {
            return;
        }

        _command = null; // 튜닝 대화다(앞 명령 대화의 종류가 남지 않게)
        _route = route;
        _choice = choice;
        _target = statement;
        _vault = vault;
        _promptStatement = promptStatement;
        _startedAt = DateTimeOffset.Now;
        _startTabId = tabs is null ? null : editor.GetActiveDocument()?.TabId; // 문장을 읽은 탭: 튜닝하는 사이 다른 탭이 활성이 돼도 이 탭 기준으로 제안을 넣는다
        _indexTabId = null; // 인덱스 후보 탭은 대화 하나에 하나다
        _tuneTabId = null; // 「(튜닝)」 탭도 대화 하나에 하나다
        _generation++;
        _reportTurns.Clear();
        _context = context with { StatementText = statement.Text, AllowRiskyFunctions = choice.RunRiskyFunctions }; // 원문: 범위 검사·추출기가 쓴다(LLM 으로 가지 않는다)
        chat.StartConversation("튜닝 — " + Shorten(promptStatement, 40));
        chat.IsBusy = true;
        try
        {
            await RunAsync(BuildPrompt(choice, promptStatement, vault, JoinSyntax), resumeId: null, userText: null, images: [], ct).ConfigureAwait(true);
        }
        finally
        {
            chat.IsBusy = false;
        }
    }

    /// <summary>
    /// 이 문맥의 접속이 리터럴 가림을 요구하면 대화 하나에 쓸 사전을 만들고 <paramref name="statement"/> 를 가린다(튜닝과 명령이 같이 쓴다).
    /// 가림 구현이 없거나 가리지 못하면 원래 글을 보내지 않도록 <paramref name="missingText"/>·<paramref name="failedText"/> 를 대화 창에 남기고 false.
    /// 가림이 필요 없으면 사전 없이 원래 글로 true.
    /// </summary>
    /// <summary>설정 「주석도 가리기」(<see cref="AiSettings.MaskComments"/>). 설정을 읽을 수 없으면 끔(주석·힌트는 그대로 보낸다).</summary>
    private bool MaskCommentsSetting => settings?.Invoke()?.MaskComments == true;

    private bool TryMaskStatement(AiContext context, SqlStatement statement, string missingText, string failedText, out LiteralVault? vault, out string promptStatement)
    {
        vault = null;
        promptStatement = statement.Text;
        if (maskRequired?.Invoke(context) != true)
        {
            return true;
        }

        if (masker is null)
        {
            chat.AddAssistantText(missingText);
            return false;
        }

        try
        {
            vault = masker.CreateVault(statement.Text, MaskCommentsSetting);
            var masked = masker.Mask(statement.Text, vault);
            if (!masked.Succeeded)
            {
                vault = null;
                chat.AddAssistantText(failedText);
                return false;
            }

            vault.RememberStatement(masked.Text, statement.Text);
            promptStatement = masked.Text;
            return true;
        }
#pragma warning disable CA1031 // 가림 구현의 어떤 실패든 원래 글을 보내는 쪽으로 이어지면 안 된다: 시작을 거부한다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            vault = null;
            promptStatement = statement.Text;
            chat.AddAssistantText(failedText);
            return false;
        }
    }

    /// <summary>
    /// 이 요청의 글을 가려 보내야 하는가(<see cref="AiRequest.MaskingRequired"/>). 사전이 있거나 가림 판단을 모르면(판단 쪽이 없음) 참으로 닫는다.
    /// 가림이 필요 없다고 확인된 요청만 거짓이며, 이 값을 읽는 것은 값을 가려 보낼 수 없는 기타 CLI 의 라우터뿐이다.
    /// </summary>
    private bool MaskingRequiredFor(AiContext context, LiteralVault? vault) =>
        vault is not null || maskRequired is null || maskRequired(context);

    /// <summary>이 등급의 요청이 지금 보낼 곳(설정을 모르면 null). 이어 말하기는 시작 때의 등급(<see cref="AiConversationTarget.Tier"/>)으로 다시 읽어 같은 모델로 보낸다.</summary>
    /// <summary>대화 창의 작업 모델(「모델 ▾」 칩, <see cref="AiSettings.PinnedTier"/>)이 정한 등급. 자동이면 명령이 원한 등급 그대로.</summary>
    private AiTier TierFor(AiTier requested) => settings?.Invoke()?.PinnedTier ?? requested;

    private AiConversationTarget? CurrentTarget(AiTier tier) => settings?.Invoke() is { } current ? AiConversationTarget.From(current, tier) : null;

    /// <summary>명령의 등급과 입력 크기로 보낼 곳을 고른다(크기 올림). 확인 창·가림 판단보다 먼저 부른다.</summary>
    private AiConversationTarget? ChooseTarget(AiTier tier, string? text) =>
        settings?.Invoke() is { } current ? AiConversationTarget.Choose(current, tier, AiTierRouting.EstimateTokens(text) + AiTierRouting.PromptOverheadTokens) : null;

    /// <summary>설정의 조인 문법. 요청을 만들 때마다 읽으므로 대화 중에 바꾸면 다음 요청부터 따른다. 설정을 모르면 Oracle.</summary>
    private AiJoinSyntax JoinSyntax => settings?.Invoke()?.JoinSyntax ?? AiJoinSyntax.Oracle;

    private async Task RunAsync(string prompt, string? resumeId, string? userText, IReadOnlyList<ChatImage> images, CancellationToken ct, AiConversationTarget? route = null, AgentSession? prepared = null)
    {
        var context = _context!;
        var conversation = chat.ConversationGeneration;
        var choice = _choice!;
        var vault = _vault; // 결과를 반영하는 동안(미리보기 창) 새 대화가 시작돼도 이 대화의 사전·문장을 쓴다
        var target = _target!;
        var startTab = _startTabId;
        var command = Command; // 결과를 반영하는 동안 새 대화가 시작돼도 이 요청을 연 명령의 규칙을 쓴다
        var userLine = resumeId is null
            ? command?.UserLine ?? "이 문장 튜닝" + (choice.Benchmark ? " · 벤치마크 켬" : string.Empty) + (choice.RunRiskyFunctions ? " · 위험 함수도 실행" : string.Empty)
            : userText ?? prompt;
        chat.BeginTurn(userLine, images);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _running = cts;
        // 명령은 튜닝의 바인드 값을 싣지 않는 쪽(일반 대화와 같은 범위 만들기)을 쓴다: 명령은 문장을 실행하지 않는다.
        var session = prepared ?? (command is null ? sessionFactory : generalSessionFactory ?? sessionFactory)?.Invoke(context, vault); // prepared: 미리 읽는 데 쓴 같은 범위(실행이 끝나면 회수한다)
        var request = new AiRequest(
            prompt, context, resumeId, command is null ? TuningResult.Schema() : command.OutputSchema, choice.ModelId == "default" ? null : choice.ModelId, session,
            choice.EffortId == TuningStartInfo.DefaultModelId ? null : choice.EffortId,
            Images: images.Count == 0 ? null : [.. images.Select(i => i.Attachment)],
            Expected: (route ?? _route)?.ToExpectation(), // 확인 창에 적은 곳과 실제 전송처가 같게: 라우터가 설정의 활성 프로필과 대조한다(profile_changed)
            MaskingRequired: MaskingRequiredFor(context, vault), // 값을 가려 보낼 수 없는 기타 CLI 의 라우터만 읽는다(알 수 없으면 참으로 닫는다)
            Tier: (route ?? _route)?.Tier ?? AiTier.Main, // 확인한 대상의 등급(라우터는 등급을 바꾸지 않는다)
            RequestedTier: (route ?? _route)?.RequestedTier);
        JsonElement? result = null;
        try
        {
            chat.DisplayVault = vault; // 가린 튜닝·명령 대화의 AI 글·도구 카드도 이 대화의 사전이 발급한 자리표시만 되돌려 보인다(화면·복사 전용)
            await chat.RunAsync(Capture(driver.RunAsync(request, cts.Token), r => result = r, cts.Token), cts.Token).ConfigureAwait(true);
        }
        finally
        {
            _running = null;
            chat.DisplayVault = null;
            session?.Revoke();
        }

        if (result is { } structured && !cts.IsCancellationRequested && (command is null || command.OutputSchema is not null))
        {
            await ApplyResultAsync(structured, choice, vault, target, startTab, conversation, command, ct).ConfigureAwait(true);
        }
    }

    /// <summary>사건을 그대로 흘려 보내면서 끝의 구조 결과를 붙잡는다.</summary>
    private static async IAsyncEnumerable<AiEvent> Capture(IAsyncEnumerable<AiEvent> events, Action<JsonElement?> onResult, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var e in events.WithCancellation(ct).ConfigureAwait(false))
        {
            if (e is AiFinal { Result: { } r })
            {
                onResult(r);
            }

            yield return e;
        }
    }

    /// <summary>이 대화의 도구 수준 상한(명령이 없으면 상한 없음)을 <paramref name="level"/> 에 건다.</summary>
    internal static AiAccessLevel Cap(AiCommandSpec? command, AiAccessLevel level) =>
        command is null ? level : (AiAccessLevel)Math.Min((int)level, (int)command.AccessCeiling);

    private static string OneLine(string value) => value.ReplaceLineEndings(" ").Trim();

    private static string Shorten(string value, int max)
    {
        var line = OneLine(value);
        return line.Length <= max ? line : line[..max] + "…";
    }
}
