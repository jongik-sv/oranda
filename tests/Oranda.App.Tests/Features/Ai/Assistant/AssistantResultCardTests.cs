using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Execution;
using Oranda.App.Features.Localization;
using Oranda.App.Features.LockMonitor;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Shell;
using Oranda.App.Tests.Features.LockMonitor;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Grid;
using Oranda.Core.Sessions;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 결과에서 DB 를 다시 읽는 명령의 카드는 접속을, 고른 칸에 쓰는 명령의 카드는 그 칸을 밝히고 붙잡는다(설계 2026-12-16 ai-menu-help §3.3):
/// 부탁한 뒤 탭의 접속을 바꿨거나 다른 칸을 골랐으면 실행하지 않고 까닭을 말한다.
/// </summary>
[ResetUiLanguage]
[Collection("GridEditStatics")]
public class AssistantResultCardTests
{
    private const string Count = "oranda.grid.countRows";
    private const string FilterByValue = "oranda.grid.filterByValue";
    private const string FilterNullRows = "oranda.grid.filterNullRows";
    private const string SortAscending = "oranda.grid.sortAscending";
    private const string SortDescending = "oranda.grid.sortDescending";
    private const string AsOf = "oranda.grid.flashback.asOf";
    private const string History = "oranda.grid.flashback.history";

    private static readonly string CellMoved = AssistantCommandText.F(AssistantCommandText.NotRun, AssistantCommandText.TargetCellChanged);

    private static readonly string ConnectionMoved = AssistantCommandText.F(AssistantCommandText.NotRun, AssistantCommandText.TargetConnectionChanged);

    /// <summary>접속 a 의 탭 A 에 결과를 두고 첫 칸(EMPNO 의 1행)을 고른 화면. 실행한 조회를 「접속: 일」 로 적는다.</summary>
    private sealed class Queries : IDisposable
    {
        private readonly (Func<Oranda.Core.Execution.SqlStatement, CancellationToken, Task<long?>>?, Func<ResultFilterRequest, CancellationToken, Task<IResultSet>>?, Func<RelatedRowsRequest, CancellationToken, Task<RelatedRowsResult?>>?) _before =
            (ResultGridCommands.CountRows, ResultGridCommands.Filter, ResultGridCommands.OpenRelatedRows);

        private Queries(ResultDesk desk, ISession a, ResultTabItem result)
        {
            (Desk, A, Result) = (desk, a, result);
            ResultGridCommands.CountRows = (_, _) => Ran<long?>("count", 2);
            ResultGridCommands.Filter = (request, _) => Ran<IResultSet>("filter " + request.Where + string.Concat(request.Binds.Values.Select(b => " " + b.Value)), new ResultDesk.ThreeColumns());
            ResultGridCommands.OpenRelatedRows = (request, _) => Ran<RelatedRowsResult?>("related", null);
        }

        public static async Task<Queries> OpenAsync()
        {
            var desk = await ResultDesk.OpenAsync();
            var a = await desk.ConnectAsync("a");
            var result = await ResultDesk.AddResultAsync(desk.OpenTab("A"));
            desk.ClickCell(result);
            return new Queries(desk, a, result);
        }

        public ResultDesk Desk { get; }

        public ISession A { get; }

        public ResultTabItem Result { get; }

        public ResultGridModel Grid => Result.Pane!.Model!;

        public List<string> Log { get; } = [];

        /// <summary>앞에 있는 탭의 접속을 바꾼다(결과 탭은 그대로 남는다).</summary>
        public async Task UseAsync(ISession session)
        {
            await Desk.Router.SelectAsync(session);
            HeadlessHost.Pump(6);
            Assert.Same(session, ExecutionCommands.ActiveTabSession(Desk.Shell.Services));
            Desk.Keys.Set("hasSession", true);
        }

        public AssistantCommandTarget? Target(string id)
        {
            var menu = AssistantMenuCommands.From(Desk.Shell.Services)!;
            return menu.Target(menu.Find(id)!);
        }

