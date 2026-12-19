using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Localization;
using Oranda.App.Shell;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Core.Features;
using Oranda.Core.History;
using Oranda.Core.Sessions;
using Oranda.Language.Errors;

namespace Oranda.App.Features.Execution;

/// <summary>작업 세션의 실행 상태(상태 표시줄 2번 구간).</summary>
public enum SessionRunState
{
    NoSession,
    Idle,
    Running,
    Cancelling,
    Broken,
}

/// <summary>
/// 실행 화면이 보여 주는 세션 상태(ui-shell.md 1.2 의 2·3·4·6번 구간 + 문맥 키 <c>sessionBusy</c>·<c>txnPending</c>·
/// <c>readOnlySession</c>·<c>hasExecError</c>·<c>dedicatedSession</c>). 이벤트 버스(<c>SessionOpened</c> 등)만 보고 갱신한다 — 그래서 상태 표시줄 구간은
/// 시작 때 Oracle·Language 어셈블리를 만지지 않는다. 이벤트 버스마다 하나(<see cref="For"/>).
/// <para>
/// 세션마다 상태를 따로 둔다: 열린 작업 세션(접속, CONN-06)마다 하나(<c>SessionOpened</c> 로 생긴다), 전용 세션 SQL 탭(D-017)마다 하나
/// (<see cref="AddDedicated"/>). 매개변수 없는 멤버(<see cref="RunState"/>·<see cref="TxnPending"/>·<see cref="BeginRun()"/> 등)는
/// 「지금 접속」 작업 세션(<see cref="UsePrimary"/>)의 상태이고, 세션 ID 를 받는 멤버는 그 세션의 상태다.
/// 상태 표시줄·문맥 키는 활성 문서의 세션(<see cref="Focus"/>)을 보여 준다(<c>Shown*</c> 멤버).
/// </para>
/// </summary>
public sealed partial class ExecutionState : ObservableObject
{
    private static readonly ConditionalWeakTable<IEventBus, ExecutionState> PerBus = [];
    private static readonly Lock Gate = new();

    private static readonly string[] PrimaryProperties =
    [
        nameof(SessionId), nameof(Profile), nameof(RunState), nameof(Busy), nameof(HasSession), nameof(ReadOnly),
        nameof(TxnPending), nameof(TransactionText), nameof(SessionText), nameof(LastRunText), nameof(Elapsed),
    ];

    private readonly Dictionary<Guid, Track> _tracks = [];
    private readonly HashSet<Guid> _released = []; // 닫은 세션(세션 ID 는 다시 쓰이지 않는다)
    private readonly Track _none = new(null, dedicated: false) { Run = SessionRunState.NoSession }; // 지금 접속이 없을 때
    private Guid? _sessionId;
    private Guid? _focus;
    private bool _focusNone;
    private Track? _pending; // 첫 실행 때 자기 세션을 열 워크스페이스(TSK-14-01): 아직 세션이 없어 남의 실행에 막히지 않는다
    private bool _autoCommit;
    private bool _hasExecError;
    private DbError? _lastError;
    private SqlStatement? _lastErrorStatement;
    private Guid? _lastErrorTab;
    private Guid? _lastErrorProfile;
    private ScriptErrorMode _errorMode = ScriptErrorMode.Ask;
    private bool _dbmsOutputEnabled = true;
    private bool _blankLineDelimiter;
    private DispatcherTimer? _timer;
    private ContextKeyService? _keys;
    private IFeatureGate? _features;

    /// <summary>세션별 실행 순번(실제 계획이 「세션의 직전 문장」 이 누구 것인지 아는 데 쓴다). 첫 실행 전에 이미 듣고 있다.</summary>
    public SessionRunLog RunLog { get; }

