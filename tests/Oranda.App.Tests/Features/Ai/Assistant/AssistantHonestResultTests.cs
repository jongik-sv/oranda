using Avalonia.Controls;
using Avalonia.VisualTree;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.ExecutionPlan;
using Oranda.App.Features.HistoryScripts;
using Oranda.App.Features.LockMonitor;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Features.SchemaBrowser;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Tests.Features.Ai.External.Commands;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Grid;
using static Oranda.App.Tests.Features.Ai.Assistant.AssistantCommandTests;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>앱이 조용히 끝내거나 거절한 명령을 「했다」 고 답하지 않는다(설계 2026-12-16 ai-menu-help §3.2).</summary>
[ResetUiLanguage]
[Collection("GridEditStatics")]
public class AssistantHonestResultTests
{
    private const string Browser = "oranda.panel.schemaBrowser";

    // ---- 닫힌 스키마 브라우저 ----

    [Fact]
    public Task The_filter_command_opens_a_closed_schema_browser_first() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.Docking.HideTool(Browser);
        HeadlessHost.Settle(desk.Shell.Window);
        Assert.False(desk.Docking.IsToolVisible(Browser));

        Assert.Equal("done", Text(await desk.Call("oranda.schema.filter"), "status"));

        Assert.True(desk.Docking.IsToolVisible(Browser));
        HeadlessHost.Pump(4);
        var view = Assert.Single(desk.Shell.Window.GetVisualDescendants().OfType<SchemaBrowserView>());
        Assert.True(view.FindControl<TextBox>("FilterBox")!.IsKeyboardFocusWithin);
    });

    [Fact]
    public Task The_filter_list_command_opens_its_window_from_a_closed_browser() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.Docking.HideTool(Browser);
        HeadlessHost.Settle(desk.Shell.Window);

        Assert.Equal("done", Text(await desk.Call("oranda.schema.editFilters"), "status"));

        HeadlessHost.Pump(6);
        var window = Assert.Single(desk.Shell.Window.OwnedWindows.OfType<SchemaFilterEditorWindow>());
        window.Close(false);
        HeadlessHost.Pump(4);
    });

    /// <summary>스키마 브라우저를 쓰는 명령은 어느 것이나 처리기가 그 창을 찾을 수 있을 때만 돈다: 목록에 없는 새 명령도.</summary>
    [Theory]
    [InlineData("oranda.schema.refresh")]
    [InlineData("oranda.schema.resetMetadataCache")]
    public Task Schema_commands_find_the_browser_they_need(string id) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.Docking.HideTool(Browser);
        HeadlessHost.Settle(desk.Shell.Window);
        Assert.Null(Oranda.App.Features.ObjectDetail.ObjectDetailCommandHandler.FindSchemaBrowser(desk.Shell.Services)); // 시험의 전제: 처리기가 조용히 끝난다

        var output = await desk.Call(id);
        if (output.Result is { } ok && (string?)ok["status"] == "needs_user")
        {
            await Assert.IsType<AssistantCommandCard>(desk.Cards[^1]).RunCommand.ExecuteAsync(null);
        }

        Assert.NotNull(Oranda.App.Features.ObjectDetail.ObjectDetailCommandHandler.FindSchemaBrowser(desk.Shell.Services));
    });

    /// <summary>사이드바로 접어 둔 브라우저는 처리기가 찾지 못한다: 했다고 하지 않고 여는 법을 말한다.</summary>
    [Fact]
    public Task A_browser_folded_into_the_side_bar_is_refused() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.Docking.ShowTool(Browser);
        var factory = desk.Docking.Factory;
        factory.PinDockable(factory.FindDockable(desk.Docking.Layout!, d => d.Id == Browser)!);
        HeadlessHost.Settle(desk.Shell.Window);

        var refused = await desk.Call("oranda.schema.filter");
        AssertRefused(refused, AgentErrorCodes.CommandDisabled);
        Assert.Contains(AssistantCommandText.BrowserNotOpen, refused.ErrorMessage, StringComparison.Ordinal);
    });

    // ---- 인자나 준비가 없으면 조용히 끝나는 명령 ----

    [Theory]
    [InlineData("oranda.rollback.openScript", "변경 일지")]
    [InlineData("oranda.rollback.compare", "변경 일지")]
    public Task Commands_that_need_a_journal_entry_say_where_to_open_it(string id, string where) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var refused = await desk.Call(id);
        AssertRefused(refused, AgentErrorCodes.CommandDisabled);
        Assert.Contains(where, refused.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(desk.Cards);
    });

    [Theory]
    [InlineData("oranda.plan.pinForCompare", PlanViewModel.NoPlanToPin)]
    [InlineData("oranda.plan.compare", PlanViewModel.NoPinnedPlan)]
    public Task Plan_commands_without_a_plan_say_what_to_do_first(string id, string reason) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.OpenTab("A");
        PlanPanelViewModel.Instance?.Shared.Unpin();
        var refused = await desk.Call(id);
        AssertRefused(refused, AgentErrorCodes.CommandDisabled);
        Assert.Contains(reason, refused.ErrorMessage, StringComparison.Ordinal);
    });

    [Fact]
    public Task Hiding_a_column_needs_a_selected_one() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var item = await ResultDesk.AddResultAsync(desk.OpenTab("A"));
        AssertRefused(await desk.Call("oranda.grid.hideColumn"), AgentErrorCodes.CommandDisabled);
        Assert.Equal(3, item.Pane!.Model!.VisibleColumns.Count);
    });

    /// <summary>접속이 없으면 앱은 켬·끔 표시만 뒤집고 세션에는 아무것도 보내지 않는다.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("on")]
    public Task Statistics_without_a_connection_is_not_touched(string? state) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.OpenTab("A");
        var before = HistoryScriptsCommands.StatisticsEnabled;
        var refused = await desk.Call("oranda.exec.toggleStatistics", state);
        AssertRefused(refused, AgentErrorCodes.CommandDisabled);
        Assert.Contains(ConnectionManagerCommands.TabNotConnected, refused.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(before, HistoryScriptsCommands.StatisticsEnabled);
        Assert.Empty(desk.Cards);
    });

    /// <summary>서버가 오류를 돌려준 새로 고침은 실패다: 「했다」 고 하지 않고, DB 오류 글은 AI 에 보내지 않는다(화면에 보인다).</summary>
    [Fact]
    public Task A_refresh_the_server_failed_is_a_failure() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var server = await CommandHonestRunTests.OpenLockMonitorAsync(desk);
        Assert.Equal("done", Text(await desk.Call(LockMonitorCommands.Refresh), "status"));

        server.Fail = new InvalidOperationException("ORA-00942: table or view does not exist");
        var failed = await desk.Call(LockMonitorCommands.Refresh);

        AssertRefused(failed, AgentErrorCodes.ToolFailed);
        Assert.DoesNotContain("ORA-", failed.ErrorMessage, StringComparison.Ordinal);
    });

    // ---- 앱이 거절한 거르기·정렬 ----

    [Fact]
    public Task A_column_filter_that_stays_on_is_reported_in_the_words_of_the_app() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var item = await ResultDesk.AddResultAsync(desk.OpenTab("A"));
        var pane = item.Pane!;
        if (!pane.ColumnFilterEnabled)
        {
            await pane.SetColumnFilterEnabledAsync(true);
        }

        Assert.True(await pane.Model!.SetLocalFilterAsync(LocalFilterSpec.Empty.WithColumn(0, new ColumnFilter { IncludeNull = false })));
        await ResultDesk.EditAsync(item, changed: true);

        foreach (var id in (string[])["oranda.grid.toggleColumnFilter", "oranda.grid.clearLocalFilters"])
        {
            var refused = await desk.Call(id);
            AssertRefused(refused, AgentErrorCodes.CommandDisabled);
            Assert.Contains(ResultGridModel.FilterBlockedNotice, refused.ErrorMessage, StringComparison.Ordinal);
        }

        Assert.True(pane.ColumnFilterEnabled);
    });

    [Theory]
    [InlineData("oranda.grid.sortAscending")]
    [InlineData("oranda.grid.sortDescending")]
    public Task A_refused_sort_keeps_the_card_open_and_says_why(string id) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var item = await ResultDesk.AddResultAsync(desk.OpenTab("A"));
        var session = await ResultDesk.EditAsync(item, changed: true);
        item.Pane!.Model!.SelectCell(new GridCell(0, 0));

        var card = await desk.AskAsync(id);
        await card.RunCommand.ExecuteAsync(null);
        Assert.Contains(ResultGridModel.SortBlockedNotice, card.Status, StringComparison.Ordinal);
        Assert.False(card.IsFinished); // 되돌린 뒤 다시 누를 수 있다
        Assert.Equal(-1, item.Pane.Model.SortColumn);

        session.ResetAll();
        item.Pane.Model.SelectCell(new GridCell(0, 0));
        await card.RunCommand.ExecuteAsync(null);
        Assert.True(card.IsFinished, card.Status);
        Assert.Equal((0, id.EndsWith("Descending", StringComparison.Ordinal)), (item.Pane.Model.SortColumn, item.Pane.Model.SortDescending));
    });

    /// <summary>이미 그 차례면 정렬하지 않는다: 카드도 남기지 않는다.</summary>
    [Fact]
    public Task A_sort_that_is_already_there_is_unchanged() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var item = await ResultDesk.AddResultAsync(desk.OpenTab("A"));
        item.Pane!.Model!.SelectCell(new GridCell(0, 0));
        Assert.Equal("unchanged", Text(await desk.Call("oranda.grid.clearSort"), "status"));

        await item.Pane.Model.SortAsync(0, descending: true);
        Assert.Equal("unchanged", Text(await desk.Call("oranda.grid.sortDescending"), "status"));
        Assert.Empty(desk.Cards);

        var card = await desk.AskAsync("oranda.grid.clearSort");
        await card.RunCommand.ExecuteAsync(null);
        Assert.True(card.IsFinished, card.Status);
        Assert.Equal(-1, item.Pane.Model.SortColumn);
    });

    /// <summary>큰 결과의 정렬 방법을 묻는 창에서 그만두면 정렬되지 않는다. 앱은 이때 아무 말도 하지 않는다.</summary>
    [Fact]
    public Task A_sort_the_user_gave_up_is_not_reported_as_done() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var item = await ResultDesk.AddResultAsync(desk.OpenTab("A"), rows: new SortFails());
        item.Pane!.Model!.SelectCell(new GridCell(0, 0));

        var card = await desk.AskAsync("oranda.grid.sortAscending");
        await card.RunCommand.ExecuteAsync(null);

        Assert.Equal(-1, item.Pane.Model.SortColumn);
        Assert.False(card.IsFinished, card.Status);
        Assert.Contains(AssistantCommandText.NotSorted, card.Status, StringComparison.Ordinal);
    });

    /// <summary>「시작했습니다」 로 남은 카드도 나중에 앱이 거절하면 그 말로 바뀌고, 고친 뒤 다시 누를 수 있다.</summary>
    [Fact]
    public Task A_refusal_that_comes_late_reopens_the_card() => HeadlessHost.Run(async () =>
    {
        var later = new TaskCompletionSource();
        var card = new AssistantCommandCard("이 행 변경 이력", null, _ => Task.FromResult(new AssistantRunResult(AssistantRunStatus.Done, Running: true) { Pending = later.Task }));
        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal((AssistantCommandText.Started, true), (card.Status, card.IsFinished));

        later.SetException(new AssistantNotDoneException(ResultGridModel.SortBlockedNotice));
        await HeadlessHost.WaitUntil(() => !card.IsFinished);
        Assert.Contains(ResultGridModel.SortBlockedNotice, card.Status, StringComparison.Ordinal);
        Assert.True(card.RunCommand.CanExecute(null));
    });

    /// <summary>지켜보는 사이 스크롤로 이어 읽기가 실패해도 그 알림(DB 오류 글이 들어 있다)을 이 명령의 까닭으로 삼아 AI 에 보내지 않는다.</summary>
    [Fact]
    public Task A_paging_failure_meanwhile_is_not_the_reason_of_the_command() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var pane = (await ResultDesk.AddResultAsync(desk.OpenTab("A"))).Pane!;

        var paging = AssistantStartedWork.Watch("oranda.grid.toggleTextMode", pane)!;
        pane.Model!.ReportNotice(SqlResultPaneView.NextRowsFailed + "ORA-00942: EMP");
        await paging.Finish();

        var refused = AssistantStartedWork.Watch("oranda.grid.toggleTextMode", pane)!;
        pane.Model.ReportNotice("반영하지 않은 편집이 있습니다.");
        pane.Model.ReportNotice(SqlResultPaneView.NextRowsFailed + "ORA-00942: EMP");
        var ex = await Assert.ThrowsAsync<AssistantNotDoneException>(refused.Finish);
        Assert.DoesNotContain("ORA-", ex.Message, StringComparison.Ordinal);
    });

    /// <summary>다음 페이지를 읽다 실패하는 결과: 정렬은 남은 행을 모두 가져온 뒤에 하므로 되지 않는다.</summary>
    private sealed class SortFails : IResultSet
    {
        public IReadOnlyList<ResultColumn> Columns { get; } = [new(0, "EMPNO", "NUMBER", ColumnDataKind.Number)];

        public bool IsComplete => false;

        public long? KnownRowCount => null;

        public Task<ResultPage> GetPageAsync(int pageIndex, CancellationToken ct) => pageIndex == 0
            ? Task.FromResult(new ResultPage(0, 0, 1, [[1m]]) { IsLast = false })
            : throw new InvalidOperationException("ORA-01555");

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