        private Task<T> Ran<T>(string what, T value)
        {
            Log.Add(ExecutionCommands.ActiveTabSession(Desk.Shell.Services)?.Profile.Name + ": " + what);
            return Task.FromResult(value);
        }

        public void Dispose()
        {
            (ResultGridCommands.CountRows, ResultGridCommands.Filter, ResultGridCommands.OpenRelatedRows) = _before;
            Desk.Dispose();
        }
    }

    // ---- 접속 ----

    /// <summary>a 에서 부탁한 카드를 b 로 바꾼 뒤 눌러도 b 에서 돌지 않는다. 큰 결과의 정렬은 서버에 다시 조회할 수 있으므로 같이 붙잡는다.</summary>
    [Theory]
    [InlineData(Count, "")]
    [InlineData(FilterByValue, " / EMPNO 열 1행")]
    [InlineData("oranda.grid.filterExcludeValue", " / EMPNO 열 1행")]
    [InlineData(FilterNullRows, " / EMPNO 열")]
    [InlineData("oranda.grid.followForeignKey", " / EMPNO 열 1행")]
    [InlineData("oranda.grid.showReferencingRows", " / EMPNO 열 1행")]
    [InlineData(AsOf, "")]
    [InlineData(History, " / 1행")]
    [InlineData(SortAscending, " / EMPNO 열")]
    [InlineData(SortDescending, " / EMPNO 열")]
    public Task A_query_card_keeps_the_connection_it_was_asked_for(string id, string cell) => HeadlessHost.Run(async () =>
    {
        using var q = await Queries.OpenAsync();
        var card = await q.Desk.AskAsync(id);
        Assert.Equal("대상: 기본 / A / 결과 1" + cell + " · " + q.Desk.Router.LabelOf(q.A), card.TargetText);

        await q.UseAsync(await q.Desk.ConnectAsync("b"));
        await card.RunCommand.ExecuteAsync(null);
        HeadlessHost.Pump(6);

        Assert.Equal((ConnectionMoved, false), (card.Status, card.IsFinished));
        Assert.Empty(q.Log);
        Assert.Equal(-1, q.Grid.SortColumn);
        Assert.Contains(" · " + q.Desk.Router.LabelOf(q.Desk.Router.ShownSession!), q.Target(id)?.Name, StringComparison.Ordinal);
    });

    [Fact]
    public Task Back_on_the_connection_of_the_card_it_runs_there() => HeadlessHost.Run(async () =>
    {
        using var q = await Queries.OpenAsync();
        var card = await q.Desk.AskAsync(Count);
        var b = await q.Desk.ConnectAsync("b");
        await q.UseAsync(b);
        await card.RunCommand.ExecuteAsync(null);
        Assert.False(card.IsFinished);

        await q.UseAsync(q.A);
        await card.RunCommand.ExecuteAsync(null);
        HeadlessHost.Pump(6);
        Assert.True(card.IsFinished, card.Status);
        Assert.Equal(["a: count"], q.Log);
    });

    /// <summary>서버에서 정렬한 결과의 정렬을 풀면 다시 조회한다.</summary>
    [Fact]
    public Task Clearing_the_sort_keeps_the_connection_too() => HeadlessHost.Run(async () =>
    {
        using var q = await Queries.OpenAsync();
        await q.Grid.SortAsync(2, true);
        var card = await q.Desk.AskAsync("oranda.grid.clearSort");
        Assert.Equal("대상: 기본 / A / 결과 1 · " + q.Desk.Router.LabelOf(q.A), card.TargetText);

        await q.UseAsync(await q.Desk.ConnectAsync("b"));
        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal((ConnectionMoved, 2), (card.Status, q.Grid.SortColumn));
    });

