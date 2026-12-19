using System;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Oranda.App.Features.Ai.Agent;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Tuning.Commands;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.DataTransfer;
using Oranda.App.Features.Execution;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Core.Extensibility;
using Oranda.Core.Settings;
using Oranda.Core.Shell;
using Oranda.Core.Tuning;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>
/// 「AI 튜닝」 명령이 부르는 조립 한 곳: 편집기의 현재 문장과 보이는 세션의 접속으로 시작 확인 창을 띄우고, 확정되면 대화 창을 열어
/// <see cref="AiTuningFlow"/> 를 시작한다. 흐름은 대화 창 모델마다 하나만 만들어 쓴다(멈춤·이어 말하기 연결이 창당 한 번이라서).
/// </summary>
public sealed partial class AiTuningLauncher(IServiceProvider services)
{
    private static readonly ConditionalWeakTable<IServiceProvider, AiTuningLauncher> Launchers = [];

    private AiChatViewModel? _flowChat;
    private AiChatViewModel? _wiredChat;
    private IDisposable? _settingsSubscription;
    private AiTuningFlow? _flow;
    private ConnectionProfile? _profile;
    private readonly TuningStartBinds _binds = new();

    // 이 대화의 운영 벤치마크 제한 시간(초). 시작 창에서 확정한 값이며 이어 말하기도 같은 값을 쓴다(설정에는 저장하지 않는다).
    // 아직 시작한 적이 없으면 기본 30초로 닫는다(제한 없음은 사용자가 0 으로 명시한 경우에만).
    private int _benchmarkTimeoutSeconds = AiSettings.DefaultBenchmarkTimeoutSeconds;

    /// <summary>시험용: 도구 창을 띄우지 않고 쓸 대화 창 모델을 직접 준다(전역 <see cref="AiChatViewModel.Current"/> 를 거치지 않게).</summary>
    internal Func<Task<AiChatViewModel?>>? ChatOverride { get; set; }

    /// <summary>튜닝을 시작하다 예외가 났을 때 화면에 보이는 고정 글(상세는 가린 뒤 추적 기록에만 남긴다).</summary>
    public const string StartFailedText = "AI 튜닝을 시작하지 못했습니다. 자세한 원인은 로그에 남겼습니다.";

    /// <summary>활성 문서가 지금 접속의 SQL 탭이 아니라 튜닝을 시작하지 않았을 때 대화 창에 남기는 안내.</summary>
    public const string OtherDocumentText = "활성 문서가 지금 접속의 SQL 탭이 아니라서 튜닝을 시작하지 않았습니다(PL/SQL 편집기·객체 상세이거나 다른 접속의 탭). 튜닝할 SQL 탭을 열고 문장 위에 커서를 둔 뒤 다시 시도하세요.";

    /// <summary>서비스 모음마다 하나인 조립(명령 처리기와 대화 창이 같은 것을 쓴다: 흐름은 대화 창당 하나라서).</summary>
    public static AiTuningLauncher For(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return Launchers.GetValue(services, s => new AiTuningLauncher(s));
    }

