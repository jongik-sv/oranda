using System.Text.Json.Nodes;
using Avalonia.Controls;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.External.Commands;
using Oranda.App.Features.ExecutionPlan;
using Oranda.App.Features.Localization;
using Oranda.App.Features.LockMonitor;
using Oranda.App.Features.PointCompare;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Features.Rollback;
using Oranda.App.Features.SchemaBrowser;
using Oranda.App.Shell;
using Oranda.App.Tests.Features.Ai.Assistant;
using Oranda.App.Tests.Features.LockMonitor;
using Oranda.App.Tests.Shell;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;
using Oranda.Core.Grid;
using Oranda.Core.Monitoring;
using Oranda.Core.Sessions;
using Oranda.Core.Shell;
using static Oranda.App.Tests.Features.Ai.Assistant.AssistantCommandTests;

namespace Oranda.App.Tests.Features.Ai.External.Commands;

/// <summary>
/// 바깥 에이전트의 <c>run_command</c> 는 앱이 하지 않았거나 실패한 명령을 「했다」 고 답하지 않는다(ai-menu-help 후속 「바깥 연결」).
/// 실제 셸에서 실제 처리기를 돌린다. 거절 글은 에이전트가 읽는 영어다.
/// </summary>
[ResetUiLanguage]
[Collection("GridEditStatics")]
public class CommandHonestRunTests
{
    private const string Browser = "oranda.panel.schemaBrowser";

    private static readonly AgentGrantView Grant = new("g1", [], DateTimeOffset.Now, DateTimeOffset.Now.AddHours(1), ["Claude Code"]);

    internal static RunCommandToolHandler External(IServiceProvider services, TimeSpan? confirmWait = null) => new(services)
    {
        OnUiThread = body => body(),
        Settle = () =>
        {
            HeadlessHost.Pump(4);
            return Task.CompletedTask;
        },
        StartWait = TimeSpan.FromSeconds(2),
        ConfirmWait = confirmWait ?? TimeSpan.FromSeconds(30),
        MayExecute = _ => true,
    };

    internal static async Task<AgentToolOutput> Run(ResultDesk desk, string id, string? tab = null)
    {
        var args = new JsonObject { [AppFields.Id] = id };
        if (tab is not null)
        {
            args[AppFields.Tab] = tab;
        }

        return await External(desk.Shell.Services).ExecuteAsync(new AppToolInvocation(Grant, "Claude Code", args), CancellationToken.None);
    }

    internal static string English(string korean) => LiteralTranslator.Table[korean];