    public ExecutionState(IEventBus? bus = null)
    {
        RunLog = new SessionRunLog(bus);
        if (bus is null)
        {
            return;
        }

        bus.Subscribe<SessionOpened>(this, e => Post(() => OnOpened(e)));
        bus.Subscribe<SessionClosed>(this, e => Post(() => OnClosed(e)));
        bus.Subscribe<SessionBroken>(this, e => Post(() => OnBroken(e)));
        bus.Subscribe<TransactionStateChanged>(this, e => Post(() => OnTransaction(e)));
        bus.Subscribe<StatementExecuted>(this, e => Post(() => OnExecuted(e)));
    }

    /// <summary>이 이벤트 버스의 상태. 버스가 없으면(시험) 버스 없는 공용 상태.</summary>
    public static ExecutionState For(IEventBus? bus)
    {
        lock (Gate)
        {
            if (bus is null)
            {
                return Fallback ??= new ExecutionState();
            }

            if (!PerBus.TryGetValue(bus, out var state))
            {
                state = new ExecutionState(bus);
                PerBus.Add(bus, state);
            }

            return state;
        }
    }

    private static ExecutionState? Fallback { get; set; }

    /// <summary>지금 접속 작업 세션의 상태. 없으면 「세션 없음」 상태(그래도 실행 시작·끝은 받는다).</summary>
    private Track P => _sessionId is { } id && _tracks.TryGetValue(id, out var t) ? t : _none;

    /// <summary>지금 접속 작업 세션 ID.</summary>
    public Guid? SessionId => _sessionId;

    public ConnectionProfile? Profile => P.Profile;

    public SessionRunState RunState => P.Run;

    public bool HasSession => RunState != SessionRunState.NoSession;

    /// <summary>지금 접속이 실행 중이거나 취소 중. 문맥 키 <c>sessionBusy</c> 는 <see cref="ShownBusy"/>.</summary>
    public bool Busy => P.Busy;

    public bool ReadOnly => P.Profile?.ReadOnly ?? false;

    public bool TxnPending => P.TxnPending;

    /// <summary>자동 커밋(화면 수준: 켜면 성공한 변경 문장 뒤에 바로 커밋한다). 모든 접속·전용 세션 탭에 같이 적용한다.</summary>
    public bool AutoCommit
    {
        get => _autoCommit;
        set
        {
            if (SetProperty(ref _autoCommit, value))
            {
                OnPropertyChanged(nameof(TransactionText));
                RaiseShown();
            }
        }
    }

    public string LastRunText => P.LastRunText;

    public bool HasExecError
    {
        get => _hasExecError;
        private set
        {
            if (SetProperty(ref _hasExecError, value))
            {
                SyncKeys();
            }
        }
    }

    public DbError? LastError => _lastError;

    public SqlStatement? LastErrorStatement => _lastErrorStatement;

    /// <summary>마지막 오류가 난 편집기 탭(오류 문장으로 이동).</summary>
    public Guid? LastErrorTab => _lastErrorTab;

    /// <summary>마지막 오류가 난 문장을 실제로 실행한 세션의 접속 프로필 id. 모르면 null(AI 「오류 고치기」 는 모르면 보내지 않는다).</summary>
    public Guid? LastErrorProfile => _lastErrorProfile;

    public ScriptErrorMode ErrorMode
    {
        get => _errorMode;
        set => SetProperty(ref _errorMode, value);
    }

    /// <summary>DBMS_OUTPUT 창에 줄을 모을지(<c>oranda.exec.toggleDbmsOutput</c>).</summary>
    public bool DbmsOutputEnabled
    {
        get => _dbmsOutputEnabled;
        set => SetProperty(ref _dbmsOutputEnabled, value);
    }

    /// <summary>빈 줄로 문장을 나눌지(<c>oranda.exec.toggleBlankLineDelimiter</c>).</summary>
    public bool BlankLineDelimiter
    {
        get => _blankLineDelimiter;
        set => SetProperty(ref _blankLineDelimiter, value);
    }

    public TimeSpan Elapsed => P.Elapsed;

    /// <summary>지금 접속의 상태 글. 상태 표시줄 2번 구간은 <see cref="ShownSessionText"/>.</summary>
    public string SessionText => DescribeSession(P.Run, P.Elapsed);