    /// <summary>카드의 접속이 닫혔으면 바꾸라고 하지 않고 닫혔다고 말한다.</summary>
    [Fact]
    public Task A_closed_connection_is_said_to_be_gone() => HeadlessHost.Run(async () =>
    {
        using var q = await Queries.OpenAsync();
        var card = await q.Desk.AskAsync(Count);
        await q.UseAsync(await q.Desk.ConnectAsync("b"));
        await q.Desk.Connections.DisconnectAsync(q.A, default);
        HeadlessHost.Pump(6);

        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal(AssistantCommandText.F(AssistantCommandText.NotRun, AssistantCommandText.TargetGone), card.Status);
        Assert.Empty(q.Log);
    });

    /// <summary>편집 모드 결과의 「N분 전 값」 은 탭이 아니라 편집하는 접속에서 읽는다. 「변경 이력」 은 새 탭을 지금 탭의 접속으로 연다.</summary>
    [Fact]
    public Task An_edited_result_is_read_on_the_connection_that_edits_it() => HeadlessHost.Run(async () =>
    {
        using var q = await Queries.OpenAsync();
        var edit = await ResultDesk.EditAsync(q.Result);
        q.Result.EditSession = edit; // 앱에서는 실행 쪽이 결과 탭에 적어 둔다
        var (asOf, history) = (q.Target(AsOf), q.Target(History));
        Assert.EndsWith(" · " + q.Desk.Router.LabelOf(edit.Session), asOf!.Name, StringComparison.Ordinal);
        Assert.EndsWith(" · " + q.Desk.Router.LabelOf(q.A), history!.Name, StringComparison.Ordinal);

        await q.UseAsync(await q.Desk.ConnectAsync("b"));
        Assert.Null(AssistantCommandTarget.WhyMoved(asOf, q.Target(AsOf)));
        Assert.Equal(AssistantCommandText.TargetConnectionChanged, AssistantCommandTarget.WhyMoved(history, q.Target(History)));
    });

    /// <summary>DB 를 읽지 않거나 열어 둔 조회를 이어 읽는 명령은 접속을 바꿔도 같은 대상이다.</summary>
    [Theory]
    [InlineData("oranda.grid.closeResultTab")]
    [InlineData("oranda.grid.fetchAll")]
    public Task A_command_that_does_not_query_again_names_no_connection(string id) => HeadlessHost.Run(async () =>
    {
        using var q = await Queries.OpenAsync();
        var asked = q.Target(id);
        Assert.Equal("기본 / A / 결과 1", asked?.Name);
        await q.UseAsync(await q.Desk.ConnectAsync("b"));
        Assert.Null(AssistantCommandTarget.WhyMoved(asked, q.Target(id)));
    });

    // ---- 칸 ----

    /// <summary>카드를 남긴 뒤 다른 열이나 다른 행을 고르면 그 칸의 값으로 거르지 않는다. 카드의 칸을 다시 고르면 그 값으로 거른다.</summary>
    [Fact]
    public Task A_value_card_filters_only_by_the_cell_it_names() => HeadlessHost.Run(async () =>
    {
        using var q = await Queries.OpenAsync();
        var card = await q.Desk.AskAsync(FilterByValue);
        foreach (var other in new[] { new GridCell(0, 2), new GridCell(1, 0) })
        {
            q.Grid.SelectCell(other);
            await card.RunCommand.ExecuteAsync(null);
            Assert.Equal((CellMoved, false), (card.Status, card.IsFinished));
        }

        Assert.Empty(q.Log);
        q.Grid.SelectCell(new GridCell(0, 0));
        await card.RunCommand.ExecuteAsync(null);
        HeadlessHost.Pump(6);
        Assert.True(card.IsFinished, card.Status);
        var ran = Assert.Single(q.Log);
        Assert.Contains("EMPNO", ran, StringComparison.Ordinal);
    });

