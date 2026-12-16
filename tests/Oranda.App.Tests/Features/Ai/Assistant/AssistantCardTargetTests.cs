using Avalonia.Controls;
using Avalonia.VisualTree;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.Execution;
using Oranda.App.Features.HistoryScripts;
using Oranda.App.Features.LockMonitor;
using Oranda.App.Features.SchemaBrowser;
using Oranda.App.Features.SessionMonitor;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Tests.Features.GridEdit;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Execution;
using Oranda.Core.Metadata;
using Oranda.Core.Shell;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 확인 카드는 대상을 밝히고 붙잡는다(설계 2026-12-16 ai-menu-help §3.3): 누를 때 대상이 앞에 없거나 사라졌으면 다른 것에 실행하지 않고 할 일을 말한다.
/// </summary>
[ResetUiLanguage]
[Collection("GridEditStatics")]
public class AssistantCardTargetTests
{
    /// <summary>대상이 하나뿐이거나 열린 것 전부인 명령. 여기 없는 확인 명령은 카드가 대상을 밝혀야 한다.</summary>
    private static readonly string[] NoTarget =
    [
        "oranda.file.closeAll", "oranda.file.saveAll",
        "oranda.tools.keymapPreset.default", "oranda.tools.keymapPreset.orange5", "oranda.tools.keymapPreset.plsqldev", "oranda.tools.keymapPreset.sqldev",
        "oranda.view.resetLayout",
        "oranda.exec.toggleBlankLineDelimiter", "oranda.exec.errorModeAsk", "oranda.exec.errorModeContinue", "oranda.exec.errorModeStop", // 모든 탭에 적용된다(카드의 알림이 말한다)
    ];

    /// <summary>실제 명령 전부: 확인 등급이면 어느 화면이 앞이든 실행할 수 있는 자리에서 대상을 안다.</summary>
    [Fact]
    public Task Every_confirm_command_knows_its_target() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        await desk.ConnectAsync("a");
        await ResultDesk.AddResultAsync(desk.OpenTab("A"));
        var sql = desk.Docking.ActiveDocument!;
        desk.Docking.OpenDocument(SessionMonitorCommands.PanelId);
        desk.Docking.OpenDocument(LockMonitorCommands.PanelId);
        desk.Docking.OpenDocument(Oranda.App.Features.SqlMonitor.SqlMonitorCommands.PanelId);
        var plsql = desk.OpenPlsql();

        var unknown = new List<string>();
        foreach (var command in desk.Shell.Get<ICommandRegistry>().Commands.Where(c => AssistantCommandGrades.Grade(c.Id) == AssistantCommandGrade.Confirm))
        {
            var seen = false;
            foreach (var front in new[] { sql, plsql })
            {
                desk.Show(front);
                seen |= AssistantVisibleDocument.TargetOf(command, desk.Docking, desk.Shell.Services) is { Name.Length: > 0 };
            }

            if (!seen)
            {
                unknown.Add(command.Id);
            }
        }

