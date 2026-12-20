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
    // ---- 읽기 -------------------------------------------------------------------------------

    /// <summary>F5: 목록을 다시 읽고 고른 세션의 상세도 다시 읽는다. 목록을 읽지 못했으면(오류는 화면에 보인다) false.</summary>
    public Task<bool> RefreshAsync(CancellationToken ct = default) => ReadAsync(keepDetail: false, ct);

    /// <summary>자동 새로 고침과 같은 읽기(고른 세션의 상세는 다시 읽지 않는다). 시험이 부른다.</summary>
    internal Task RefreshKeepingDetailAsync(CancellationToken ct = default) => ReadAsync(keepDetail: true, ct);

    private async Task<bool> ReadAsync(bool keepDetail, CancellationToken ct)
    {
        var first = _snapshot is null;
        using var firstCts = first ? CancellationTokenSource.CreateLinkedTokenSource(ct) : null;
        if (firstCts is not null)
        {
            _firstRead = firstCts;
            ct = firstCts.Token;
        }

        var filter = BuildFilter();
        var watch = Stopwatch.StartNew();
        PostToUi(() =>
        {
            IsBusy = true;
            if (first && State != LockViewState.Denied)
            {
                State = LockViewState.Loading;
            }

            StatusRight = first ? "읽는 중…" : "새로 고침 중…";
        });
        var ok = await RunAsync(async (monitor, session) =>
        {
            var snap = await monitor.GetLocksAsync(session, filter, ct);
            IReadOnlyList<BlockerImpact> impacts;
            try
            {
                impacts = await monitor.GetBlockerImpactAsync(session, ct);
            }
            catch (NotSupportedException)
            {
                impacts = [];
            }

            PostToUi(() => Apply(snap, impacts, watch.Elapsed));
        }, ct);
        _firstRead = null;
        PostToUi(() => IsBusy = false);
        if (!ok)
        {
            if (first && _snapshot is null && State == LockViewState.Loading)
            {
                PostToUi(() =>
                {
                    State = _session is null ? LockViewState.NoConnection : LockViewState.Empty;
                    if (!HasError)
                    {
                        EmptyHint = "읽기를 취소했습니다. F5 로 다시 읽습니다.";
                    }
                });
            }

            return false;
        }

        if (Interlocked.Exchange(ref _pendingAlert, null) is { } alert)
        {
            await RaiseAlertAsync(alert, ct);
        }

        if (!keepDetail)
        {
            _detailLoaded = null;
            _ddlLoaded = false;
            _deadlocksLoaded = false;
        }

        // 방치 트랜잭션은 그 탭을 보는 동안 새로 고침마다 다시 읽는다(경과 시간이 바뀐다).
        _idleLoaded = false;
        switch (TopTabIndex)
        {
            case DdlTab:
                await LoadDdlLocksAsync(ct);
                break;
            case IdleTab:
                await LoadIdleTransactionsAsync(ct);
                break;
            case DeadlockTab:
                await LoadDeadlocksAsync(ct);
                break;
        }

        await LoadDetailAsync(ct);
        return true;
    }

    // ---- 화면 반영 ----------------------------------------------------------------------------

    private void Apply(LockSnapshot snap, IReadOnlyList<BlockerImpact> impacts, TimeSpan elapsed)
    {
        ClearError();
        Access.ClearNotice();
        _snapshot = snap;
        _facts = LockSessionFacts.From(snap.Rows);
        RebuildInstances(snap.Rows);

        var nodes = new Dictionary<SessionKey, BlockingNode>();
        _allTree = [];
        foreach (var root in snap.WaitTree.Roots)
        {
            Walk(root, 0, null);
        }

        void Walk(BlockingNode n, int depth, LockTreeItem? parent)
        {
            nodes.TryAdd(n.Session, n);
            var item = new LockTreeItem(n, depth, parent, _facts.GetValueOrDefault(n.Session, LockSessionFacts.Empty))
            {
                IsExpanded = !_collapsed.Contains(n.Session),
            };
            _allTree.Add(item);
            foreach (var w in n.Waiters)
            {
                Walk(w, depth + 1, item);
            }
        }

        _collapsed.IntersectWith(nodes.Keys);
        RebuildTreeRows();

        Locks.Clear();
        foreach (var r in snap.Rows)
        {
            Locks.Add(new LockItem(r, LockItem.ObjectFor(r, snap.Rows, nodes)));
        }

        Impacts.Clear();
        var rank = 0;
        foreach (var i in impacts)
        {
            Impacts.Add(new ImpactItem(++rank, i, _allTree.FirstOrDefault(t => t.Key == i.Holder),
                _facts.GetValueOrDefault(i.Holder, LockSessionFacts.Empty), snap.CollectedAt));
        }

        Hints.Clear();
        foreach (var h in LockHints.Build(_allTree, _services, _session))
        {
            Hints.Add(h);
        }

        var hintCount = Hints.Count(h => !h.IsMuted);
        HintCountText = hintCount > 0 ? hintCount.ToString(CultureInfo.InvariantCulture) : string.Empty;

        // 고른 세션이 사라졌으면 고름을 푼다(자동 새로 고침 중에는 그대로 남는다).
        if (SelectedKey is { } k && !_allTree.Any(t => t.Key == k) && !Locks.Any(l => l.Key == k))
        {
            SelectedKey = null;
        }

        var holders = _allTree.Count(t => t.IsHolder);
        var waiters = _allTree.Count - holders;
        var maxWait = _allTree.Count == 0 ? 0 : _allTree.Max(t => t.WaitSeconds);
        TreeCountText = holders + waiters == 0 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"{holders}·{waiters}");
        UpdateLockCaption();

        HasFilters = MinWaitSeconds > 0 || WaitingOnly || Blank(UsernameFilter) is not null || Blank(SchemaFilter) is not null || SelectedInstanceIndex > 0;
        State = _allTree.Count == 0 && Locks.Count == 0 ? LockViewState.Empty : LockViewState.Data;
        EmptyHint = EmptyHintText();
        _mainStatus = string.Create(CultureInfo.InvariantCulture,
            $"보유자 {holders} · 대기 {waiters} · 잠금 {Locks.Count}행 · 최대 대기 {LockText.Seconds(maxWait)}");
        UpdateStatusText();

        // 데드락 힌트: 잠금 목록(대기자 → 막는 세션)과 트리 간선으로 순환을 찾는다(11g 에서도 앱이 계산).
        Cycles = WaitCycles.Find(snap.Rows.Where(r => r.BlockingSession is not null && r.RequestedMode > 0)
            .Select(r => (r.Session, r.BlockingSession!.Value))
            .Concat(_allTree.Where(t => t.Parent is not null).Select(t => (t.Key, t.Parent!.Key))));
        CycleText = Cycles.Count == 0
            ? null
            : string.Join(" · ", Cycles.Select(WaitCycles.Text))
              + ". Oracle 이 곧 한쪽 문장을 ORA-00060 으로 되돌립니다(세션은 남음). 앱의 갱신 순서가 서로 반대인지 확인하세요.";

        RecordHistory(snap.CollectedAt, waiters, maxWait);
        EvaluateThreshold(snap.CollectedAt);
        _lastRead = string.Create(CultureInfo.InvariantCulture,
            $"{snap.CollectedAt.ToLocalTime():HH:mm:ss} 읽음 ({elapsed.TotalSeconds:0.00} s)");
        UpdateStatusRight();
        UpdateKeys();
    }

    private string _lastRead = string.Empty;

    private string EmptyHintText()
    {
        var parts = new List<string>();
        if (MinWaitSeconds > 0)
        {
            parts.Add($"「최소 대기 {MinWaitSeconds} 초」");
        }

        if (WaitingOnly)
        {
            parts.Add("「대기·차단만」");
        }

        if (Blank(UsernameFilter) is { } u)
        {
            parts.Add($"「사용자 {u}」");
        }

        if (Blank(SchemaFilter) is { } s)
        {
            parts.Add($"「스키마 {s}」");
        }

        if (SelectedInstanceIndex > 0 && SelectedInstanceIndex < InstanceChoices.Count)
        {
            parts.Add($"「{InstanceChoices[SelectedInstanceIndex]}」");
        }

        var again = AutoRefresh ? $"{RefreshSeconds} 초마다 다시 확인합니다." : "F5 로 다시 확인합니다.";
        return parts.Count == 0
            ? again + " 지금 거르기는 꺼져 있습니다."
            : again + " 지금은 " + string.Join("·", parts) + " 거르기가 켜져 있습니다.";
    }

    private void UpdateStatusRight()
    {
        var next = AutoRefresh && NextRefreshIn > 0 ? $" · 다음 새로 고침 {NextRefreshIn} 초" : string.Empty;
        var points = _history is { Count: > 0 } h ? string.Create(CultureInfo.InvariantCulture, $" · 이력 {h.Count:N0} 점") : string.Empty;
        StatusRight = _lastRead + points + next;
    }

    /// <summary>상태 줄 왼쪽: 방치 트랜잭션 탭이면 그 요약, 아니면 잠금 요약.</summary>
    private void UpdateStatusText()
    {
        if (_mainStatus.Length == 0 && TopTabIndex != IdleTab)
        {
            return;
        }

        StatusText = TopTabIndex == IdleTab && _idleLoaded ? IdleSummary : _mainStatus;
    }
}
