using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.ExecutionPlan;
using Oranda.App.Features.SessionMonitor;
using Oranda.App.Features.Tuning.Stats;
using Oranda.App.Shell;
using Oranda.Core.Plans;
using Oranda.Core.Sessions;
using Oranda.Core.Shell;
using Oranda.Core.Tuning;
using static Oranda.App.Features.Tuning.Stats.TuningText;
using CorePlan = Oranda.Core.Plans.ExecutionPlan;

namespace Oranda.App.Features.Tuning.Cursors;

public sealed partial class ChildCursorsViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsComparing))]
    private IReadOnlyList<ChildCompareRow> _compareRows = [];

    [ObservableProperty]
    private bool _compareDiffers;

    [ObservableProperty]
    private string _compareTitle = string.Empty;

    [ObservableProperty]
    private string _compareSummary = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCompareHint))]
    private string _compareHint = string.Empty;

    [ObservableProperty]
    private string _costHeader = T("비용", "Cost");

    [ObservableProperty]
    private string _rowsHeader = "E-Rows";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenStats))]
    private TableStatsTarget? _planTable;

    /// <summary>체크한 두 자식의 계획을 읽어 비교한다(<paramref name="reload"/> 면 읽어 둔 계획을 버리고 다시 읽는다).</summary>
    public async Task CompareAsync(bool reload = false, CancellationToken ct = default)
    {
        if (_checkOrder.Count != 2 || Session is not { } session || SqlId is null || Service() is not { } tuning)
        {
            ClearCompare();
            return;
        }

        var (left, right) = _checkOrder[0].Row.ChildNumber <= _checkOrder[1].Row.ChildNumber
            ? (_checkOrder[0], _checkOrder[1])
            : (_checkOrder[1], _checkOrder[0]);
        if (reload)
        {
            _plans.Remove(Key(left));
            _plans.Remove(Key(right));
        }

        _compareCts?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _compareCts = cts;
        CompareHint = T("두 자식의 계획을 읽는 중…", "Reading both child plans…");
        try
        {
            await _gate.WaitAsync(cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        CorePlan a;
        CorePlan b;
        try
        {
            a = await PlanAsync(tuning, session, left, cts.Token).ConfigureAwait(true);
            b = await PlanAsync(tuning, session, right, cts.Token).ConfigureAwait(true);
            cts.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CompareRows = [];
            CompareHint = T("계획을 읽지 못했습니다: ", "Could not read the plans: ") + FirstLine(ex.Message);
            return;
        }
        finally
        {
            _gate.Release();
        }

        var comparison = PlanComparer.Compare(a, b);
        CompareRows = [.. comparison.Rows.Select(r => new ChildCompareRow(new PlanCompareRowItem(r)))];
        var changed = comparison.Count(PlanDiffKind.Changed);
        var added = comparison.Count(PlanDiffKind.Added);
        var removed = comparison.Count(PlanDiffKind.Removed);
        CompareDiffers = left.Row.PlanHashValue != right.Row.PlanHashValue || changed + added + removed > 0;
        CompareTitle = CompareDiffers ? T("두 계획이 다릅니다", "The two plans differ") : T("두 계획이 같습니다", "The two plans are the same");
        CompareSummary = CompareDiffers
            ? string.Create(CultureInfo.InvariantCulture, $"{left.Label} ↔ {right.Label} · {T("바뀜", "changed")} {changed} · {T("추가", "added")} {added} · {T("빠짐", "removed")} {removed}")
            : string.Create(CultureInfo.InvariantCulture, $"{left.Label} ↔ {right.Label}");
        CostHeader = string.Create(CultureInfo.InvariantCulture, $"{T("비용", "Cost")} {left.Row.ChildNumber} → {right.Row.ChildNumber}");
        RowsHeader = string.Create(CultureInfo.InvariantCulture, $"E-Rows {left.Row.ChildNumber} → {right.Row.ChildNumber}");
        CompareHint = string.Empty;
        PlanTable = FirstTable(a) ?? FirstTable(b);
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ChildCursorItem.IsCompared) || sender is not ChildCursorItem item || _bulkChecking)
        {
            return;
        }

        if (item.IsCompared)
        {
            _checkOrder.Remove(item);
            _checkOrder.Add(item);
            if (_checkOrder.Count > 2)
            {
                var oldest = _checkOrder[0];
                _checkOrder.RemoveAt(0);
                _bulkChecking = true;
                oldest.IsCompared = false;
                _bulkChecking = false;
            }
        }
        else
        {
            _checkOrder.Remove(item);
        }

        OnPropertyChanged(nameof(CanCompare));
        if (_checkOrder.Count == 2)
        {
            _ = CompareAsync(ct: _loadCts?.Token ?? default); // 체크 두 개가 되면 비교를 다시 그린다.
        }
        else
        {
            _compareCts?.Cancel();
            ClearCompare();
        }
    }

    private async Task<CorePlan> PlanAsync(ITuningService tuning, ISession session, ChildCursorItem item, CancellationToken ct)
    {
        if (_plans.TryGetValue(Key(item), out var cached))
        {
            return cached;
        }

        var plan = await tuning.GetChildPlanAsync(session, item.Cursor, PlanFormat, ct).ConfigureAwait(true);
        _plans[Key(item)] = plan;
        return plan;
    }

    private static (int, int?) Key(ChildCursorItem item) => (item.Row.ChildNumber, item.Row.InstanceId);

    // 계획의 첫 TABLE ACCESS 객체(통계 보기 대상).
    private static TableStatsTarget? FirstTable(CorePlan plan) =>
        plan.Steps.FirstOrDefault(s => s.Operation.StartsWith("TABLE ACCESS", StringComparison.OrdinalIgnoreCase) && s.ObjectName is not null) is { } step
            ? new TableStatsTarget(step.ObjectOwner ?? string.Empty, step.ObjectName!) is { Owner.Length: > 0 } t ? t : null
            : null;

    private void ClearCompare()
    {
        CompareRows = [];
        CompareDiffers = false;
        CompareTitle = string.Empty;
        CompareSummary = string.Empty;
        PlanTable = null;
        CompareHint = Items.Count == 1
            ? T("자식이 하나라 비교할 계획이 없습니다", "There is only one child, so there is nothing to compare")
            : T("비교할 두 자식을 테이블 첫 칸에서 체크하세요", "Check two children in the first column to compare their plans");
    }
}