        // 준비가 더 있어야 대상이 생기는 명령: 끊긴 접속(Reconnect_names_the_connection…), MyBatis 문서.
        string[] needsMore = ["oranda.conn.reconnect", "oranda.mybatis.expandMapper", "oranda.mybatis.save"];
        Assert.Equal(NoTarget.Concat(needsMore).Order(StringComparer.Ordinal), unknown.Order(StringComparer.Ordinal));
    });

    /// <summary>A 탭에서 부탁한 카드를 B 탭에서 누르면 B 에 실행하지 않는다.</summary>
    [Fact]
    public Task A_card_made_on_one_tab_does_not_run_on_another() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var a = desk.OpenTab("A");
        var aResult = await ResultDesk.AddResultAsync(a);
        var close = await desk.AskAsync("oranda.grid.closeResultTab");
        Assert.Equal("대상: 기본 / A / 결과 1", close.TargetText);

        var b = desk.OpenTab("B");
        var bResult = await ResultDesk.AddResultAsync(b);
        await close.RunCommand.ExecuteAsync(null);

        Assert.False(close.IsFinished);
        Assert.Contains("「A」 탭을 앞으로", close.Status, StringComparison.Ordinal);
        Assert.Equal((1, 1), (Count(a), Count(b)));
        Assert.NotSame(aResult, bResult);

        ResultDesk.Host.Active = a;
        HeadlessHost.Pump(6);
        await close.RunCommand.ExecuteAsync(null);
        Assert.True(close.IsFinished, close.Status);
        HeadlessHost.Pump(4);
        Assert.Equal((0, 1), (Count(a), Count(b)));
    });

    private static int Count(SqlEditorViewModel tab) => ((ResultTabsViewModel)tab.ResultPane!).Tabs.Count;

    /// <summary>같은 SQL 탭에서 다른 결과를 고르면 그 결과 탭의 이름을, 결과가 닫혔으면 닫혔다고 말한다.</summary>
    [Fact]
    public Task Another_result_of_the_same_tab_is_not_the_target() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var tab = desk.OpenTab("A");
        var first = await ResultDesk.AddResultAsync(tab, "결과 1");
        var card = await desk.AskAsync("oranda.grid.closeResultTab");
        var second = await ResultDesk.AddResultAsync(tab, "결과 2");
        Assert.NotSame(first, second);

        await card.RunCommand.ExecuteAsync(null);
        Assert.Contains("「결과 1」 탭을 앞으로", card.Status, StringComparison.Ordinal);
        Assert.Equal(2, Count(tab));

        ((ResultTabsViewModel)tab.ResultPane!).Tabs.Remove(first);
        HeadlessHost.Pump(4);
        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal(AssistantCommandText.F(AssistantCommandText.NotRun, AssistantCommandText.TargetGone), card.Status);
        Assert.False(card.IsFinished);
        Assert.Same(second, Assert.Single(((ResultTabsViewModel)tab.ResultPane!).Tabs));
    });

    /// <summary>탭 닫기: 카드를 남긴 뒤 다른 탭으로 옮겼으면 그 탭을 닫지 않는다.</summary>
    [Fact]
    public Task Closing_a_tab_closes_only_the_tab_on_the_card() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var a = desk.OpenTab("A");
        a.MarkSaved();
        var document = desk.DocumentOf(a);
        var card = await desk.AskAsync("oranda.file.close");
        Assert.Equal("대상: 기본 / A", card.TargetText);

        var monitor = desk.Docking.OpenDocument(SessionMonitorCommands.PanelId)!;
        desk.Show(monitor);
        await card.RunCommand.ExecuteAsync(null);
        Assert.Contains("「기본 / A」 탭을 앞으로", card.Status, StringComparison.Ordinal);
        Assert.Contains(monitor, desk.Docking.Documents);
        Assert.Contains(a, ResultDesk.Host.Tabs);

        desk.Show(document);
        await card.RunCommand.ExecuteAsync(null);
        Assert.True(card.IsFinished, card.Status);
        Assert.DoesNotContain(a, ResultDesk.Host.Tabs);
    });

    /// <summary>모니터 명령의 대상은 그 모니터다: 다른 탭이 앞이어도 그대로 실행하고, 닫았다 다시 연 것은 다른 화면이다.</summary>
    [Fact]
    public Task A_monitor_card_keeps_its_monitor() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var monitor = desk.Docking.OpenDocument(LockMonitorCommands.PanelId)!;
        desk.Keys.Set("lockMonitorOpen", true);
        var card = await desk.AskAsync(LockMonitorCommands.ExportCsv);
        Assert.Equal("대상: " + monitor.Title, card.TargetText);

        desk.Docking.CloseDocument(monitor);
        HeadlessHost.Pump(4);
        Assert.NotSame(monitor, desk.Docking.OpenDocument(LockMonitorCommands.PanelId));
        desk.Keys.Set("lockMonitorOpen", true);
        await card.RunCommand.ExecuteAsync(null);

        Assert.False(card.IsFinished);
        Assert.Contains(AssistantCommandText.TargetGone, card.Status, StringComparison.Ordinal);
    });

    // ---- 접속 ----

    /// <summary>접속 끊기: 접속의 이름과 세션이 모두 닫힌다는 것을 밝히고, 보이는 접속이 바뀌었으면 그것을 끊지 않는다.</summary>
    [Fact]
    public Task Disconnect_names_the_connection_and_never_closes_another_one() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var first = await desk.ConnectAsync("a");
        var tabA = desk.OpenTab("A");
        Assert.Same(first, desk.Router.SessionFor(tabA));
        desk.Keys.Set("hasSession", true);
        var card = await desk.AskAsync("oranda.conn.disconnect");
        Assert.Equal("대상: " + desk.Router.LabelOf(first), card.TargetText);
        Assert.Equal(AssistantCommandText.F(AssistantCommandText.DisconnectsAll, 1), card.Note);

        var tabB = desk.OpenTab("B");
        var second = await desk.ConnectAsync("b");
        Assert.Same(second, desk.Router.ShownSession);
        desk.Keys.Set("hasSession", true);
        await card.RunCommand.ExecuteAsync(null);

        Assert.False(card.IsFinished);
        Assert.Equal([first, second], desk.Connections.Sessions);
        Assert.NotSame(tabA, tabB);

        await desk.Connections.DisconnectAsync(first, default);
        HeadlessHost.Pump(4);
        await card.RunCommand.ExecuteAsync(null);
        Assert.Contains(AssistantCommandText.TargetGone, card.Status, StringComparison.Ordinal);
        Assert.Equal([second], desk.Connections.Sessions);
    });

    [Fact]
    public Task Disconnect_runs_on_the_connection_of_the_card() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        await desk.ConnectAsync("a");
        desk.OpenTab("A");
        desk.Keys.Set("hasSession", true);
        var card = await desk.AskAsync("oranda.conn.disconnect");
        await card.RunCommand.ExecuteAsync(null);
        Assert.True(card.IsFinished, card.Status);
        Assert.Empty(desk.Connections.Sessions);
    });

    /// <summary>작업 공간이 따로 연 세션이면 그것만 닫힌다: 카드도 그렇게 말한다.</summary>
    [Fact]
    public Task Disconnecting_an_extra_session_says_only_that_one_closes() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var first = await desk.ConnectAsync("a");
        desk.OpenTab("A");
        var extra = await desk.Router.NewSessionAsync();
        HeadlessHost.Pump(6);
        Assert.Same(extra, desk.Router.ShownSession);
        desk.Keys.Set("hasSession", true);

        var card = await desk.AskAsync("oranda.conn.disconnect");
        Assert.Equal((AssistantCommandText.DisconnectsOne, "대상: " + desk.Router.LabelOf(extra!)), (card.Note, card.TargetText));
        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal([first], desk.Connections.Sessions);
    });

    /// <summary>실행 통계는 세션에 켠다: 카드가 그 접속을 밝히고, 다른 접속으로 바꿨으면 그 접속에는 보내지 않는다.</summary>
    [Fact]
    public Task A_statistics_card_keeps_its_connection() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var a = await desk.ConnectAsync("a");
        desk.OpenTab("A");
        var sent = new List<string>();
        desk.Shell.Services.AddInstance<IExecutionService>(new GridEditTests.RecordingExecution
        {
            Gate = (session, statement, _, _) =>
            {
                sent.Add(session.Profile.Name + ": " + statement.Text);
                return Task.FromResult(ExecutionStatus.Succeeded);
            },
        });
        var before = HistoryScriptsCommands.StatisticsEnabled;
        try
        {
            var card = await desk.AskAsync("oranda.exec.toggleStatistics", "on");
            Assert.Equal(("대상: " + desk.Router.LabelOf(a), AssistantCommandText.StateUnknown), (card.TargetText, card.Note));

            var b = await desk.ConnectAsync("b");
            await desk.Router.SelectAsync(b);
            HeadlessHost.Pump(6);
            await card.RunCommand.ExecuteAsync(null);
            Assert.False(card.IsFinished, card.Status);
            Assert.Empty(sent);
            Assert.Equal(before, HistoryScriptsCommands.StatisticsEnabled);

            await desk.Router.SelectAsync(a);
            HeadlessHost.Pump(6);
            await card.RunCommand.ExecuteAsync(null);
            Assert.True(card.IsFinished, card.Status);
            Assert.Equal(["a: SET STATISTICS " + (before ? "OFF" : "ON")], sent);
        }
        finally
        {
            if (HistoryScriptsCommands.StatisticsEnabled != before)
            {
                HistoryScriptsCommands.ToggleStatistics();
            }
        }
    });

    /// <summary>끊긴 접속에 다시 붙기: 카드가 그 접속을 밝히고, 그 사이 다른 탭을 앞에 두었으면 그 탭의 접속에 붙지 않는다.</summary>
    [Fact]
    public Task Reconnect_names_the_connection_and_never_opens_another_one() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var a = await desk.ConnectAsync("a"); // 접속하면 활성 탭이 그 접속에 묶인다: 둘 다 연 뒤 탭을 묶는다
        var b = await desk.ConnectAsync("b");
        var tabA = desk.OpenTab("A");
        tabA.ConnectionProfileId = a.Profile.Id;
        var tabB = desk.OpenTab("B");
        tabB.ConnectionProfileId = b.Profile.Id;
        await desk.Connections.DisconnectAsync(a, default);
        await desk.Connections.DisconnectAsync(b, default);
        ResultDesk.Host.Active = tabA;
        HeadlessHost.Pump(6);
        desk.Keys.Set("sessionBroken", true);
        Assert.Equal(a.Profile.Id, ConnectionManagerCommands.ReconnectTarget(desk.Router));

        var card = await desk.AskAsync("oranda.conn.reconnect");
        Assert.Equal("대상: a", card.TargetText);

        ResultDesk.Host.Active = tabB;
        HeadlessHost.Pump(6);
        desk.Keys.Set("sessionBroken", true);
        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal((AssistantCommandText.F(AssistantCommandText.NotRun, AssistantCommandText.TargetConnectionChanged), false), (card.Status, card.IsFinished));
        Assert.Empty(desk.Connections.Sessions);

        // 사람이 먼저 다시 접속했으면 바꾸라고 하지 않고 이미 열려 있다고 말한다.
        var again = await desk.Connections.ConnectAsync(a.Profile, "pw", default);
        Assert.True(again.IsConnected, again.Message);
        HeadlessHost.Pump(6);
        desk.Keys.Set("sessionBroken", true);
        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal(AssistantCommandText.F(AssistantCommandText.NotRun, AssistantCommandText.TargetConnected), card.Status);
        Assert.Equal([again.Session!], desk.Connections.Sessions);
    });

    // ---- 고른 객체 ----

    /// <summary>고른 객체에 하는 명령 가운데 지금 카드로 묻는 것은 없다(통계 보기는 바로 연다). 생기면 카드가 고른 객체를 지키도록 카드의 길을 곧바로 부른다.</summary>
    [Fact]
    public Task A_card_for_the_selected_object_does_not_run_on_another_object() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.Docking.ShowTool("oranda.panel.schemaBrowser");
        HeadlessHost.Settle(desk.Shell.Window);
        var browser = Assert.IsType<SchemaBrowserViewModel>(desk.Docking.CreatedToolPanel("oranda.panel.schemaBrowser"));
        static SchemaNode Table(string name) => new(null, SchemaNodeKind.Item, name) { Ref = new DbObjectRef("SCOTT", name, "TABLE") };
        browser.SelectedNode = Table("EMP");
        desk.Keys.Set("tableNodeSelected", true);
        const string stats = "oranda.schema.tableStats";
        var menu = AssistantMenuCommands.From(desk.Shell.Services)!;
        var target = menu.Target(menu.Find(stats)!);
        Assert.Equal("SCOTT.EMP", target?.Name);
        var card = new AssistantCommandCard("테이블 통계 보기", null, AssistantMenuCommands.OnConfirm(desk.Shell.Services, stats, null, stateKnown: true, target), target: target?.Name);

        browser.SelectedNode = Table("DEPT");
        desk.Keys.Set("tableNodeSelected", true);
        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal(AssistantCommandText.F(AssistantCommandText.NotRun, AssistantCommandText.TargetNodeChanged), card.Status);
        Assert.DoesNotContain(desk.Docking.Documents, d => d.Panel is Oranda.App.Features.Tuning.Stats.TableStatsViewModel);

        browser.SelectedNode = Table("EMP"); // 트리를 다시 그려 노드가 새것이어도 같은 객체다
        desk.Keys.Set("tableNodeSelected", true);
        await card.RunCommand.ExecuteAsync(null);
        Assert.True(card.IsFinished, card.Status);
    });

    // ---- 모양 ----

    [Fact]
    public Task The_card_shows_its_target() => HeadlessHost.Run(() =>
    {
        static AssistantCommandCard Card(string? target) => new("결과 탭 닫기", null, _ => Task.FromResult(new AssistantRunResult(AssistantRunStatus.Done)), target: target);
        var chat = new AiChatViewModel();
        chat.BeginTurn("결과 닫아줘");
        chat.AddCard(Card("기본 / A / 결과 1"));
        chat.AddCard(Card(null));
        var window = new Window { Width = 460, Height = 760, Content = new AiChatView { DataContext = chat } };
        window.Show();
        try
        {
            HeadlessHost.Settle(window);
            var lines = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Name == "CommandCardTarget").Select(t => (t.Text, t.IsVisible)).ToList();
            Assert.Equal([("대상: 기본 / A / 결과 1", true), (null, false)], lines);
        }
        finally
        {
            window.Close();
        }
    });
}
