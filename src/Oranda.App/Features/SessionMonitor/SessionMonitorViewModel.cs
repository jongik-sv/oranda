using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Shell;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Core.History;
using Oranda.Core.Metadata;
using Oranda.Core.Monitoring;
using Oranda.Core.Monitoring.Providers;
using Oranda.Core.Sessions;
using Oranda.Core.Shell;

namespace Oranda.App.Features.SessionMonitor;

/// <summary>
/// <c>oranda.panel.sessionMonitor</c> — 세션 목록·필터·자동 새로 고침·델타, 블로킹 트리, 세션 상세, Kill·Disconnect, SQL 트레이스 (TSK-09-01, SESS-01~06).
/// <para>
/// 전용 모니터 세션(<see cref="SessionPurpose.Monitor"/>, CONN-07)에서만 조회한다. 세션은 <see cref="StartAsync"/> 가 열고 <see cref="StopAsync"/> 가 닫는다.
/// 모든 서버 호출은 한 번에 하나만(같은 연결) 보낸다. 서비스는 처음 쓸 때 꺼낸다(시작 경로에서 Oracle 어셈블리를 올리지 않는다, D-006).
/// </para>
/// </summary>
[OrandaToolPanel("oranda.panel.sessionMonitor", ToolPanelKind.Document, DockLocation.Document)]
public sealed partial class SessionMonitorViewModel : ToolPanelViewModelBase, IDisposable
{
    /// <summary>자동 새로 고침 간격 한계(초).</summary>
    public const int MinRefreshSeconds = 2;

    /// <inheritdoc cref="MinRefreshSeconds"/>
    public const int MaxRefreshSeconds = 60;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IServiceProvider? _services;
    private IMonitorService? _monitor;
    private CancellationTokenSource? _autoLoop;
    private ISession? _session;
    private SessionKey? _pendingSelect;
    private bool _disposed;

    [ObservableProperty]
    private string? _usernameFilter;

    [ObservableProperty]
    private string? _textFilter;

    [ObservableProperty]
    private bool _activeOnly;

    [ObservableProperty]
    private bool _includeBackground;

    [ObservableProperty]
    private int _refreshSeconds = 5;

    [ObservableProperty]
    private bool _autoRefresh;

    [ObservableProperty]
    private bool _deltaMode;

    [ObservableProperty]
    private bool _traceWaits = true;

    [ObservableProperty]
    private bool _traceBinds;

    [ObservableProperty]
    private SessionItem? _selectedSession;

    [ObservableProperty]
    private SessionDetail? _detail;

    [ObservableProperty]
    private string _detailText = string.Empty;

    [ObservableProperty]
    private string _statusText = "세션 모니터: 열면 접속 계정(또는 고른 접속)으로 전용 세션을 열어 조회합니다.";

    [ObservableProperty]
    private string? _tracePath;

    [ObservableProperty]
    private bool _isOpen;

    /// <summary>시험·디자이너용: 서비스 없이 만든다.</summary>
    public SessionMonitorViewModel()
    {
    }

    /// <summary>셸(DI)이 쓰는 생성자. 서비스는 처음 쓸 때 꺼낸다.</summary>
    public SessionMonitorViewModel(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        RefreshSeconds = (services.GetService(typeof(Oranda.App.Shell.Settings.SettingsService)) as Oranda.App.Shell.Settings.SettingsService)?.Current.Monitor.RefreshSeconds ?? RefreshSeconds; // 설정 「모니터」 의 새로 고침 간격으로 시작한다
        Keys = services.GetService(typeof(ContextKeyService)) as ContextKeyService;
        if (Keys is not null && services.GetService(typeof(IEventBus)) is IEventBus bus)
        {
            SessionMonitorCommands.AttachPrivilegeKeys(bus, Keys);
        }

        UseAi(new Oranda.App.Features.Ai.InPlace.AiInPlaceHost(services)); // 「대기 풀이」 띠(설계 §3.2)
    }

    /// <summary>시험용: 모니터 서비스와 세션 여는 방법을 직접 준다.</summary>
    public SessionMonitorViewModel(IMonitorService monitor, Func<CancellationToken, Task<ISession?>> openSession, ContextKeyService? keys = null)
    {
        _monitor = monitor;
        OpenSession = openSession;
        Keys = keys;
    }

    public ObservableCollection<SessionItem> Sessions { get; } = [];

    public ObservableCollection<BlockingItem> BlockingRoots { get; } = [];

