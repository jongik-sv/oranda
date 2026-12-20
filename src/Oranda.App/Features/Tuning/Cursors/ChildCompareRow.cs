using Oranda.App.Features.ExecutionPlan;

namespace Oranda.App.Features.Tuning.Cursors;

/// <summary>비교 표 한 줄(계획 창 비교 줄 + 보일 Id 하나).</summary>
public sealed class ChildCompareRow(PlanCompareRowItem item)
{
    public PlanCompareRowItem Item { get; } = item;

    /// <summary>오른쪽 계획의 Id, 빠진 줄이면 왼쪽 Id.</summary>
    public string IdText => Item.CurrentIdText.Length > 0 ? Item.CurrentIdText : Item.PinnedIdText;
}
