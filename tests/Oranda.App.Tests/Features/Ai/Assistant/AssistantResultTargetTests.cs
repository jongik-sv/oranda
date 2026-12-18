using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Execution;
using Oranda.App.Features.GridEdit;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Features.SessionMonitor;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Grid;
using Oranda.Core.Shell;
using static Oranda.App.Tests.Features.Ai.Assistant.AssistantCommandTests;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 대화에서 부른 결과 그리드 명령은 앞에 있는 SQL 탭의 보이는 결과에만 적용한다(설계 2026-12-16 ai-menu-help §3.2).
/// 앱은 마지막으로 포커스를 받은 그리드를 대상으로 기억하는데, 그것이 뒤에 가려진 탭의 결과일 수 있다.
/// </summary>
[ResetUiLanguage]
[Collection("GridEditStatics")]
public class AssistantResultTargetTests
{
    private const string GridFocus = "gridFocus";

    /// <summary>A 의 결과를 누르고, B 를 열어 실행하고, 대화에 쓴다. 앱이 기억하는 그리드는 아직 A 다.</summary>
    private static async Task<(ResultTabItem A, ResultTabItem B)> UsedAThenRanBAsync(ResultDesk desk)
    {
        var a = await ResultDesk.AddResultAsync(desk.OpenTab("A"));
        desk.ClickCell(a);
        desk.ClickChat();
        var b = await ResultDesk.AddResultAsync(desk.OpenTab("B"));
        Assert.Same(a.Pane!.Model, ResultGridCommands.Active); // 시험의 전제
        return (a, b);
    }

    [Fact]
    public Task Grid_commands_change_the_result_in_front_not_the_last_focused_one() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var (a, b) = await UsedAThenRanBAsync(desk);
        b.Pane!.Model!.SelectCell(new GridCell(0, 1));
        var (aQuick, bQuick) = (a.Pane!.IsQuickFilterVisible, b.Pane.IsQuickFilterVisible);

        Assert.Equal(bQuick ? "off" : "on", Text(await desk.Call("oranda.grid.toggleQuickFilter"), "state"));
        Assert.Equal("on", Text(await desk.Call("oranda.grid.pinResultTab"), "state"));
        Assert.Equal("done", Text(await desk.Call("oranda.grid.hideColumn"), "status"));

        Assert.Equal((aQuick, !bQuick), (a.Pane.IsQuickFilterVisible, b.Pane.IsQuickFilterVisible));
        Assert.Equal((false, true), (a.IsPinned, b.IsPinned));
        Assert.Equal((3, 2), (a.Pane.Model!.VisibleColumns.Count, b.Pane.Model.VisibleColumns.Count));

