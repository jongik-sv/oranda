using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.ExecutionPlan;
using Oranda.App.Features.SessionMonitor;
using Oranda.App.Shell;
using Oranda.App.Shell.Features;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Language.Errors;
using Oranda.Core.History;
using Oranda.Core.Monitoring;
using Oranda.Core.Monitoring.Providers;
using Oranda.Core.Plans;
using Oranda.Core.Sessions;
using Oranda.Core.Settings;
using Oranda.Core.Shell;

namespace Oranda.App.Features.LockMonitor;

/// <summary>
/// <c>oranda.panel.lockMonitor</c> — 대기 트리·보유자 영향 순위·DDL 잠금, 잠금 목록, 고른 세션의 SQL·잠긴 행·바인드·원인 힌트,
/// 세션 종료·연결 끊기, 세션 모니터로 이동, 복사·CSV (TSK-05-03, PRD 10장 LK-01~09).
/// <para>
/// 세션 모니터와 같은 모니터 전용 세션(<see cref="SessionPurpose.Monitor"/>)·<see cref="MonitorAccessState"/> 를 쓴다. 서버 호출은 한 번에 하나.
/// gv$sql(전문)·잠긴 행·바인드는 그 탭을 볼 때만 읽는다(LK-03). 방치 트랜잭션·데드락 기록은 TSK-05-04 가 <see cref="IdleTransactionsContent"/>·
/// <see cref="DeadlocksContent"/> 를 채운다.
/// </para>
/// </summary>
[OrandaToolPanel(LockMonitorCommands.PanelId, ToolPanelKind.Document, DockLocation.Document)]
public sealed partial class LockMonitorViewModel : ToolPanelViewModelBase, IDisposable
{
    public const int MinRefreshSeconds = 2;
    public const int MaxRefreshSeconds = 60;

    /// <summary>위쪽 탭 차례.</summary>
    public const int TreeTab = 0, RankTab = 1, IdleTab = 2, DdlTab = 3, DeadlockTab = 4;

    /// <summary>오른쪽 상세 탭 차례.</summary>
    public const int SqlTab = 0, RowTab = 1, BindTab = 2, HintTab = 3;

    /// <summary>잠긴 행 값을 못 읽었을 때 조회가 돌려주는 열 이름.</summary>
    public const string LockedRowErrorColumn = "오류";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IServiceProvider? _services;
    private readonly HashSet<SessionKey> _collapsed = [];
    private readonly LockThresholdTracker _tracker = new();
    private IMonitorService? _monitor;
    private CancellationTokenSource? _autoLoop;
    private CancellationTokenSource? _firstRead;
    private ISession? _session;
    private LockSnapshot? _snapshot;
    private Dictionary<SessionKey, LockSessionFacts> _facts = [];
    private List<LockTreeItem> _allTree = [];
    private (SessionKey? Key, int Tab)? _detailLoaded;
    private bool _ddlLoaded;
    private bool _idleLoaded;
    private bool _deadlocksLoaded;
    private bool _applyingSettings;
    private bool _thresholdPublished;
    private string _mainStatus = string.Empty;
    private LockHistoryBuffer? _history;
    private LockAlert? _pendingAlert;
    private CancellationTokenSource? _alertTimer;
    private bool _autoStarted;
    private bool _disposed;

    [ObservableProperty]
    private int _minWaitSeconds;

    [ObservableProperty]
    private string? _usernameFilter;

    [ObservableProperty]
    private string? _schemaFilter;

    [ObservableProperty]
    private int _selectedInstanceIndex;

    [ObservableProperty]
    private bool _waitingOnly = true;

    [ObservableProperty]
    private int _refreshSeconds = 5;

    [ObservableProperty]
    private bool _autoRefresh;