    /// <summary>지금 접속의 트랜잭션 글. 상태 표시줄 3번 구간은 <see cref="ShownTransactionText"/>.</summary>
    public string TransactionText => DescribeTransaction(HasSession, P.TxnPending);

    /// <summary>미커밋 트랜잭션이 있는 작업 세션(접속) ID. 앱 종료 확인이 접속마다 묻는다.</summary>
    public IReadOnlyList<Guid> PendingWorkSessions => [.. _tracks.Where(kv => !kv.Value.Dedicated && kv.Value.TxnPending).Select(kv => kv.Key)];

    /// <summary>
    /// 조회 전용 Role 을 읽을 기능 게이트(TSK-07-05). 게이트 <see cref="IFeatureGate.Changed"/> 는 아무 스레드에서나 오므로 UI 스레드로 옮겨
    /// <c>readOnlySession</c> 키를 다시 맞춘다. null 이거나 같은 게이트면 그대로(게이트를 떼지 않는다).
    /// </summary>
    public void UseFeatures(IFeatureGate? features)
    {
        if (features is null || ReferenceEquals(_features, features))
        {
            return;
        }

        if (_features is { } old)
        {
            old.Changed -= OnFeaturesChanged;
        }

        _features = features;
        features.Changed += OnFeaturesChanged;
        RaiseFeatures(); // 처음 맞춤은 부른 자리에서(UseKeys 와 같다)
    }

    /// <summary>문맥 키를 이 값들로 맞출 대상(셸의 <see cref="ContextKeyService"/>).</summary>
    public void UseKeys(ContextKeyService? keys)
    {
        if (keys is null || ReferenceEquals(_keys, keys))
        {
            return;
        }

        _keys = keys;
        SyncKeys();
    }

    public static string FormatElapsed(TimeSpan t) =>
        t.TotalHours >= 1
            ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : t.ToString(@"mm\:ss", CultureInfo.InvariantCulture);

    private static string DescribeSession(SessionRunState state, TimeSpan elapsed) => state switch
    {
        SessionRunState.Idle => UiText.Get("Execution.status.connected", "연결됨"),
        SessionRunState.Running => UiText.Format("Execution.status.running", "실행 중 {0}", FormatElapsed(elapsed)),
        SessionRunState.Cancelling => UiText.Get("Execution.status.cancelling", "취소 중"),
        SessionRunState.Broken => UiText.Get("Execution.status.broken", "끊김"),
        _ => string.Empty,
    };

    private string DescribeTransaction(bool hasSession, bool pending) => !hasSession
        ? string.Empty
        : pending ? UiText.Get("Execution.status.uncommitted", "미커밋")
        : _autoCommit ? UiText.Get("Execution.status.autoCommit", "자동 커밋")
        : string.Empty;

    // ---- 지금 접속(매개변수 없는 멤버) -------------------------------------------------------------

    /// <summary>
    /// 실행을 시작했다. 경과 시간을 세기 시작한다. 지금 접속의 상태다 — 실제로 쓴 세션을 아는 쪽은 <see cref="BeginRun(Guid, object?)"/> 를 쓴다
    /// (지금 접속은 실행 중에 바뀔 수 있다, TSK-14-08).
    /// </summary>
    public void BeginRun() => Begin(P, null);

    public void MarkCancelling() => Cancelling(P);

    public void EndRun() => End(P);

    /// <param name="profileId">
    /// 그 문장을 실제로 실행한 세션의 접속 프로필 id. 실행을 시작할 때 잡은 세션에서 가져온다(호출 시점의 탭 접속이나 「지금 접속」 이 아니다:
    /// 실행 중에 탭 접속이 바뀔 수 있다). 필수 — 모르면 <see cref="Guid.Empty"/> 이고 null 로 저장된다.
    /// </param>
    public void SetError(SqlStatement stmt, DbError? error, Guid? tab, Guid profileId)
    {
        _lastError = error;
        _lastErrorStatement = stmt;
        _lastErrorTab = tab;
        _lastErrorProfile = profileId == Guid.Empty ? null : profileId;
        HasExecError = true;
    }