        var card = await desk.AskAsync("oranda.grid.closeResultTab");
        await card.RunCommand.ExecuteAsync(null);
        Assert.True(card.IsFinished, card.Status);
        HeadlessHost.Pump(4);
        var tabs = ResultDesk.Host.Tabs.Where(t => t.Title is "A" or "B").ToDictionary(t => t.Title, t => ((ResultTabsViewModel)t.ResultPane!).Tabs.Count);
        Assert.Equal((1, 0), (tabs["A"], tabs["B"]));
    });

    /// <summary>켬·끔도 보이는 결과의 것을 읽는다. 가려진 결과가 이미 켜져 있다고 「그대로」 라고 답하지 않는다.</summary>
    [Fact]
    public Task The_wanted_state_is_compared_with_the_result_in_front() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var (a, b) = await UsedAThenRanBAsync(desk);
        a.IsPinned = true;
        a.Pane!.Model!.ToggleTextMode();

        Assert.Equal("done", Text(await desk.Call("oranda.grid.pinResultTab", "on"), "status"));
        Assert.True(b.IsPinned);
        Assert.Equal("unchanged", Text(await desk.Call("oranda.grid.toggleTextMode", "off"), "status"));
        Assert.Equal((true, false), (a.Pane.Model.IsTextMode, b.Pane!.Model!.IsTextMode));
    });

    /// <summary>활성 조건(고른 칸·결과 있음)도 보이는 결과로 본다.</summary>
    [Fact]
    public Task The_conditions_are_those_of_the_result_in_front() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var (_, b) = await UsedAThenRanBAsync(desk); // A 에는 고른 칸이 있고 B 에는 없다

        AssertRefused(await desk.Call("oranda.grid.viewValue"), AgentErrorCodes.CommandDisabled);
        AssertRefused(await desk.Call("oranda.grid.sortAscending"), AgentErrorCodes.CommandDisabled);
        Assert.Empty(desk.Cards);

        desk.Keys.Set("gridHasResult", false);
        desk.Keys.Set("gridHasSelection", false);

        b.Pane!.Model!.SelectCell(new GridCell(0, 0));
        Assert.Equal("done", Text(await desk.Call("oranda.grid.rowView"), "status"));
    });

    /// <summary>
    /// 실제 명령 전부: 그리드 영역의 명령은 앞에 있는 탭에 보이는 결과가 없으면 하나도 돌지 않는다. 명령이 늘어도 목록을 고칠 일이 없다.
    /// </summary>
    [Theory]
    [InlineData("tab")] // 결과가 없는 SQL 탭
    [InlineData("plsql")]
    [InlineData("monitor")]
    public Task No_grid_command_of_the_app_touches_a_hidden_result(string front) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var a = await ResultDesk.AddResultAsync(desk.OpenTab("A"));
        desk.ClickCell(a);
        desk.ClickChat();
        switch (front)
        {
            case "tab":
                desk.OpenTab("B");
                break;
            case "plsql":
                desk.OpenPlsql();
                break;
            default:
                desk.Show(desk.Docking.OpenDocument(SessionMonitorCommands.PanelId)!);
                break;
        }

        Assert.Same(a.Pane!.Model, ResultGridCommands.Active);
        var model = a.Pane.Model!;
        object Look() => (a.IsPinned, a.Pane.IsQuickFilterVisible, a.Pane.IsFilterBarVisible, a.Pane.ColumnFilterEnabled, a.Pane.IsFindVisible, model.IsTextMode,
            model.HideRepeatedValues, model.FrozenCount, model.VisibleColumns.Count, model.SortColumn, ResultDesk.Host.Tabs.Sum(t => (t.ResultPane as ResultTabsViewModel)?.Tabs.Count ?? 0));
        var before = Look();
        var commands = desk.Shell.Get<ICommandRegistry>().Commands
            .Where(c => c.Id.StartsWith("oranda.grid.", StringComparison.Ordinal) || c.Id == "oranda.view.rowView" || c.When?.Contains(GridFocus, StringComparison.Ordinal) == true)
            .Where(c => AssistantCommandGrades.Grade(c.Id) != AssistantCommandGrade.UserOnly)
            .ToList();
        Assert.True(commands.Count >= 29, "명령이 이만큼은 있어야 한다: " + commands.Count);

        var wrong = new List<string>();
        foreach (var command in commands)
        {
            var output = await desk.Call(command.Id);
            if (output.ErrorCode != AgentErrorCodes.CommandDisabled || !output.ErrorMessage!.Contains("in front in the app", StringComparison.Ordinal))
            {
                wrong.Add(command.Id + ": " + (output.ErrorMessage ?? output.Result!.ToJsonString()));
            }
        }

        Assert.Empty(wrong); // 앞 화면 규칙의 까닭(reason: 키)으로 말한다
        Assert.Empty(desk.Cards);
        Assert.Equal(before, Look());
    });

    /// <summary>표에 없는 새 명령도 그리드 영역이면 보이는 결과가 있어야 한다: id 로도, 포커스 조건으로도.</summary>
    [Theory]
    [InlineData("oranda.grid.somethingNew", null)]
    [InlineData("oranda.grid.group.somethingNew", null)]
    [InlineData("oranda.view.somethingNew", GridFocus)]
    public Task A_new_grid_command_needs_the_result_in_front_without_being_listed(string id, string? when) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var command = new CommandDefinition { Id = id, Title = id, Category = CommandCategory.Result, When = when };
        desk.OpenTab("A");
        Assert.NotNull(AssistantVisibleDocument.WhyNot(command, desk.Docking));

        await ResultDesk.AddResultAsync(ResultDesk.Host.Active!);
        Assert.Null(AssistantVisibleDocument.WhyNot(command, desk.Docking));
    });

    /// <summary>결과가 있는데 결과 창만 닫혀 있거나 다른 도구 창 뒤에 있으면 그 창을 보이고 실행한다(모니터를 앞으로 가져오는 것과 같다).</summary>
    [Fact]
    public Task A_closed_result_window_is_opened_again() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var item = await ResultDesk.AddResultAsync(desk.OpenTab("A"));
        desk.Docking.HideTool(ExecutionController.ResultsPanelId);
        Assert.False(desk.Docking.IsToolVisible(ExecutionController.ResultsPanelId));

        Assert.Equal("on", Text(await desk.Call("oranda.grid.pinResultTab"), "state"));

        Assert.True(item.IsPinned);
        Assert.True(desk.Docking.IsToolVisible(ExecutionController.ResultsPanelId));
    });

    /// <summary>값 보기는 편집 세션의 접속으로 읽는다. 가려진 탭의 편집 세션이 남아 그 접속을 쓰지 않는다.</summary>
    [Fact]
    public Task The_edit_session_of_a_hidden_result_is_not_used() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var (a, b) = await UsedAThenRanBAsync(desk);
        GridEditCommands.Active = await ResultDesk.EditAsync(a);
        b.Pane!.Model!.SelectCell(new GridCell(0, 0));

        Assert.Equal("done", Text(await desk.Call("oranda.grid.viewValue"), "status"));

        Assert.Null(GridEditCommands.Active);
        Assert.Same(b.Pane.Model, ResultGridCommands.Active);
    });
}