    /// <summary>정렬이나 열 숨기기로 화면의 자리가 달라지면 같은 자리가 아니라 같은 칸을 본다.</summary>
    [Fact]
    public Task The_cell_is_the_data_not_the_place_on_the_screen() => HeadlessHost.Run(async () =>
    {
        using var q = await Queries.OpenAsync();
        q.Grid.SelectCell(new GridCell(0, 1)); // DEPTNO 10, 첫 행
        var card = await q.Desk.AskAsync(FilterByValue);
        await q.Grid.SortAsync(0, true); // 그 행이 둘째로 내려간다
        q.Grid.HideColumn(0);
        HeadlessHost.Pump(4);

        q.Grid.SelectCell(new GridCell(0, 0)); // DEPTNO 20
        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal(CellMoved, card.Status);

        q.Grid.SelectCell(new GridCell(1, 0)); // DEPTNO 10
        await card.RunCommand.ExecuteAsync(null);
        HeadlessHost.Pump(6);
        Assert.True(card.IsFinished, card.Status);
        Assert.Single(q.Log);
    });

    /// <summary>열에만 쓰는 명령은 같은 열의 다른 행을 골라도 그대로다.</summary>
    [Fact]
    public Task A_column_card_runs_on_any_row_of_its_column() => HeadlessHost.Run(async () =>
    {
        using var q = await Queries.OpenAsync();
        var card = await q.Desk.AskAsync(SortDescending);
        q.Grid.SelectCell(new GridCell(0, 2));
        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal((CellMoved, -1), (card.Status, q.Grid.SortColumn));

        q.Grid.SelectCell(new GridCell(1, 0));
        await card.RunCommand.ExecuteAsync(null);
        Assert.True(card.IsFinished, card.Status);
        Assert.Equal((0, true), (q.Grid.SortColumn, q.Grid.SortDescending));
    });

    /// <summary>「잠긴 행」 도 고른 대기 세션과 모니터의 접속을 밝히고, 다른 세션을 골랐으면 그 세션의 행을 읽지 않는다.</summary>
    [Fact]
    public Task A_locked_row_card_keeps_the_waiting_session() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var locks = new LockHarness();
        locks.Vm.Keys = desk.Keys;
        desk.Show(desk.Docking.OpenDocument(LockMonitorCommands.PanelId, viewModel: locks.Vm)!);
        await locks.Vm.StartAsync();
        locks.Vm.SelectedKey = FakeLockMonitor.W1;
        HeadlessHost.Pump(6);

        var card = await desk.AskAsync(LockMonitorCommands.ShowLockedRow);
        Assert.Equal("대상: " + desk.Docking.ActiveDocument!.Title + " / " + LockText.Key(FakeLockMonitor.W1) + " · " + locks.Session.Profile.User + "@" + locks.Session.Profile.Name, card.TargetText);

        locks.Vm.SelectedKey = FakeLockMonitor.W3;
        HeadlessHost.Pump(6);
        var read = locks.Monitor.RowCalls;
        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal((AssistantCommandText.F(AssistantCommandText.NotRun, AssistantCommandText.TargetWaiterChanged), read), (card.Status, locks.Monitor.RowCalls));

        locks.Vm.SelectedKey = FakeLockMonitor.W1;
        HeadlessHost.Pump(6);
        await card.RunCommand.ExecuteAsync(null);
        Assert.True(card.IsFinished, card.Status);
    });

    [Fact]
    public Task An_english_card_names_the_cell_in_english() => HeadlessHost.Run(async () =>
    {
        using var q = await Queries.OpenAsync();
        LiteralTranslator.Install(new ShellText(language: "en"));
        Assert.Contains(" / column EMPNO, row 1 · ", q.Target(FilterByValue)?.Name, StringComparison.Ordinal);
        Assert.Contains(" / column EMPNO · ", q.Target(FilterNullRows)?.Name, StringComparison.Ordinal);
        Assert.Contains(" / row 1 · ", q.Target(History)?.Name, StringComparison.Ordinal);
    });
}