    /// <summary>메뉴 활성 키(<c>monitorSessionOpen</c>·<c>monitorSessionSelected</c>·<c>canKillSession</c>·<c>canTraceSessions</c>)를 쓰는 곳. 없으면 쓰지 않는다.</summary>
    public ContextKeyService? Keys { get; set; }

    /// <summary>전용 모니터 세션을 여는 방법. 셸은 <see cref="SessionMonitorCommands.OpenMonitorSessionAsync"/> 를 넣는다.</summary>
    public Func<CancellationToken, Task<ISession?>>? OpenSession { get; set; }

    /// <summary>「다른 접속으로 열기…」: 프로필을 고르고(비밀번호 묻기 포함) 그 프로필로 모니터 전용 세션을 연다. 취소하면 null.</summary>
    public Func<CancellationToken, Task<ISession?>>? ChooseSession { get; set; }

    /// <summary>「다른 접속으로 열기」로 연 프로필을 다음에 열 때의 기본값으로 기억하는 방법. 없으면 기억하지 않는다.</summary>
    public Action<ConnectionProfile>? Remember { get; set; }

    /// <summary>세션 닫기를 기다리는 최대 시간. null 이면 기본(<c>TimedClose.Timeout</c>). 시험이 줄인다.</summary>
    public TimeSpan? CloseTimeout { get; set; }

    /// <summary>권한 없음 안내 띠와 「모니터 접속: …」 표시.</summary>
    public MonitorAccessState Access { get; } = new();

    /// <summary>Kill·Disconnect 확인 대화상자(대상 세션 정보 표시). 없으면 진행하지 않는다(안전 쪽).</summary>
    public Func<string, Task<bool>>? Confirm { get; set; }

    /// <summary>Disconnect 를 보낼 실행 엔진. 없으면 서비스에서 꺼낸다.</summary>
    public IExecutionService? Execution { get; set; }

    /// <summary>UI 스레드로 넘기는 방법. 시험은 바로 실행하도록 바꾼다.</summary>
    public Action<Action> PostToUi { get; set; } = UiThread.Post;

    /// <summary>지금 쓰는 모니터 세션. 열리지 않았으면 null.</summary>
    public ISession? MonitorSession => _session;

    public bool CanKill => _session?.Server.Capabilities.CanKillSession == true;

    public bool CanTrace => _session?.Server.Capabilities.CanTraceSessions == true;

    /// <summary>목록을 다시 읽는다(F5). 블로킹 트리도 함께 갱신한다. 읽지 못했으면(오류는 상태 줄에 보인다) false.</summary>
    public Task<bool> RefreshAsync(CancellationToken ct = default) => RunAsync(async (monitor, session) =>
    {
        var filter = new SessionFilter
        {
            Username = UsernameFilter,
            ActiveOnly = ActiveOnly,
            IncludeBackground = IncludeBackground,
            Text = TextFilter,
        };
        var rows = await monitor.GetSessionsAsync(session, filter, ct);
        var tree = await monitor.GetBlockingTreeAsync(session, ct);
        PostToUi(() => Apply(rows, tree));
    }, ct);

    /// <summary>
    /// 다른 창(Lock 모니터 「세션 모니터로」)이 세션 하나를 고르게 한다. 목록에 있으면 바로, 없으면 다음 새로 고침에 나타날 때 고른다.
    /// SERIAL# 이 0 이면 인스턴스·SID 만 본다.
    /// </summary>
    public void SelectWhenListed(SessionKey key)
    {
        if (FindSession(key) is { } item)
        {
            _pendingSelect = null;
            SelectedSession = item;
            return;
        }

        _pendingSelect = key;
    }

    private SessionItem? FindSession(SessionKey key) => Sessions.FirstOrDefault(s =>
        s.Row.Key.InstanceId == key.InstanceId && s.Row.Key.Sid == key.Sid && (key.Serial == 0 || s.Row.Key.Serial == key.Serial));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopLoop();
        if (Interlocked.Exchange(ref _session, null) is { } s)
        {
            _ = ConnectionService.CloseAsync(s, timeout: CloseTimeout);
        }