    /// <summary>
    /// 튜닝을 시작한다. 시작할 수 없거나(접속·문장 없음) 사용자가 취소하면 아무것도 하지 않는다. 시작하다 예외가 나면 대화 창에 원인을 남긴다
    /// (명령 실행 경로 <c>RegistryCommand</c> 는 예외를 추적 기록에만 남기므로, 여기서 잡지 않으면 사용자에게 아무것도 보이지 않는다).
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await RunCoreAsync(ct).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 어떤 실패든 명령 경로에서 삼켜지기 전에 대화 창에 보인다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            Trace.TraceError("AI 튜닝 시작 중 예외: {0}", AiErrorText.Redact(ex.GetType().Name + ": " + ex.Message));
            await ReportFailureAsync(StartFailedText).ConfigureAwait(true);
        }
    }

    /// <summary>명령(SQL 설명·실행 계획 해설·오류 고치기)을 시작하다 예외가 났을 때 화면에 보이는 고정 글.</summary>
    public const string CommandStartFailedText = "AI 명령을 시작하지 못했습니다. 자세한 원인은 로그에 남겼습니다.";

    /// <summary>활성 문서가 지금 접속의 SQL 탭이 아니라 명령을 보내지 않았을 때 대화 창에 남기는 안내.</summary>
    public const string CommandOtherDocumentText = "활성 문서가 지금 접속의 SQL 탭이 아니라서 보내지 않았습니다(PL/SQL 편집기·객체 상세이거나 다른 접속의 탭). SQL 탭을 열고 다시 시도하세요.";

    /// <summary>
    /// AI 명령 하나를 시작한다(시작 확인 창 없이 바로). 보낼 수 없거나 명령이 거부하면 대화 창에 이유만 남기고 앞 대화는 건드리지 않는다.
    /// 시작하다 예외가 나면 <see cref="RunAsync"/> 와 같이 대화 창에 고정 글을 남긴다.
    /// </summary>
    public async Task RunCommandAsync(AiCommandSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        try
        {
            await RunCommandCoreAsync(spec, ct).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 어떤 실패든 명령 경로에서 삼켜지기 전에 대화 창에 보인다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            Trace.TraceError("AI 명령 시작 중 예외({0}): {1}", spec.Id, AiErrorText.Redact(ex.GetType().Name + ": " + ex.Message));
            await ReportFailureAsync(CommandStartFailedText).ConfigureAwait(true);
        }
    }

    private async Task ReportFailureAsync(string text)
    {
        try
        {
            if (await ShowChatAsync().ConfigureAwait(true) is { } chat)
            {
                chat.AddAssistantText(text);
            }
        }
#pragma warning disable CA1031 // 알리는 일마저 실패하면 더 할 수 있는 것이 없다(추적 기록은 위에서 남겼다).
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            Trace.TraceError("AI 튜닝 오류를 대화 창에 남기지 못했습니다: {0}", ex);
        }
    }

    /// <summary>튜닝과 명령이 같이 쓰는 시작 앞부분의 결과.</summary>
    private sealed record StartScope(
        IEditorContext Editor,
        IAiDriver Driver,
        ConnectionProfile Profile,
        AiSettings Settings,
        EditorSnapshot? Document,
        string? TabId,
        AiStatementSource Source,
        SqlStatement? Statement);

    /// <summary>
    /// 시작 앞부분 공통: 서비스·보이는 세션 확인, 진행 중이면 그 창만 보임, 활성 문서가 지금 접속의 SQL 탭인지 확인(아니면 <paramref name="otherDocumentText"/> 를 알림),
    /// 저장된 최신 프로필 읽기. 시작하지 않을 때 null.
    /// </summary>
    private async Task<StartScope?> ResolveStartAsync(string otherDocumentText, CancellationToken ct)
    {
        if (services.GetService(typeof(IEditorContext)) is not IEditorContext raw
            || services.GetService(typeof(IAiDriver)) is not IAiDriver driver
            || services.GetService(typeof(IEventBus)) is not IEventBus bus
            || ExecutionState.For(bus).ShownProfile is not { } shown)
        {
            return null;
        }

        // MyBatis 문장 탭처럼 글이 그대로 SQL 이 아닌 탭은 맡는 곳(IAiSqlSource)이 낸 SQL(펼친 SQL)로 본다(설계 §3.4). 그 밖의 탭은 그대로다.
        var editor = AiSqlSourceEditor.Wrap(services, raw);

        if (_flow is { IsRunning: true } || AiChatViewModel.Current?.Owner is { IsRunning: true })
        {
            await ShowChatAsync().ConfigureAwait(true); // 진행 중인 작업이 있다(튜닝 또는 대화를 가진 다른 흐름): 새로 시작하지 않고 그 창만 보인다
            return null;
        }

        // 활성 문서가 지금 접속의 SQL 탭이 아니면(PL/SQL 편집기·객체 상세·다른 접속의 탭, 또는 판단 불가) 시작 창을 띄우지 않고 알린다:
        // 편집기 맥락은 마지막 SQL 탭의 문장을 돌려주므로 그대로 두면 다른 접속 탭의 문장이 지금 접속의 가림·허용 수준 아래로 나간다. 일반 대화와 같은 판단이다.
        var (source, statement) = AiStatementScope.Resolve(editor, SqlDocumentActive(), shown.Id);
        if (source == AiStatementSource.OtherDocument)
        {
            await ReportFailureAsync(otherDocumentText).ConfigureAwait(true);
            return null;
        }

        // 보이는 세션의 프로필은 접속할 때의 사본이라, 접속 편집에서 바꾼 AI 허용 수준·환경 라벨이 빠져 있다. 저장된 최신 값을 쓴다.
        var profile = await LatestProfileAsync(shown, ct).ConfigureAwait(true) ?? shown;
        await ReloadAiSettingsAsync(ct).ConfigureAwait(true);
        var settings = (services.GetService(typeof(SettingsService)) as SettingsService)?.Current.Ai ?? new AiSettings();
        var document = editor.GetActiveDocument();
        var tabId = document?.TabId.ToString("N", CultureInfo.InvariantCulture);
        return new StartScope(editor, driver, profile, settings, document, tabId, source, statement);
    }

    private async Task RunCommandCoreAsync(AiCommandSpec spec, CancellationToken ct)
    {
        if (await ResolveStartAsync(CommandOtherDocumentText, ct).ConfigureAwait(true) is not { } scope)
        {
            return;
        }

        var (editor, driver, profile, settings, document, tabId, source, statement) = scope;
        var localAi = AiConversationTarget.Choose(settings, spec.Tier, AiTierRouting.EstimateTokens(statement?.Text) + AiTierRouting.PromptOverheadTokens).LocalAi; // 흐름과 같은 대상(등급·크기 올림)으로 가림을 미리 읽는다
        var context = new AiContext(profile.Name, profile.Environment, AiAccessPolicy.Effective(profile), tabId, statement?.Text, LocalAi: localAi);
        if (context.AccessLevel == AiAccessLevel.Off)
        {
            await ReportFailureAsync(AiTuningFlow.CommandAccessOffText).ConfigureAwait(true);
            return;
        }

        var env = new AiCommandStartEnv(
            services, editor, profile, context, source, statement, document?.TabId, AiAccessPolicy.MaskLiterals(profile, settings.MaskLiterals, localAi));
        var preparation = await spec.PrepareAsync(env, ct).ConfigureAwait(true);
        if (preparation.Target is not { } target)
        {
            await ReportFailureAsync(preparation.RefusalText ?? CommandStartFailedText).ConfigureAwait(true);
            return;
        }

        AgentBridgeStartup.Start(services); // 시작 작업이 이미 열었으면 아무 일도 없다
        if (await ShowChatAsync().ConfigureAwait(true) is not { } chat)
        {
            return;
        }

        // 명령은 바인드 값을 쓰지 않는다(문장을 실행하지 않고, 도구 범위는 빈 바인드 사전). 대화의 접속은 시작이 확정될 때만 바뀐다: 거부되면 앞 값으로 되돌린다.
        var flow = FlowFor(chat, editor, driver);
        var previous = _profile;
        var generation = flow.Generation;
        _profile = profile;
        try
        {
            await flow.StartCommandAsync(spec, target, context, ct).ConfigureAwait(true);
        }
        finally
        {
            if (flow.Generation == generation)
            {
                _profile = previous;
            }
        }
    }

    private async Task RunCoreAsync(CancellationToken ct)
    {
        if (await ResolveStartAsync(OtherDocumentText, ct).ConfigureAwait(true) is not { } scope)
        {
            return;
        }

        var (editor, driver, profile, settings, document, tabId, _, statement) = scope;

        // 기타 CLI 는 DB 도구가 없어 튜닝에 쓰지 않는다: 시작 창을 띄우기 전에 안내하고 닫는다(흐름의 시작도 같은 판단으로 한 번 더 막는다).
        if (AiTuningCustomCli.IsSelected(settings))
        {
            await ReportFailureAsync(AiTuningCustomCli.TuningText).ConfigureAwait(true);
            return;
        }

        var localAi = AiConversationTarget.From(settings).LocalAi;
        var context = new AiContext(profile.Name, profile.Environment, AiAccessPolicy.Effective(profile), tabId, statement?.Text, LocalAi: localAi);
        var expandedSql = document is not null && editor is AiSqlSourceEditor sources && sources.Owns(document.TabId); // MyBatis 문장 탭: 펼친 SQL 을 튜닝한다
        var info = BuildStartInfo(statement, context, settings, AiAccessPolicy.MaskLiterals(profile, settings.MaskLiterals, localAi), expandedSql);

        var owner = (services.GetService(typeof(ShellController)) as ShellController)?.MainWindow;
        var choice = owner is null ? null : await TuningStartDialog.ShowAsync(owner, new TuningStartViewModel(info)).ConfigureAwait(true);
        if (choice is null)
        {
            return;
        }

        AgentBridgeStartup.Start(services); // 시작 작업이 이미 열었으면 아무 일도 없다
        if (await ShowChatAsync().ConfigureAwait(true) is not { } chat)
        {
            return;
        }

        // 대화의 접속은 시작이 확정될 때만 바뀐다. 문장 없음·가림 불가로 거부된 시작이 프로필을 바꿔 두면 앞 대화의 이어 말하기가 새 접속으로 간다.
        // 바인드 값도 시작 탭에서 이때 한 번 담는다(이어 말하기 때 다른 탭의 값이 섞이지 않게). 시작이 거부되면 앞 대화의 값으로 되돌린다.
        var flow = FlowFor(chat, editor, driver);
        var previous = _profile;
        var generation = flow.Generation;
        _profile = profile;
        var active = SqlEditorHost.Current.Active;
        var previousTimeout = CaptureBenchmarkTimeout(choice.BenchmarkTimeoutSeconds);
        var previousBinds = document is not null && (editor as AiSqlSourceEditor)?.BindsOf(document.TabId) is { } sourceBinds
            ? _binds.Use(sourceBinds) // 맡는 곳의 값(MyBatis 면 지금 값으로 펼친 바인드): 매퍼 탭의 바인드 목록은 펼친 SQL 의 이름과 다를 수 있다
            : _binds.Capture(statement, document is not null && active?.TabId == document.TabId ? active.Binds : null);
        try
        {
            await flow.StartAsync(choice, context, ct).ConfigureAwait(true);
        }
        finally
        {
            if (flow.Generation == generation)
            {
                _profile = previous;
                _binds.Restore(previousBinds);
                _benchmarkTimeoutSeconds = previousTimeout; // 거부된 시작이 앞 대화의 제한 시간을 바꿔 두지 않게
            }
        }
    }

    /// <summary>시험용: 지금 일반 대화·튜닝이 도구 범위에 쓰는 접속.</summary>
    internal ConnectionProfile? ActiveProfile
    {
        get => _profile;
        set => _profile = value;
    }

    /// <summary>
    /// 일반 대화(시작 창이 없다)가 쓰는 제한 시간. 설정값이되, 0(제한 없음)은 경고를 보고 정한 값이 아니므로 30초로 닫는다. 설정을 못 읽어도 30초다.
    /// </summary>
    internal static int GeneralChatBenchmarkTimeout(int? configured) =>
        configured is { } seconds and > 0 ? AiSettings.NormalizeBenchmarkTimeout(seconds) : AiSettings.DefaultBenchmarkTimeoutSeconds;

    /// <summary>시작이 확정될 때 시작 창의 제한 시간(초)을 담고, 시작이 거부되면 되돌릴 앞 값을 돌려준다. 범위 밖 값은 30초가 된다.</summary>
    internal int CaptureBenchmarkTimeout(int seconds)
    {
        var previous = _benchmarkTimeoutSeconds;
        _benchmarkTimeoutSeconds = AiSettings.NormalizeBenchmarkTimeout(seconds);
        return previous;
    }

    /// <summary>시험용: 튜닝 시작 때 확정한 운영 벤치마크 제한 시간(초).</summary>
    internal int StartedBenchmarkTimeoutSeconds => _benchmarkTimeoutSeconds;

    /// <summary>시험용: 튜닝 시작 때 담은 바인드 값.</summary>
    internal TuningStartBinds StartedBinds => _binds;

    /// <summary>시험용: 세션 등록(앱의 에이전트 세션 출처 대신).</summary>
    internal Func<AgentSession, AgentSession>? SessionTracker { get; set; }

    /// <summary>시험용: 가려지지 않는 글을 보내기 전 확인(주 창의 확인 창 대신).</summary>
    internal Func<AiImageSendNotice, CancellationToken, Task<bool>>? ConfirmTextOverride { get; set; }

    /// <summary>시험용: 활성 문서가 SQL 작업 공간 문서인지 알려 주는 쪽(기본은 세션 라우터).</summary>
    internal Func<bool?>? SqlDocumentActiveProvider { get; set; }

    private bool? SqlDocumentActive() =>
        SqlDocumentActiveProvider is { } provided ? provided() : SessionRouter.Find(services)?.SqlDocumentActive;

    /// <summary>
    /// 도구 실행 범위. 일반 대화는 튜닝의 바인드 값(앞 튜닝의 시작 탭 값)을 싣지 않고 빈 사전을 쓴다. 등록할 곳이 없으면 null(도구 없이 보낸다).
    /// </summary>
    internal AgentSession? NewSessionFor(bool general, AiContext context, LiteralVault? vault)
    {
        var source = services.GetService(typeof(IAgentSessionSource)) as AppAgentSessionSource;
        // 일반 대화는 시작 창을 거치지 않으므로 설정의 기본값을 쓴다(앞 튜닝에서 이번 실행에만 바꾼 값이 섞이지 않게). 설정이 0 이어도 30초로 닫는다.
        return NewSession(source, general, context, vault, general ? new Dictionary<string, BindValue>() : _binds.Current,
            general ? GeneralChatBenchmarkTimeout(CurrentAiSettings()?.BenchmarkTimeoutSeconds) : _benchmarkTimeoutSeconds);
    }

    /// <summary>시험용: 이 대화 창 모델이 AI 에 이어져 있다.</summary>
    internal bool IsWired(AiChatViewModel chat) => ReferenceEquals(_wiredChat, chat);

    /// <summary>
    /// 대화 도구 창을 보이고 그 모델을 돌려준다. 창 모델은 처음 그릴 때 만들어지므로 한 번도 연 적 없으면 몇 차례 기다린다.
    /// 튜닝 밖의 흐름(AI 파티션 추천)도 같은 창을 이것으로 연다.
    /// </summary>
    internal async Task<AiChatViewModel?> ShowChatAsync()
    {
        if (ChatOverride is { } provided)
        {
            return await provided().ConfigureAwait(true);
        }

        (services.GetService(typeof(IShellUi)) as IShellUi)?.Docking.ShowTool("oranda.panel.aiChat");
        for (var i = 0; i < 5 && AiChatViewModel.Current is null; i++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }

        return AiChatViewModel.Current;
    }

    private Oranda.App.Features.Ai.Assistant.AppRequestRoute? _appRequests; // 처음 물을 때 만든다(명령 제목·설정 이름을 모은다)
    private bool _watchesNames;

    /// <summary>
    /// 위키를 켠 대화에서 이 글이 앱에 대한 부탁인가(<see cref="Oranda.App.Features.Ai.Assistant.AppRequestRoute"/>). 레지스트리는 켠 기능의 명령·도구 창만 주므로,
    /// 기능을 켜거나 꺼서 목록이 바뀌면 이름표를 버리고 다음에 물을 때 다시 만든다.
    /// </summary>
    internal bool IsAppRequest(string text)
    {
        if (!_watchesNames)
        {
            _watchesNames = true;
            if (services.GetService(typeof(ICommandRegistry)) is ICommandRegistry commands)
            {
                commands.CommandsChanged += (_, _) => _appRequests = null;
            }

            if (services.GetService(typeof(IToolPanelRegistry)) is IToolPanelRegistry panels)
            {
                panels.PanelsChanged += (_, _) => _appRequests = null;
            }
        }

        var route = _appRequests ??= Oranda.App.Features.Ai.Assistant.AppRequestNames.CreateRoute(services);
        return route.IsAppRequest(text);
    }

    private AiTuningFlow FlowFor(AiChatViewModel chat, IEditorContext editor, IAiDriver driver)
    {
        if (_flow is not null && ReferenceEquals(_flowChat, chat))
        {
            return _flow;
        }

        var source = services.GetService(typeof(IAgentSessionSource)) as AppAgentSessionSource;
        _flowChat = chat;
        EnsureChat(chat);
        var aiEditor = AiSqlSourceEditor.Wrap(services, editor); // 맡는 곳이 있는 탭(MyBatis)은 펼친 SQL 로 읽고, 그 탭의 글은 바꾸지 않는다

        _flow = new AiTuningFlow(
            aiEditor,
            driver,
            chat,
            (title, text, profile) => SqlEditorHost.Current.OpenTextTab(text, title, profile),
            (context, vault) => NewSessionFor(general: false, context, vault), // 시작 때 담은 값. 로컬 실행에만 쓴다(AI 로 보내지 않는다)
            RefreshContextAsync,
            services.GetService(typeof(ISqlLiteralMasker)) as ISqlLiteralMasker,
            context => _profile is not { } profile
                || AiAccessPolicy.MaskLiterals(context.Environment == ConnectionEnvironment.Production || profile.Environment == ConnectionEnvironment.Production, MaskLiteralsSetting(), context.LocalAi),
            aiEditor,
            (title, before, after) => SqlEditorHost.Current.Dialogs.ShowComparisonAsync(title, before, after, CancellationToken.None),
            ReadIndexesAsync,
            (edit, before, token) => SqlEditorHost.Current.Dialogs.PreviewEditTextAsync(edit.Description ?? "제안된 편집", before, edit.NewText, token),
            CurrentAiSettings,
            ConfirmImagesAsync,
            AuditImagesAsync,
            GeneralContextAsync,
            (context, vault) => NewSessionFor(general: true, context, vault), // 일반 대화는 바인드 값이 없다(앞 튜닝의 값이 섞이지 않게)
            ConfirmTextAsync,
            services.GetService(typeof(IAgentGate)) as IAgentGate, // 기타 CLI 명령의 문맥 미리 읽기(도구와 같은 관문)
            services.GetService(typeof(Oranda.Core.Ai.Wiki.IWikiAgentRunner)) as Oranda.Core.Ai.Wiki.IWikiAgentRunner, // 위키 칩이 켜졌을 때의 실행기(등록이 없으면 위키로 보내지 않는다)
            services.GetService(typeof(IWikiConsentGate)) as IWikiConsentGate, // 위키로 보내기 전의 확인
            new HostWikiSqlTabs(services), // 위키 답의 SQL 을 새 탭으로 열고(물었으면) 「문장 실행」 과 같은 길로 실행한다
            new Oranda.App.Features.DataTransfer.ChatResultExport(services), // 「엑셀로 저장해줘」 → 형식·대상을 골라 둔 내보내기 창
            assistantCards: services.GetService(typeof(Oranda.App.Features.Ai.Assistant.AssistantCardHost)) as Oranda.App.Features.Ai.Assistant.AssistantCardHost, // 앱 도구의 확인 카드가 이 대화로 온다
            isAppRequest: IsAppRequest, // 위키를 켠 대화의 앱 요청
            shownConnection: () => services.GetService(typeof(IEventBus)) is IEventBus bus ? ExecutionState.For(bus).ShownProfile?.Id : null); // 묶이지 않은 탭이 실행될 접속(GeneralContextAsync 와 같은 값)
        _flow.Attach(followUps: false); // 이어 말하기는 EnsureChat 이 먼저 받아 넘긴다(사용할 수 없는 원인을 확인하려고)
        return _flow;
    }

    private AgentSession? NewSession(AppAgentSessionSource? source, bool general, AiContext context, LiteralVault? vault, IReadOnlyDictionary<string, BindValue> binds, int benchmarkTimeoutSeconds) =>
        _profile is { } profile && (SessionTracker is not null || source is not null)
            ? (SessionTracker ?? source!.Track)(new AgentSession(new AgentRunScope(Guid.NewGuid().ToString("N"), profile, context)
            {
                Literals = vault,
                MaskLiteralsRequired = AiAccessPolicy.MaskLiterals(profile, MaskLiteralsSetting(), context.LocalAi), // 사전이 없어도 게이트가 SQL 도구를 닫게 한다
                Binds = binds,
                BenchmarkTimeoutSeconds = benchmarkTimeoutSeconds,
                Assistant = general, // 앱 도구(찾기·도움말·메뉴 실행·설정)는 일반 대화에만 연다. 튜닝·AI 명령은 끈 채다
            }))
            : null;

    /// <summary>지금 설정의 <c>ai</c> 섹션(설정 서비스가 없으면 null).</summary>
    private AiSettings? CurrentAiSettings() => (services.GetService(typeof(SettingsService)) as SettingsService)?.Current.Ai;

    /// <summary>
    /// AI 인덱스 후보를 대조할 기존 인덱스 열 구성(TN-09). 대화의 접속으로 AI 조회용 세션을 빌려 읽고,
    /// 접속·서비스가 없거나 못 읽으면 null(대조를 건너뛴다). 소유자를 모르면 접속 사용자.
    /// </summary>
    private async Task<IReadOnlyList<IndexColumnsRow>?> ReadIndexesAsync(string owner, string table, CancellationToken ct)
    {
        if (_profile is not { } profile
            || services.GetService(typeof(IAgentSessionSource)) is not AppAgentSessionSource source
            || services.GetService(typeof(ITuningService)) is not ITuningService tuning)
        {
            return null;
        }

        using var session = new AgentSession(new AgentRunScope(Guid.NewGuid().ToString("N"), profile, new AiContext(profile.Name, profile.Environment, AiAccessPolicy.Effective(profile))));
        var db = await source.AcquireDbSessionAsync(session, ct).ConfigureAwait(true);
        var effectiveOwner = owner.Length > 0 ? owner : profile.User?.ToUpperInvariant() ?? string.Empty;
        return await tuning.GetIndexColumnsAsync(db, effectiveOwner, table, ct).ConfigureAwait(true);
    }

    /// <summary>설정의 리터럴 가림 값(운영 접속과 「로컬 AI」 는 이 값과 관계없이 정해진다: <see cref="AiAccessPolicy.MaskLiterals(bool, bool, bool)"/>).</summary>
    private bool MaskLiteralsSetting() =>
        (services.GetService(typeof(SettingsService)) as SettingsService)?.Current.Ai.MaskLiterals ?? false;
}