    [ObservableProperty]
    private int _nextRefreshIn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoConnection), nameof(ShowLoading), nameof(ShowEmpty), nameof(ShowDenied), nameof(ShowData))]
    private LockViewState _state = LockViewState.NoConnection;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanKill))]
    private bool _isOpen;

    /// <summary>읽는 중(진행 막대). 다시 읽기 때는 본문을 그대로 둔다.</summary>
    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorText;

    /// <summary>모니터 세션이 끊긴 오류면 true(「다시 접속」).</summary>
    [ObservableProperty]
    private bool _errorIsDisconnect;

    /// <summary>오류 뒤 마지막 자료를 흐리게 보이는 중.</summary>
    [ObservableProperty]
    private bool _isStale;

    [ObservableProperty]
    private int _topTabIndex;

    [ObservableProperty]
    private int _detailTabIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(CanKill), nameof(SelectedTreeItem))]
    private SessionKey? _selectedKey;

    [ObservableProperty]
    private string _statusText = "Lock 모니터: 열면 지금 접속(또는 고른 접속)으로 모니터 전용 세션을 엽니다.";

    [ObservableProperty]
    private string _statusRight = string.Empty;

    [ObservableProperty]
    private string _treeCountText = string.Empty;

    [ObservableProperty]
    private string _lockCaption = string.Empty;

    [ObservableProperty]
    private string _emptyHint = string.Empty;

    [ObservableProperty]
    private bool _hasFilters;

    // ---- SQL 탭 ----
    [ObservableProperty]
    private string _holderCaption = string.Empty;

    [ObservableProperty]
    private string? _holderSql;

    [ObservableProperty]
    private bool _holderHasNoCurrentSql;

    [ObservableProperty]
    private string _waiterCaption = string.Empty;

    [ObservableProperty]
    private string? _waiterSql;

    [ObservableProperty]
    private string _sqlMessage = "세션을 고르면 보유자·대기자 SQL 이 여기에 보입니다.";

    // ---- 잠긴 행 탭 ----
    [ObservableProperty]
    private string? _lockedRowId;

    [ObservableProperty]
    private string _lockedRowCaption = string.Empty;

    [ObservableProperty]
    private string _lockedRowMessage = "대기 세션을 고르면 기다리는 행이 여기에 보입니다.";

    [ObservableProperty]
    private IReadOnlyList<IReadOnlyList<object?>> _lockedRowCells = [];

    [ObservableProperty]
    private string? _lockedRowSelect;

    // ---- 바인드 탭 ----
    [ObservableProperty]
    private string _bindCaption = string.Empty;

    [ObservableProperty]
    private string _bindMessage = "대기 세션을 고르면 그 SQL 의 캡처된 바인드가 여기에 보입니다.";

    [ObservableProperty]
    private IReadOnlyList<IReadOnlyList<object?>> _bindCells = [];

    // ---- DDL 잠금 탭 ----
    [ObservableProperty]
    private string? _ddlNotice;

    [ObservableProperty]
    private string? _ddlGrantSql;

    [ObservableProperty]
    private string _ddlSummary = "dba_ddl_locks · 이 탭을 볼 때 읽습니다";

    [ObservableProperty]
    private string _hintCountText = string.Empty;

    /// <summary>대기 그래프 순환 띠 글(「1·0388 → 2·1903 → 1·0388. Oracle 이 …」). null 이면 숨김.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCycle))]
    private string? _cycleText;

    // ---- 이력 띠(LK-10) ----
    [ObservableProperty]
    private bool _showHistoryStrip = true;

    [ObservableProperty]
    private IReadOnlyList<LockHistoryPoint> _historyPoints = [];

    [ObservableProperty]
    private string _historyLabel = "최근 30 분";

    [ObservableProperty]
    private string _historyWaitersText = "0 명";

    [ObservableProperty]
    private string _historyPeakText = string.Empty;

    [ObservableProperty]
    private string _historyMaxWaitText = "0 초";

    [ObservableProperty]
    private bool _historyOverThreshold;

    [ObservableProperty]
    private string _historyThresholdText = string.Empty;

    // ---- 알림 설정(LK-10·11, settings monitor.lockAlert) ----
    [ObservableProperty]
    private bool _alertEnabled = true;

    [ObservableProperty]
    private int _alertWaitSeconds = 120;

    [ObservableProperty]
    private int _alertWaiters = 5;

    [ObservableProperty]
    private bool _saveSnapshot = true;

    [ObservableProperty]
    private bool _notifyWhenHidden = true;

    [ObservableProperty]
    private int _historyMinutes = 30;

    [ObservableProperty]
    private bool _saveHistoryFile;

    /// <summary>창 오른쪽 아래 알림(8 초 뒤 사라짐). null 이면 숨김.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveAlert), nameof(ActiveAlertMessage), nameof(HasAlertSnapshot))]
    private LockAlert? _activeAlert;

    public LockMonitorViewModel()
    {
    }

    public LockMonitorViewModel(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        RefreshSeconds = (services.GetService(typeof(Oranda.App.Shell.Settings.SettingsService)) as Oranda.App.Shell.Settings.SettingsService)?.Current.Monitor.RefreshSeconds ?? RefreshSeconds; // 설정 「모니터」 의 새로 고침 간격으로 시작한다
        Keys = services.GetService(typeof(ContextKeyService)) as ContextKeyService;
        UseAi(new Oranda.App.Features.Ai.InPlace.AiInPlaceHost(services)); // 「AI 풀이」 띠(설계 §3.2)
    }

    /// <summary>시험용: 모니터 서비스와 세션 여는 방법을 직접 준다.</summary>
    public LockMonitorViewModel(IMonitorService monitor, Func<CancellationToken, Task<ISession?>> openSession, ContextKeyService? keys = null)
    {
        _monitor = monitor;
        OpenSession = openSession;
        Keys = keys;
    }

    /// <summary>펼친 대기 트리(접힌 가지는 빠진다).</summary>
    public ObservableCollection<LockTreeItem> TreeRows { get; } = [];

    public ObservableCollection<LockItem> Locks { get; } = [];

    public ObservableCollection<ImpactItem> Impacts { get; } = [];

    public ObservableCollection<DdlLockItem> DdlLocks { get; } = [];

    public ObservableCollection<LockHint> Hints { get; } = [];

    /// <summary>인스턴스 거르기 고르기(0 = 전체).</summary>
    public ObservableCollection<string> InstanceChoices { get; } = ["인스턴스: 전체"];

    public MonitorAccessState Access { get; } = new();

    public ContextKeyService? Keys { get; set; }

    public Func<CancellationToken, Task<ISession?>>? OpenSession { get; set; }

    public Func<CancellationToken, Task<ISession?>>? ChooseSession { get; set; }

    public Action<ConnectionProfile>? Remember { get; set; }

    public TimeSpan? CloseTimeout { get; set; }

    /// <summary>세션 종료·연결 끊기 확인 창. 없으면 진행하지 않는다(안전 쪽).</summary>
    public Func<LockKillRequest, Task<bool>>? ConfirmKill { get; set; }

    /// <summary>연결 끊기를 보낼 실행 엔진. 없으면 서비스에서 꺼낸다.</summary>
    public IExecutionService? Execution { get; set; }

    /// <summary>「세션 모니터로」: 세션 모니터를 열고 그 세션을 고른다.</summary>
    public Func<SessionKey, Task>? GoToSessionMonitor { get; set; }

    /// <summary>「실제 계획」: 계획 창에 커서 계획을 보인다(모니터 세션으로, 이 창의 차례 안에서).</summary>
    public Func<ISession, CursorRef, CancellationToken, Task>? ShowPlan { get; set; }

    /// <summary>「편집기로 열기」: 새 SQL 탭에 글을 넣는다(실행하지 않는다).</summary>
    public Action<string>? OpenEditor { get; set; }

    /// <summary>「접속 관리자 열기」.</summary>
    public Func<Task>? OpenConnectionManager { get; set; }

    /// <summary>첫 읽기가 끝나면 자동 새로 고침을 켤지(시안 기본 켬). 시험은 끈다.</summary>
    public bool StartAutoRefresh { get; set; } = true;

    public Action<Action> PostToUi { get; set; } = UiThread.Post;

    public ISession? MonitorSession => _session;

    public bool ShowNoConnection => State == LockViewState.NoConnection;

    public bool ShowLoading => State == LockViewState.Loading;

    public bool ShowEmpty => State == LockViewState.Empty;

    public bool ShowDenied => State == LockViewState.Denied;

    public bool ShowData => State == LockViewState.Data;

    public bool HasError => ErrorText is not null;

    public bool HasSelection => SelectedKey is not null && IsOpen;

    /// <summary>종료·연결 끊기 단추: 고른 세션이 있고 모니터 계정이 ALTER SYSTEM 을 쓸 수 있을 때.</summary>
    public bool CanKill => HasSelection && _session?.Server.Capabilities.CanKillSession == true;

    public bool HasHolderSql => HolderSql is not null;

    public bool HasWaiterSql => WaiterSql is not null;

    public bool HasLockedRow => LockedRowId is not null;

    public bool HasBinds => BindCells.Count > 0;

    public bool HasDdlLocks => DdlLocks.Count > 0;

    public bool DdlDenied => DdlNotice is not null;

    /// <summary>이력 점이 둘보다 적어 그래프 대신 안내를 보인다.</summary>
    public bool HistorySparse => HistoryPoints.Count < 2;

    /// <summary>이력 그래프 기준선(알림을 끄면 0 = 선 없음).</summary>
    public long ChartThreshold => AlertEnabled ? AlertWaitSeconds : 0;

    public bool HasIdleCallout => IdleCallout is not null;

    public bool HasCycle => CycleText is not null;

    public bool HasActiveAlert => ActiveAlert is not null;

    public string ActiveAlertMessage => ActiveAlert?.Message ?? string.Empty;

    public bool HasAlertSnapshot => ActiveAlert?.SnapshotPath is not null;

    /// <summary>찾은 순환들(순환 띠·시험용).</summary>
    public IReadOnlyList<IReadOnlyList<SessionKey>> Cycles { get; private set; } = [];

    /// <summary>이 접속의 이력(창을 닫아도 프로필마다 남는다). 접속 전에는 null.</summary>
    public LockHistoryBuffer? History => _history;

    /// <summary>임계치 판정 규칙(설정 값).</summary>
    public LockAlertRule AlertRule => new(AlertWaitSeconds, AlertWaiters);

    /// <summary>스냅샷·이력 파일 폴더(앱 데이터 폴더\lock-history). 없으면 파일을 쓰지 않는다.</summary>
    public string? HistoryFolder { get; set; }

    /// <summary>알림 설정이 바뀌면 부른다(설정 파일 저장). 시험은 비워 둔다.</summary>
    public Action<LockAlertSettings>? SaveSettings { get; set; }

    /// <summary>임계치 상태를 상태 줄 막음 칩(BlockerWatcher)에 알린다.</summary>
    public Action<LockThresholdChanged>? PublishThreshold { get; set; }

    /// <summary>「대기 트리 보기」: Lock 모니터 탭을 앞으로.</summary>
    public Func<Task>? BringToFront { get; set; }

    /// <summary>창 알림이 떠 있는 시간(시안 8 초).</summary>
    public TimeSpan AlertDuration { get; set; } = TimeSpan.FromSeconds(8);

    /// <summary>새 알림이 떴다(View 가 탭이 뒤에 있으면 창 오버레이로 띄운다).</summary>
    public event EventHandler<LockAlert>? AlertRaised;

    /// <summary>지금 화면에 있는 알림 설정 값.</summary>
    public LockAlertSettings CurrentAlertSettings => new()
    {
        Enabled = AlertEnabled,
        WaitSeconds = AlertWaitSeconds,
        Waiters = AlertWaiters,
        SaveSnapshot = SaveSnapshot,
        NotifyWhenHidden = NotifyWhenHidden,
        HistoryMinutes = HistoryMinutes,
        SaveHistoryFile = SaveHistoryFile,
    };

    /// <summary>고른 세션의 트리 줄(접혀 숨은 줄 포함). 트리에 없으면 null.</summary>
    public LockTreeItem? SelectedTreeItem => SelectedKey is { } k ? _allTree.FirstOrDefault(i => i.Key == k) : null;

    /// <summary>고른 세션 기준 (보유자, 대기자): 뿌리를 고르면 가장 오래 기다린 바로 아래 대기자, 대기자를 고르면 그 부모.</summary>
    public (LockTreeItem? Holder, LockTreeItem? Waiter) SelectedPair
    {
        get
        {
            if (SelectedTreeItem is not { } item)
            {
                return (null, null);
            }

            if (item.Parent is null)
            {
                var first = _allTree.Where(i => i.Parent == item).OrderByDescending(i => i.WaitSeconds).FirstOrDefault();
                return (item, first);
            }

            return (item.Parent, item);
        }
    }

    public LockFilter BuildFilter() => new()
    {
        MinWaitSeconds = Math.Max(0, MinWaitSeconds),
        Username = Blank(UsernameFilter),
        Schema = Blank(SchemaFilter),
        InstanceId = SelectedInstanceIndex > 0 && SelectedInstanceIndex < InstanceChoices.Count
            && int.TryParse(InstanceChoices[SelectedInstanceIndex].Split(' ')[^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var inst)
            ? inst : null,
        WaitingOrBlockingOnly = WaitingOnly,
    };

    /// <summary>Enter: 상세 탭을 앞으로(이미 SQL 이면 그대로) 내고 읽는다.</summary>
    public Task ShowDetailAsync(int tab, CancellationToken ct = default)
    {
        DetailTabIndex = tab;
        return LoadDetailAsync(ct);
    }

    private void UpdateKeys()
    {
        if (Keys is not { } keys)
        {
            return;
        }

        var open = _session is not null;
        keys.Set("lockMonitorOpen", open);
        keys.Set("lockSessionSelected", open && SelectedKey is not null);
        keys.Set("lockWaiterSelected", open && SelectedPair.Waiter is not null);
        keys.Set("lockCanKillSession", open && _session?.Server.Capabilities.CanKillSession == true);
        keys.Set("canQueryDdlLocks", open && DdlNotice is null);
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanKill));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopLoop();
        Interlocked.Exchange(ref _alertTimer, null)?.Cancel();
        ClearThreshold();
        if (Interlocked.Exchange(ref _session, null) is { } s)
        {
            _ = ConnectionService.CloseAsync(s, timeout: CloseTimeout);
        }

        UpdateKeys();
        _gate.Dispose();
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
