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
    /// <summary>자식 커서·불일치 사유를 읽는다. 자식이 둘 이상이고 plan_hash 가 다르면 서로 다른 계획의 두 자식을 체크해 비교한다.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (Session is not { } session || session.State is SessionState.Closed or SessionState.Broken)
        {
            SetHint(TuningPanelState.NoSession);
            return;
        }

        if (SqlId is not { } sqlId)
        {
            SetHint(TuningPanelState.NoTarget);
            return;
        }

        if (!session.Server.Capabilities.CanQueryPerformanceViews)
        {
            ShowDenied(session);
            return;
        }

        if (Service() is not { } tuning)
        {
            SetHint(TuningPanelState.Error, T("튜닝 조회가 준비되지 않았습니다", "Tuning queries are not available"),
                T("이 빌드에 자식 커서 조회 서비스(ITuningService)가 없습니다.", "This build has no child cursor service (ITuningService)."));
            return;
        }

        _loadCts?.Cancel();
        _compareCts?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _loadCts = cts;
        var hadContent = State is TuningPanelState.Ready;
        IsBusy = true;
        if (!hadContent)
        {
            SetHint(TuningPanelState.Loading);
        }

        StatusText = T($"{sqlId} 자식 커서를 읽는 중…", $"Reading child cursors of {sqlId}…");
        try
        {
            await _gate.WaitAsync(cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(cts, hadContent);
            return;
        }

        IReadOnlyList<ChildCursorRow> rows;
        IReadOnlyList<SharedCursorReason>? reasons = null;
        string? reasonError = null;
        string? sqlText = null;
        try
        {
            rows = await tuning.GetChildCursorsAsync(session, sqlId, cts.Token).ConfigureAwait(true);
            if (rows.Count > 0)
            {
                if (Oranda.App.Shell.Features.DbmsFeatureKeys.Reason(session.Profile.Dbms, Oranda.Core.Connection.DbmsFeature.SharedCursorReasons) is { } unsupported)
                {
                    reasonError = unsupported; // 이 DBMS 에는 갈라진 사유 조회가 없다(Tibero) — 서버에 보내지 않고 이유만 보인다.
                }
                else
                {
                    try
                    {
                        reasons = await tuning.GetSharedCursorReasonsAsync(session, sqlId, cts.Token).ConfigureAwait(true);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                    {
                        reasonError = FirstLine(ex.Message); // 사유를 못 읽어도 자식 목록은 보인다.
                    }
                }

                sqlText = await TrySqlTextAsync(session, rows[0], sqlId, cts.Token).ConfigureAwait(true);
            }

            cts.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            _gate.Release();
            FinishCancelled(cts, hadContent);
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _gate.Release();
            IsBusy = false;
            ShowFailure(ex, session);
            return;
        }

        _gate.Release();
        IsBusy = false;
        Access.ClearNotice();
        Apply(sqlId, rows, reasons, reasonError, sqlText);
        if (_checkOrder.Count == 2)
        {
            await CompareAsync(ct: cts.Token).ConfigureAwait(true);
        }
    }

    private void Apply(string sqlId, IReadOnlyList<ChildCursorRow> rows, IReadOnlyList<SharedCursorReason>? reasons, string? reasonError, string? sqlText)
    {
        foreach (var i in Items)
        {
            i.PropertyChanged -= OnItemChanged;
        }

        _checkOrder.Clear();
        _plans.Clear();
        ClearCompare();
        SqlText = sqlText ?? string.Empty;
        if (rows.Count == 0)
        {
            Items = [];
            VisibleItems = [];
            Reasons = [];
            Instances = [];
            SetHint(TuningPanelState.Empty, T("공유 풀에서 사라졌습니다", "The cursor is no longer in the shared pool"),
                T($"{sqlId} 의 커서가 공유 풀에 없습니다(aged out). 문장을 다시 실행한 뒤 보세요.", $"No cursor for {sqlId} is in the shared pool (aged out). Run the statement again, then look."));
            StatusText = T("자식 커서 0건", "0 child cursors");
            return;
        }

        var items = rows
            .OrderBy(r => r.InstanceId ?? 0)
            .ThenBy(r => r.ChildNumber)
            .Select(r => new ChildCursorItem(r, sqlId))
            .ToList();
        ChildCursorItem.MarkWorse(items);
        Items = items;
        foreach (var i in items)
        {
            i.PropertyChanged += OnItemChanged;
        }

        var ids = items.Select(i => i.Row.InstanceId).Where(i => i is not null).Distinct().OrderBy(i => i).ToList();
        Instances = [T("인스턴스: 전체", "Instance: all"), .. ids.Select(i => T("인스턴스 ", "Instance ") + i!.Value.ToString(CultureInfo.InvariantCulture))];
        var preferred = PreferredInstance is { } want ? ids.IndexOf(want) : -1;
        SelectedInstanceIndex = preferred >= 0 ? preferred + 1 : 0;
        ApplyInstanceFilter();

        Reasons = BuildReasons(reasons ?? []);
        ReasonsHint = reasonError is not null
            ? T("불일치 사유를 읽지 못했습니다: ", "Could not read the mismatch reasons: ") + reasonError
            : Reasons.Count == 0 ? T("불일치 없음", "No mismatch") : string.Empty;
        CurrentItem = items[0];
        State = TuningPanelState.Ready;

        // 처음 체크: plan_hash 가 다른 첫 두 자식(같으면 처음 두 자식). 자식이 하나면 비교 없음.
        if (items.Count > 1)
        {
            var first = items[0];
            var second = items.FirstOrDefault(i => i.Row.PlanHashValue != first.Row.PlanHashValue) ?? items[1];
            _bulkChecking = true;
            first.IsCompared = true;
            second.IsCompared = true;
            _bulkChecking = false;
            _checkOrder.AddRange([first, second]);
        }
        else
        {
            CompareHint = T("자식이 하나라 비교할 계획이 없습니다", "There is only one child, so there is nothing to compare");
        }

        OnPropertyChanged(nameof(CanCompare));
        StatusText = SummaryText;
    }

    private static List<CursorReasonItem> BuildReasons(IReadOnlyList<SharedCursorReason> reasons)
    {
        var list = new List<CursorReasonItem>();
        string? previous = null;
        foreach (var r in reasons.OrderBy(r => r.ChildNumber).ThenBy(r => r.Reason, StringComparer.Ordinal))
        {
            var meaning = CursorMismatchReasons.Meaning(r.Reason) ?? DetailFirstLine(r.Detail);
            var shown = previous is not null && string.Equals(previous, r.Reason, StringComparison.Ordinal) && meaning is not null
                ? T("위와 같음", "Same as above")
                : meaning;
            list.Add(new CursorReasonItem(r, shown));
            previous = r.Reason;
        }

        return list;
    }

    private static string? DetailFirstLine(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            return null;
        }

        var line = FirstLine(detail);
        return line.Length > 160 ? line[..160] + "…" : line;
    }

    private void ApplyInstanceFilter()
    {
        var ids = Items.Select(i => i.Row.InstanceId).Where(i => i is not null).Distinct().OrderBy(i => i).ToList();
        var index = SelectedInstanceIndex;
        VisibleItems = index <= 0 || index > ids.Count
            ? Items
            : [.. Items.Where(i => i.Row.InstanceId == ids[index - 1])];
    }

    private async Task<string?> TrySqlTextAsync(ISession session, ChildCursorRow row, string sqlId, CancellationToken ct)
    {
        if (SqlTextLoader is null)
        {
            return null;
        }

        try
        {
            return await SqlTextLoader(session, new CursorRef(sqlId, row.ChildNumber, row.InstanceId), ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            return null; // 머리 줄 전문은 덤.
        }
    }

    private void FinishCancelled(CancellationTokenSource cts, bool hadContent)
    {
        if (!ReferenceEquals(_loadCts, cts))
        {
            return;
        }

        IsBusy = false;
        if (!hadContent)
        {
            SetHint(TuningPanelState.NoTarget, T("읽기를 취소했습니다", "Reading was cancelled"), T("F5 로 다시 읽습니다.", "Press F5 to read again."));
        }

        StatusText = T("취소했습니다.", "Cancelled.");
    }

    private void ShowDenied(ISession session)
    {
        ClearResults();
        Access.ShowDenied(session.Profile);
        SetHint(TuningPanelState.Denied, T("V$ 뷰를 읽을 권한이 없습니다", "No privilege to read the V$ views"),
            T($"{session.Profile.User} 계정으로는 gv$sql·gv$sql_shared_cursor 를 읽을 수 없습니다. 위 띠에서 다른 접속으로 열거나 권한을 받으세요.",
              $"The {session.Profile.User} account cannot read gv$sql / gv$sql_shared_cursor. Open with another connection from the strip above, or get the privilege."));
        StatusText = HintTitle;
    }

    private void ShowFailure(Exception ex, ISession session)
    {
        if (MonitorAccessState.IsPrivilegeError(ex))
        {
            ShowDenied(session);
            return;
        }

        ClearResults();
        if (ex is NotSupportedException or NotImplementedException)
        {
            SetHint(TuningPanelState.Error, T("튜닝 조회가 준비되지 않았습니다", "Tuning queries are not available"),
                T("이 접속의 자식 커서 조회가 아직 구현되지 않았습니다.", "Child cursor queries are not implemented for this connection yet."));
        }
        else
        {
            SetHint(TuningPanelState.Error, T("자식 커서를 읽지 못했습니다", "Could not read the child cursors"), FirstLine(ex.Message));
        }

        StatusText = FirstLine(ex.Message);
    }
}
