using System;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.ExecutionPlan;
using Oranda.App.Features.HistoryScripts;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Features.Rollback;
using Oranda.App.Shell.Docking;

namespace Oranda.App.Features.Ai.Assistant.Commands;

/// <summary>
/// 회색이 아닌데도 지금 실행하면 앱이 아무 일 없이 끝내는 명령(대상을 인자로 받거나 준비가 먼저 있어야 한다). 대화에서는 실행하지 않고 먼저 할 일을 말한다.
/// UI 스레드에서 부른다.
/// </summary>
internal static class AssistantIdleCommands
{
    /// <summary>실행해도 아무 일이 없는 까닭과 먼저 할 일(한국어 원문). 실행해도 되면 null.</summary>
    /// <param name="id">정식 id. 앞에 있는 문서의 조건(<see cref="AssistantVisibleDocument.WhyNot"/>)은 먼저 본 것으로 친다.</param>
    public static string? Why(string id, DockWorkspace? docking, IServiceProvider services) => id switch
    {
        // 변경 일지 화면이 고른 묶음을 인자로 넘긴다.
        RollbackCommandIds.OpenScript => RollbackCommandHandler.NeedsGroup,
        RollbackCommandIds.ComparePoint => AssistantCommandText.CompareFromJournal,
        "oranda.plan.pinForCompare" => HasPlan(docking) ? null : PlanViewModel.NoPlanToPin,
        "oranda.plan.compare" => PlanPanelViewModel.Instance?.Shared.HasPinned != true ? PlanViewModel.NoPinnedPlan
            : HasPlan(docking) ? null : PlanViewModel.NoPlanToCompare,
        "oranda.exec.toggleStatistics" => HistoryScriptsCommands.ResolveSession(services) is null ? ConnectionManagerCommands.TabNotConnected : null,
        "oranda.grid.hideColumn" => AssistantVisibleDocument.VisibleResult(docking) is { Pane.Model.HasSelection: false } ? AssistantCommandText.NoCellSelected : null,
        _ => null,
    };

    private static bool HasPlan(DockWorkspace? docking) =>
        AssistantVisibleDocument.FrontTab(docking) is { } tab && PlanPanelViewModel.Instance is { } plans && plans.Has(tab.TabId) && plans.For(tab).CurrentPlan is not null;

    /// <summary>이미 그렇게 되어 있어 실행할 것이 없는 정렬인가: 그 열이 그 차례로 정렬되어 있거나, 풀 정렬이 없다.</summary>
    public static bool IsAlreadySorted(string id, ResultGridModel? grid) => grid is not null && AssistantStartedWork.SortOf(id, grid) is { } sort && sort.IsReached(grid);
}