    internal static void Refused(AgentToolOutput output, string code, string because)
    {
        AssertRefused(output, code);
        Assert.Contains(because, output.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Do not say it was done", output.ErrorMessage, StringComparison.Ordinal);
    }

    // ---- 처리기가 할 일이 없어 조용히 끝내던 명령 ----

    [Theory]
    [InlineData("oranda.plan.pinForCompare", PlanViewModel.NoPlanToPin)]
    [InlineData("oranda.plan.compare", PlanViewModel.NoPinnedPlan)]
    public Task Plan_commands_without_a_plan_are_refused_with_what_to_do_first(string id, string reason) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.OpenTab("A");
        PlanPanelViewModel.Instance?.Shared.Unpin();

        Refused(await Run(desk, id), AgentErrorCodes.CommandDisabled, English(reason));
    });

    [Theory]
    [InlineData("oranda.rollback.openScript", RollbackCommandHandler.NeedsGroup)]
    [InlineData("oranda.rollback.compare", PointCompareCommandHandler.NeedsJournalEntry)]
    public Task Rollback_commands_without_a_journal_entry_are_refused(string id, string reason) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.OpenTab("A");

        Refused(await Run(desk, id), AgentErrorCodes.CommandDisabled, English(reason));
    });

    /// <summary>처리기가 창을 찾지 못하면 여는 법을 남긴다. 고른 것이 없으면 고르라고 한다.</summary>
    [Theory]
    [InlineData("oranda.schema.refresh", SchemaBrowserCommands.BrowserClosed)]
    [InlineData("oranda.schema.filter", SchemaBrowserCommands.BrowserClosed)]
    [InlineData("oranda.schema.openDetail", SchemaBrowserCommands.BrowserClosed)]
    [InlineData("oranda.schema.tableSpec", SchemaBrowserCommands.BrowserClosed)]
    [InlineData("oranda.schema.newTableLike", SchemaBrowserCommands.BrowserClosed)]
    [InlineData("oranda.schema.toggleFavorite", SchemaBrowserCommands.BrowserClosed)]
    [InlineData("oranda.schema.newSqlWithSelect", SchemaBrowserCommands.BrowserClosed)]
    [InlineData("oranda.schema.reorderColumns", SchemaBrowserCommands.BrowserClosed)]
    public Task Schema_commands_say_how_to_open_a_closed_browser(string id, string reason) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.Docking.HideTool(Browser);
        HeadlessHost.Settle(desk.Shell.Window);
        Assert.Null(Oranda.App.Features.ObjectDetail.ObjectDetailCommandHandler.FindSchemaBrowser(desk.Shell.Services)); // 시험의 전제

        var keys = new CommandOutcomeKeys(FakeContextKeys.AllTrue);
        Assert.True(await desk.Shell.Get<ICommandRegistry>().ExecuteAsync(id, keys));

        Assert.Equal((reason, false), (keys.Reason, keys.HasFailed));
        Assert.Contains("Schema Browser", English(reason), StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("oranda.schema.tableSpec", SchemaBrowserCommands.NoTableSelected)]
    [InlineData("oranda.schema.newSqlWithSelect", SchemaBrowserCommands.NoTableSelected)]
    [InlineData("oranda.schema.reorderColumns", SchemaBrowserCommands.NoTableSelected)]
    [InlineData("oranda.schema.toggleFavorite", SchemaBrowserCommands.NoObjectSelected)]
    [InlineData("oranda.schema.openDetail", SchemaBrowserCommands.NoObjectSelected)]
    public Task Schema_commands_on_an_open_browser_without_a_selection_say_what_to_select(string id, string reason) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.Docking.ShowTool(Browser);
        HeadlessHost.Settle(desk.Shell.Window);
        Assert.NotNull(Oranda.App.Features.ObjectDetail.ObjectDetailCommandHandler.FindSchemaBrowser(desk.Shell.Services));

        var keys = new CommandOutcomeKeys(FakeContextKeys.AllTrue);
        Assert.True(await desk.Shell.Get<ICommandRegistry>().ExecuteAsync(id, keys));
        Assert.Equal(reason, keys.Reason);
    });

    // ---- 모달 창 ----

    /// <summary>모달 창이 떠 있으면 사람도 메뉴를 쓸 수 없다: 실행하지 않고, 탭도 옮기지 않는다. 창을 닫으면 된다.</summary>
    [Fact]
    public Task Nothing_runs_while_a_modal_window_is_open() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var first = desk.OpenTab("A");
        var front = desk.OpenTab("B");
        var dialog = new Window { Width = 200, Height = 100 };
        _ = dialog.ShowDialog(desk.Shell.Window);
        HeadlessHost.Pump(4);
        var results = desk.Docking.IsToolVisible("oranda.panel.results");

        var refused = await Run(desk, "oranda.window.toggleResultPane", first.TabId.ToString());

        Refused(refused, AgentErrorCodes.CommandDisabled, English(AssistantCommandText.ModalOpen));
        Assert.Same(front, ResultDesk.Host.Active);
        Assert.Equal(results, desk.Docking.IsToolVisible("oranda.panel.results"));

        dialog.Close();
        HeadlessHost.Pump(4);
        Assert.Null((await Run(desk, "oranda.window.toggleResultPane")).ErrorCode);
    });

    // ---- 연결 끊기의 확인 띠 ----

    /// <summary>띠는 끊을 접속의 이름(툴바 콤보의 이름)을 적는다. 받아들이기 전에 보이는 접속이 바뀌었으면 어느 것도 끊지 않는다.</summary>
    [Fact]
    public Task The_disconnect_band_names_the_connection_and_never_closes_another_one() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var first = await desk.ConnectAsync("DEV_EXAMPLE");
        var tabA = desk.OpenTab("A");
        desk.Keys.Set("hasSession", true);

        var pending = Run(desk, "oranda.conn.disconnect");
        var bar = Assert.IsType<Oranda.App.Features.Ai.External.Editor.AgentEditorBarViewModel>(tabA.AgentBar);
        Assert.Contains(desk.Router.LabelOf(first), bar.Detail, StringComparison.Ordinal);
        Assert.Contains("DEV_EXAMPLE", bar.Detail, StringComparison.Ordinal);

        desk.OpenTab("B");
        var second = await desk.ConnectAsync("TEST_EXAMPLE");
        Assert.Same(second, desk.Router.ShownSession); // 시험의 전제
        desk.Keys.Set("hasSession", true);
        await bar.AcceptCommand.ExecuteAsync(null);

        AssertRefused(await pending, AgentErrorCodes.CommandDisabled);
        Assert.Equal([first, second], desk.Connections.Sessions);
    });

    [Fact]
    public Task The_disconnect_band_closes_the_connection_it_named() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        await desk.ConnectAsync("DEV_EXAMPLE");
        var tab = desk.OpenTab("A");
        desk.Keys.Set("hasSession", true);

        var pending = Run(desk, "oranda.conn.disconnect");
        await tab.AgentBar!.AcceptCommand.ExecuteAsync(null);

        Assert.Equal("confirmed", (string?)((JsonObject)(await pending).Result!)["status"]);
        Assert.Empty(desk.Connections.Sessions);
    });

    // ---- 결과 그리드가 상태 줄에만 남기는 거절 ----

    [Theory]
    [InlineData("oranda.grid.toggleColumnFilter")]
    [InlineData("oranda.grid.clearLocalFilters")]
    public Task A_filter_the_app_refused_is_reported_in_its_words(string id) => HeadlessHost.Run(async () =>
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
        desk.ClickCell(item);

        Refused(await Run(desk, id), AgentErrorCodes.CommandDisabled, English(ResultGridModel.FilterBlockedNotice));
        Assert.True(pane.ColumnFilterEnabled);
    });

    /// <summary>정렬은 띠에서 받아들인 뒤에 실행한다. 앱이 거절하면(반영하지 않은 편집) 그 말로 답하고 정렬하지 않는다.</summary>
    [Fact]
    public Task A_sort_the_app_refused_after_the_band_is_reported_in_its_words() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var tab = desk.OpenTab("A");
        var item = await ResultDesk.AddResultAsync(tab);
        await ResultDesk.EditAsync(item, changed: true);
        desk.ClickCell(item);

        var pending = Run(desk, "oranda.grid.sortAscending");
        Assert.True(tab.AgentBar?.IsVisible); // 바로 정렬하지 않고 띠로 묻는다
        await tab.AgentBar!.AcceptCommand.ExecuteAsync(null);

        Refused(await pending, AgentErrorCodes.CommandDisabled, English(ResultGridModel.SortBlockedNotice));
        Assert.Equal(-1, item.Pane!.Model!.SortColumn);
    });

    // ---- 서버 오류로 끝난 새로 고침 ----

    [Fact]
    public Task A_refresh_the_server_failed_returns_an_error() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var server = await OpenLockMonitorAsync(desk);
        Assert.Equal("done", (string?)((JsonObject)(await Run(desk, LockMonitorCommands.Refresh)).Result!)["status"]);

        server.Fail = new InvalidOperationException("ORA-00942: table or view does not exist");
        var failed = await Run(desk, LockMonitorCommands.Refresh);

        Refused(failed, AgentErrorCodes.ToolFailed, English(NotDoneContext.RefreshFailed));
        Assert.DoesNotContain("ORA-", failed.ErrorMessage, StringComparison.Ordinal);
    });

    /// <summary>잠금 모니터를 열고(앱 안 대화와 같은 길) 가짜 서버를 돌려준다.</summary>
    internal static async Task<FakeLockMonitor> OpenLockMonitorAsync(ResultDesk desk)
    {
        var server = new FakeLockMonitor { Quiet = true };
        desk.Shell.Services.AddInstance<IMonitorService>(server);
        Assert.Equal("done", Text(await desk.Call(LockMonitorCommands.Open), "status"));
        var vm = (LockMonitorViewModel)desk.Docking.Documents.Single(d => d.Panel is LockMonitorViewModel).Panel;
        if (!vm.IsOpen)
        {
            vm.OpenSession = _ => Task.FromResult<ISession?>(new FakeLockSession(LockHarness.Server(LockHarness.Dba), new ConnectionProfile("a", "scott", "example.com:1521/FREEPDB1")));
            Assert.Equal("done", Text(await desk.Call(LockMonitorCommands.Open), "status"));
            HeadlessHost.Pump(4);
        }

        Assert.True(vm.IsOpen, vm.StatusText);
        return server;
    }
}
