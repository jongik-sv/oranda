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

public sealed partial class LockMonitorViewModel
{
    // ---- 방치 트랜잭션 탭(LK-12) ----
    /// <summary>「60 초 이상만」(기본 켬). 끄면 마지막 호출 뒤 0 초부터.</summary>
    [ObservableProperty]
    private bool _idleLongOnly = true;

    [ObservableProperty]
    private string _idleSummary = "방치 트랜잭션 · 이 탭을 볼 때 읽습니다";

    [ObservableProperty]
    private string _idleCountText = string.Empty;

    /// <summary>SQL 탭 경고 상자(방치 트랜잭션을 골랐을 때). null 이면 숨김.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIdleCallout))]
    private string? _idleCallout;

    // ---- 데드락 기록 탭(LK-12) ----
    /// <summary>읽지 않는 이유(11g·18c 이하). null 이면 목록.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeadlockUnsupported), nameof(ShowNoDeadlocks))]
    private string? _deadlockNotice;

    [ObservableProperty]
    private string _deadlockSummary = "v$diag_alert_ext · 최근 24 시간 · 읽기 전용";

    [ObservableProperty]
    private string _deadlockCountText = string.Empty;

    public ObservableCollection<IdleTransactionItem> IdleTransactions { get; } = [];

    public ObservableCollection<DeadlockItem> Deadlocks { get; } = [];

    public bool HasIdleTransactions => IdleTransactions.Count > 0;

    public bool HasDeadlocks => Deadlocks.Count > 0;

    public bool DeadlockUnsupported => DeadlockNotice is not null;

    /// <summary>「최근 24 시간 데드락이 없습니다」(읽었고 목록이 비었을 때).</summary>
    public bool ShowNoDeadlocks => !HasDeadlocks && !DeadlockUnsupported;

    // ---- 방치 트랜잭션·데드락 기록(LK-12) ------------------------------------------------------

    /// <summary>방치 트랜잭션 탭: INACTIVE 인데 트랜잭션을 연 세션(「60 초 이상만」 이면 마지막 호출 뒤 60 초 이상).</summary>
    public Task LoadIdleTransactionsAsync(CancellationToken ct = default)
    {
        if (_idleLoaded)
        {
            return Task.CompletedTask;
        }

        return LoadIdleCoreAsync(IdleLongOnly ? 60 : 0, ct);
    }

    private async Task LoadIdleCoreAsync(int min, CancellationToken ct)
    {
        var ok = await RunAsync(async (monitor, session) =>
        {
            IReadOnlyList<IdleTransaction> rows;
            try
            {
                rows = await monitor.GetIdleTransactionsAsync(session, min, ct);
            }
            catch (NotSupportedException)
            {
                rows = [];
            }

            _idleLoaded = true;
            PostToUi(() => ApplyIdle(rows, _snapshot?.CollectedAt ?? DateTimeOffset.UtcNow));
        }, ct);

        // 방치 트랜잭션에서 고른 세션이면 SQL 탭을 그 세션 내용(prev_sql_id)으로 다시 읽는다.
        if (ok && TopTabIndex == IdleTab && SelectedKey is { } key && IdleTransactions.Any(i => i.Key == key))
        {
            _detailLoaded = null;
            await LoadDetailAsync(ct);
        }
    }

    private void ApplyIdle(IReadOnlyList<IdleTransaction> rows, DateTimeOffset collectedAt)
    {
        IdleTransactions.Clear();
        foreach (var r in rows)
        {
            IdleTransactions.Add(new IdleTransactionItem(r, collectedAt));
        }

        var blocking = IdleTransactions.Count(i => i.Row.BlockedCount > 0);
        IdleCountText = IdleTransactions.Count > 0 ? IdleTransactions.Count.ToString(CultureInfo.InvariantCulture) : string.Empty;
        IdleSummary = IdleTransactions.Count == 0
            ? "방치 트랜잭션 0"
            : string.Create(CultureInfo.InvariantCulture, $"방치 트랜잭션 {IdleTransactions.Count} · 그중 차단 중 {blocking}");
        OnPropertyChanged(nameof(HasIdleTransactions));
        UpdateStatusText();
    }

    /// <summary>데드락 기록 탭: alert 로그(v$diag_alert_ext, 19c 이상)의 최근 24 시간 ORA-00060. 11g·18c 이하는 이유만.</summary>
    public Task LoadDeadlocksAsync(CancellationToken ct = default)
    {
        if (_deadlocksLoaded || _session is not { } current)
        {
            return Task.CompletedTask;
        }

        // 이 DBMS 에 데드락 기록 자체가 없으면(Tibero) 서버에 보내지 않고 이유만 보인다. NotSupportedException catch 는 마지막 방어선.
        if ((DbmsFeatureKeys.Reason(current.Profile.Dbms, DbmsFeature.Deadlocks) ?? DeadlockReason(current.Server.Version)) is { } reason)
        {
            _deadlocksLoaded = true;
            Deadlocks.Clear();
            DeadlockNotice = reason;
            DeadlockCountText = string.Empty;
            DeadlockSummary = "alert 로그 · 이 버전은 SQL 로 읽지 않음";
            OnPropertyChanged(nameof(HasDeadlocks));
            OnPropertyChanged(nameof(ShowNoDeadlocks));
            return Task.CompletedTask;
        }

        return RunAsync(async (monitor, session) =>
        {
            IReadOnlyList<DeadlockEvent> rows;
            try
            {
                rows = await monitor.GetRecentDeadlocksAsync(session, 50, ct);
            }
            catch (NotSupportedException)
            {
                rows = [];
            }

            _deadlocksLoaded = true;
            PostToUi(() =>
            {
                var now = _snapshot?.CollectedAt ?? DateTimeOffset.UtcNow;
                Deadlocks.Clear();
                foreach (var r in rows.Where(r => r.At >= now.AddHours(-24)))
                {
                    Deadlocks.Add(new DeadlockItem(r, now));
                }

                DeadlockNotice = null;
                DeadlockCountText = Deadlocks.Count > 0 ? Deadlocks.Count.ToString(CultureInfo.InvariantCulture) : string.Empty;
                DeadlockSummary = string.Create(CultureInfo.InvariantCulture, $"v$diag_alert_ext · 최근 24 시간 · 읽기 전용 · {Deadlocks.Count}건");
                OnPropertyChanged(nameof(HasDeadlocks));
                OnPropertyChanged(nameof(ShowNoDeadlocks));
            });
        }, ct);
    }

    /// <summary>alert 로그를 SQL 로 읽지 않는 버전이면 그 이유(카탈로그 lock.deadlocks 는 19c 이상).</summary>
    public static string? DeadlockReason(string? version)
    {
        var major = int.TryParse((version ?? string.Empty).Split('.')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ? m : 0;
        return major switch
        {
            0 => null,
            < 12 => "11g 에서는 alert 로그를 SQL 로 읽을 수 없습니다(12c 부터 v$diag_alert_ext). 서버의 alert_<SID>.log(경로: v$diag_info 「Diag Trace」)를 직접 보세요.",
            < 19 => $"{major}c 에서는 alert 로그를 읽지 않습니다(19c 이상에서 v$diag_alert_ext 로 읽습니다). 서버의 alert_<SID>.log 를 직접 보세요.",
            _ => null,
        };
    }

    partial void OnIdleLongOnlyChanged(bool value)
    {
        _idleLoaded = false;
        if (_session is not null && TopTabIndex == IdleTab)
        {
            _ = LoadIdleTransactionsAsync();
        }
    }
}