        UpdateKeys();
        _gate.Dispose();
    }

    partial void OnSelectedSessionChanged(SessionItem? value)
    {
        Keys?.Set("monitorSessionSelected", value is not null && _session is not null);
        if (value is null)
        {
            Detail = null;
            DetailText = string.Empty;
        }
    }

    partial void OnRefreshSecondsChanged(int value)
    {
        var clamped = Math.Clamp(value, MinRefreshSeconds, MaxRefreshSeconds);
        if (clamped != value)
        {
            RefreshSeconds = clamped;
        }
    }

    partial void OnAutoRefreshChanged(bool value)
    {
        StopLoop();
        if (value)
        {
            StartLoop();
        }
    }

    partial void OnDeltaModeChanged(bool value)
    {
        foreach (var s in Sessions)
        {
            s.ShowDeltas = value;
        }
    }

    /// <summary>모니터 세션에서 한 번에 하나씩 실행한다. 실패는 상태 줄에 보인다.</summary>
    /// <returns>일을 끝냈으면 true. 세션·서비스가 없거나 취소했거나 서버 오류(상태 줄에 보인다)면 false.</returns>
    private async Task<bool> RunAsync(Func<IMonitorService, ISession, Task> work, CancellationToken ct, bool isSessionChange = false)
    {
        if (_session is not { } session)
        {
            StatusText = "모니터 세션이 열려 있지 않습니다.";
            return false;
        }

        var monitor = _monitor ??= _services?.GetService(typeof(IMonitorService)) as IMonitorService;
        if (monitor is null)
        {
            StatusText = "모니터 서비스가 없습니다.";
            return false;
        }

        try
        {
            await _gate.WaitAsync(ct);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }

        try
        {
            await work(monitor, session);
            return true;
        }
        catch (OperationCanceledException)
        {
            PostToUi(() => StatusText = "취소했습니다.");
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PostToUi(() => ShowFailure(ex, session, isSessionChange));
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 서버 오류를 상태 줄에 보인다. 권한 부족(ORA-00942·ORA-01031)이면 점검을 통과했어도 일부 뷰를 못 읽는 것이므로
    /// 목록을 비우고 안내 띠를 켠다(자동 새로 고침은 멈춘다).
    /// </summary>
    private void ShowFailure(Exception ex, ISession session, bool isSessionChange = false)
    {
        StatusText = MonitorRows.FirstLine(ex.Message);
        if (!MonitorAccessState.IsPrivilegeError(ex))
        {
            return;
        }

        if (isSessionChange)
        {
            // 종료·연결 끊기는 목록을 읽을 권한(SELECT_CATALOG_ROLE)이 아니라 ALTER SYSTEM 이 모자란 것이다 — 목록·자동 새로 고침·선택은 그대로 두고 상태 줄에만 알린다.
            StatusText = "세션 종료 권한(ALTER SYSTEM)이 없습니다 · " + MonitorRows.FirstLine(ex.Message);
            return;
        }

        AutoRefresh = false;
        Sessions.Clear();
        BlockingRoots.Clear();
        SelectedSession = null;
        Access.ShowDenied(session.Profile);
    }

    private void Apply(IReadOnlyList<SessionRow> rows, BlockingTree tree)
    {
        Access.ClearNotice();
        var selected = SelectedSession?.Row.Key;
        Sessions.Clear();
        foreach (var r in rows)
        {
            Sessions.Add(new SessionItem(r) { ShowDeltas = DeltaMode });
        }

        SelectedSession = selected is { } k ? Sessions.FirstOrDefault(s => s.Row.Key == k) : null;
        if (_pendingSelect is { } want && FindSession(want) is { } found)
        {
            _pendingSelect = null;
            SelectedSession = found;
        }
        ApplyTree(tree);
        var blocked = rows.Count(r => r.BlockingSession is not null);
        StatusText = string.Create(CultureInfo.InvariantCulture,
            $"세션 {rows.Count}개 · 대기 중 {blocked}개 · {DateTime.Now:HH:mm:ss} 갱신");
    }

    private void ApplyTree(BlockingTree tree)
    {
        BlockingRoots.Clear();
        foreach (var root in tree.Roots)
        {
            BlockingRoots.Add(new BlockingItem(root));
        }
    }

    private void StartLoop()
    {
        var cts = new CancellationTokenSource();
        _autoLoop = cts;
        _ = LoopAsync(cts.Token);
    }

    private void StopLoop()
    {
        if (Interlocked.Exchange(ref _autoLoop, null) is { } cts)
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(RefreshSeconds, MinRefreshSeconds, MaxRefreshSeconds)), ct);
                if (_session is not null)
                {
                    await RefreshAsync(ct);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 멈춤.
        }
    }

    private void UpdateKeys()
    {
        if (Keys is not { } keys)
        {
            return;
        }

        var open = _session is not null;
        keys.Set("monitorSessionOpen", open);
        keys.Set("monitorSessionSelected", open && SelectedSession is not null);
        keys.Set("canKillSession", open && CanKill);
        keys.Set("canTraceSessions", open && CanTrace);
    }
}