    /// <summary>커밋·롤백 뒤처럼 컨트롤러가 알고 있는 트랜잭션 상태를 반영한다.</summary>
    public void ApplyTransaction(bool pending) => SetTxn(P, pending);

    public void ClearError()
    {
        _lastError = null;
        _lastErrorStatement = null;
        _lastErrorTab = null;
        _lastErrorProfile = null;
        HasExecError = false;
    }

    /// <summary>끝 시각을 지금으로 보고 경과 시간을 갱신한다(시험이 시계를 쓰지 않고 부른다).</summary>
    public void Tick()
    {
        var now = DateTime.UtcNow;
        foreach (var t in _tracks.Values.Append(_none).Where(t => t.Busy))
        {
            t.Elapsed = now - t.StartedUtc;
        }

        RaiseAll();
    }

    /// <summary>
    /// 매개변수 없는 멤버가 가리킬 「지금 접속」 작업 세션을 바꾼다(접속 콤보·탭 전환). 열린 작업 세션이 아니면 무시한다. null = 지금 접속 없음.
    /// </summary>
    public void UsePrimary(Guid? workSessionId)
    {
        if (workSessionId is { } id && (!_tracks.TryGetValue(id, out var t) || t.Dedicated))
        {
            return;
        }

        if (_sessionId == workSessionId)
        {
            return;
        }

        _sessionId = workSessionId;
        RaiseAll();
    }

    // ---- 내부 ------------------------------------------------------------------------------

    /// <summary>지금 접속 값과 보이는 세션 값이 바뀌었을 수 있다: 모두 알린다.</summary>
    private void RaiseAll()
    {
        foreach (var name in PrimaryProperties)
        {
            OnPropertyChanged(name);
        }

        RaiseShown();
    }

    /// <summary>보이는 세션 값(<c>Shown*</c>)이 바뀌었을 수 있다: 알리고 문맥 키를 맞춘다.</summary>
    private void RaiseShown()
    {
        OnPropertyChanged(nameof(ShownSessionText));
        OnPropertyChanged(nameof(ShownTransactionText));
        OnPropertyChanged(nameof(ShownTxnPending));
        SyncKeys();
    }

    private void SyncKeys()
    {
        if (_keys is not { } keys)
        {
            return;
        }

        keys.Set("sessionBusy", ShownBusy);
        keys.Set("sessionBusyElsewhere", ShownBusyElsewhere);
        keys.Set("txnPending", ShownTxnPending);
        keys.Set("readOnlySession", ReadOnlySessionKey);
        keys.Set("hasExecError", _hasExecError);
        keys.Set("dedicatedSession", Shown is { Dedicated: true, Run: not SessionRunState.Broken });
        keys.Set("tabConnectionMissing", _focusNone); // 접속 안 됨 탭도 실행을 눌러 「다시 접속」 을 고를 수 있게(CONN-06)
    }

    private void OnFeaturesChanged(object? sender, EventArgs e) => Post(RaiseFeatures);

    private void RaiseFeatures()
    {
        OnPropertyChanged(nameof(ReadOnlyRole));
        OnPropertyChanged(nameof(ReadOnlySessionKey));
        SyncKeys();
    }

    private void StartTimer()
    {
        if (_timer is not null || Application.Current is null)
        {
            return;
        }

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Tick());
        _timer.Start();
    }

    /// <summary>실행 중인 세션이 하나도 없으면 경과 시간 타이머를 멈춘다.</summary>
    private void StopTimerIfIdle()
    {
        if (_none.Busy || _tracks.Values.Any(t => t.Busy))
        {
            return;
        }

        _timer?.Stop();
        _timer = null;
    }

    /// <summary>버스 이벤트는 어느 스레드에서든 온다. 앱이 떠 있으면 UI 스레드로 옮긴다.</summary>
    private static void Post(Action action) => Oranda.App.Shell.UiThread.PostIfAppRunning(action);
}
