using System.Text.Json.Nodes;
using Avalonia.Controls;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.External.Commands;
using Oranda.App.Features.Navigation;
using Oranda.App.Features.ObjectDetail;
using Oranda.App.Features.PlsqlEditor;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Features.SessionMonitor;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Features.Tuning;
using Oranda.App.Shell;
using Oranda.App.Shell.Menus;
using Oranda.App.Tests.Features.Ai.Assistant;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Composition;
using Oranda.Core.Shell;
using static Oranda.App.Tests.Features.PlsqlEditor.PlsqlEditorTests;

namespace Oranda.App.Tests.Shell;

/// <summary>
/// 메뉴(막대·툴바·오른쪽 클릭)와 외부 연결(orandactl·MCP)의 명령은 앞에 보이는 것에만 쓴다(<see cref="FrontCommandRegistry"/>).
/// 가려진 SQL 탭의 커서·결과, 뒤에 있는 모니터·튜닝 도우미에는 쓰지 않고 회색으로 두거나 거절한다.
/// </summary>
[ResetUiLanguage]
[Collection("GridEditStatics")]
public class FrontCommandTargetTests
{
    private static readonly string[] Areas = ["oranda.monitor.", "oranda.plan.", "oranda.tuning."];

    /// <summary>스스로 화면을 열어 그 화면에만 동작하는 명령: 앞에 무엇이 있든 쓸 수 있다.</summary>
    private static readonly string[] Openers =
    [
        "oranda.monitor.locks", "oranda.monitor.sessions", "oranda.monitor.sql",
        "oranda.tuning.ashWaits", "oranda.tuning.awrHistory", "oranda.tuning.planControls", "oranda.tuning.recommend",
    ];

    private static readonly AgentGrantView Grant = new("g1", [], DateTimeOffset.Now, DateTimeOffset.Now.AddHours(1), ["Claude Code"]);

    /// <summary>활성 조건이 모두 참이라 남는 것은 대상의 조건뿐이게 한다.</summary>
    private static void AllowAll(ResultDesk desk, IEnumerable<CommandDefinition> commands)
    {
        foreach (var command in commands)
        {
            foreach (var word in (command.Enablement ?? string.Empty).Split([' ', '(', ')', '&', '|'], StringSplitOptions.RemoveEmptyEntries))
            {
                desk.Keys.Set(word.TrimStart('!'), !word.StartsWith('!'));
            }
        }
    }

    private static List<CommandDefinition> AreaCommands(ResultDesk desk) =>
    [
        .. desk.Shell.Get<ICommandRegistry>().Commands
            .Where(c => Areas.Any(a => c.Id.StartsWith(a, StringComparison.Ordinal)) || c.Id == "oranda.exec.cancel"),
    ];

    private static FrontCommandRegistry Menu(ResultDesk desk) => new(desk.Shell.Get<ICommandRegistry>(), desk.Docking, named: true);

    private static MenuItem MenuCommand(ResultDesk desk, string top, string id)
    {
        var index = MenuModelBuilder.TopMenus.ToList().IndexOf(top);
        var menu = (MenuItem)desk.Shell.Window.Menus.ItemsSource!.Cast<object>().ElementAt(index);
        return All(menu).Single(i => i.Command is RegistryCommand c && c.CommandId == id);

        static IEnumerable<MenuItem> All(MenuItem m)
        {
            foreach (var item in m.ItemsSource!.Cast<object>().OfType<MenuItem>())
            {
                yield return item;
                if (item.ItemsSource is not null)
                {
                    foreach (var sub in All(item))
                    {
                        yield return sub;
                    }
                }
            }
        }
    }

    private static Task<AgentToolOutput> RunExternal(ResultDesk desk, string id, string? tab = null)
    {
        var args = new JsonObject { ["id"] = id };
        if (tab is not null)
        {
            args["tab"] = tab;
        }

        var handler = new RunCommandToolHandler(desk.Shell.Services)
        {
            OnUiThread = body => body(),
            Settle = () =>
            {
                HeadlessHost.Pump(4);
                return Task.CompletedTask;
            },
            StartWait = TimeSpan.FromSeconds(5),
        };
        return handler.ExecuteAsync(new AppToolInvocation(Grant, "Claude Code", args), CancellationToken.None).AsTask();
    }

    private static async Task<bool> ListedEnabled(ResultDesk desk, string id)
    {
        var output = await new ListCommandsToolHandler(desk.Shell.Services) { OnUiThread = body => body() }
            .ExecuteAsync(new AppToolInvocation(Grant, "Claude Code", []), CancellationToken.None);
        Assert.False(output.IsError, output.ErrorMessage);
        return (bool)output.Result!["commands"]!.AsArray().Single(c => (string?)c!["id"] == id)!["enabled"]!;
    }

    // ---- 결과 그리드 ----

    /// <summary>가려진 탭의 결과를 마지막으로 눌렀어도 메뉴의 결과 명령은 앞에 있는 탭의 결과에 쓴다. 앞에 있는 탭에 결과가 없으면 회색.</summary>
    [Fact]
    public Task Menu_result_commands_use_the_result_in_front_not_the_grid_clicked_last() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var hidden = await ResultDesk.AddResultAsync(desk.OpenTab("A"));
        desk.ClickCell(hidden);
        var front = desk.OpenTab("B");

        var copy = MenuCommand(desk, "result", "oranda.grid.copy");
        HeadlessHost.Pump(4);
        Assert.False(copy.Command!.CanExecute(null));
        Assert.Contains("조회 결과가 없습니다", ToolTip.GetTip(copy) as string, StringComparison.Ordinal);

        var shown = await ResultDesk.AddResultAsync(front);
        var model = shown.Pane!.Model!;
        Assert.False(Menu(desk).CanExecute("oranda.grid.copy", desk.Keys)); // 칸을 고르지 않았다(가려진 탭에서는 골랐다)
        model.SelectCell(new GridCell(0, 0));
        Assert.True(Menu(desk).CanExecute("oranda.grid.find", desk.Keys));

        var found = 0;
        var hiddenFound = 0;
        model.FindRequested += (_, _) => found++;
        hidden.Pane!.Model!.FindRequested += (_, _) => hiddenFound++;
        Assert.True(await Menu(desk).ExecuteAsync("oranda.grid.find", desk.Keys));
        Assert.Equal((1, 0), (found, hiddenFound));
        Assert.Same(model, ResultGridCommands.Active);
    });

    /// <summary>앞에 있는 객체 상세의 「데이터」 탭 그리드도 앞에 있는 문서의 결과다.</summary>
    [Fact]
    public Task Menu_result_commands_still_work_on_the_object_detail_data_grid_in_front() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var hidden = await ResultDesk.AddResultAsync(desk.OpenTab("A"));
        desk.ClickCell(hidden);
        var detail = new ObjectDetailViewModel();
        detail.Data.Pane.SetResult(new ResultDesk.ThreeColumns());
        await detail.Data.Pane.Model!.LoadFirstPageAsync();
        desk.Show(desk.Docking.OpenDocument(ObjectDetailCommandHandler.PanelId, detail, "EMP")!);

        Assert.False(Menu(desk).CanExecute("oranda.grid.find", desk.Keys)); // 「데이터」 탭이 골라져 있지 않다
        detail.IsDataSelected = true;
        Assert.True(Menu(desk).CanExecute("oranda.grid.find", desk.Keys));
        var found = 0;
        detail.Data.Pane.Model!.FindRequested += (_, _) => found++;
        Assert.True(await Menu(desk).ExecuteAsync("oranda.grid.find", desk.Keys));
        Assert.Equal(1, found);
        Assert.Same(detail.Data.Pane.Model, ResultGridCommands.Active);
    });

    // ---- 모니터·계획·튜닝 ----

    /// <summary>앞에 PL/SQL 문서가 있으면 모니터·계획·튜닝 명령은 메뉴에서 회색, 외부 연결은 거절한다. 스스로 화면을 여는 명령만 남는다.</summary>
    [Fact]
    public Task No_area_command_works_on_something_hidden_from_the_menu_or_outside() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        await ResultDesk.AddResultAsync(desk.OpenTab("A"));
        desk.Docking.OpenDocument(SessionMonitorCommands.PanelId);
        desk.OpenPlsql();
        var commands = AreaCommands(desk);
        Assert.True(commands.Count >= 30, "명령이 이만큼은 있어야 한다: " + commands.Count);
        AllowAll(desk, commands);

        var menu = Menu(desk);
        Assert.Equal(Openers, commands.Where(c => menu.CanExecute(c.Id, desk.Keys)).Select(c => c.Id).Order(StringComparer.Ordinal));

        var wrong = new List<string>();
        foreach (var command in commands.Where(c => !Openers.Contains(c.Id) && CommandGradeTable.Grade(c.Id) != CommandGrade.Deny))
        {
            AllowAll(desk, commands);
            var output = await RunExternal(desk, command.Id);
            if (output.ErrorCode != AgentErrorCodes.CommandDisabled || !output.ErrorMessage!.Contains("in front", StringComparison.Ordinal))
            {
                wrong.Add(command.Id + ": " + (output.ErrorMessage ?? output.Result!.ToJsonString()));
            }
        }

        Assert.Empty(wrong);

        // list_commands 의 enabled 도 같은 기준이다.
        AllowAll(desk, commands);
        Assert.False(await ListedEnabled(desk, "oranda.monitor.refresh"));
        Assert.True(await ListedEnabled(desk, "oranda.monitor.sessions"));
    });

    /// <summary>
    /// 외부 연결이 <c>tab</c> 으로 고른 탭은 다른 작업 공간에 있거나 PL/SQL 문서 뒤에 가려져 있어도 앞으로 가져와 그 탭에 쓴다.
    /// 앞에 있던 다른 탭(허가를 보지 않은 탭)에 쓰지 않는다.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task External_command_with_a_tab_runs_on_that_tab_brought_forward(bool plsqlInFront) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var named = desk.OpenTab("B");
        await desk.Shell.Get<ICommandRegistry>().ExecuteAsync("oranda.file.newWorkspace", desk.Keys);
        HeadlessHost.Pump(6);
        var other = desk.OpenTab("A");
        Assert.NotSame(desk.DocumentOf(named), desk.DocumentOf(other));
        if (plsqlInFront)
        {
            ResultDesk.Host.Active = named; // 이름으로 고른 탭이 활성인 채 PL/SQL 문서 뒤에 가려져 있다
            HeadlessHost.Pump(4);
            desk.OpenPlsql();
        }

        var output = await RunExternal(desk, "oranda.edit.fold", named.TabId.ToString());

        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Same(named, ResultDesk.Host.Active);
        Assert.Same(desk.DocumentOf(named), desk.Docking.ActiveDocument);
    });

    /// <summary>뒤에 있는 세션 모니터의 명령은 메뉴에서 회색이고 까닭을 말한다. 모니터를 앞으로 가져오면 메뉴가 다시 켜진다(문맥 키는 그대로여도).</summary>
    [Fact]
    public Task Menu_monitor_command_is_grey_while_the_monitor_is_behind_and_comes_back_in_front() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var editor = desk.DocumentOf(desk.OpenTab("A"));
        var monitor = desk.Docking.OpenDocument(SessionMonitorCommands.PanelId)!;
        desk.Keys.Set("monitorSessionOpen", true);
        desk.Show(editor);
        HeadlessHost.Pump(4);

        var refresh = MenuCommand(desk, "monitor", "oranda.monitor.refresh");
        Assert.False(refresh.Command!.CanExecute(null));
        Assert.Contains("세션 모니터", ToolTip.GetTip(refresh) as string, StringComparison.Ordinal);
        Assert.Null(AssistantVisibleDocument.WhyNot(desk.Shell.Get<ICommandRegistry>().Find("oranda.monitor.refresh")!, desk.Docking)); // 대화는 앞으로 가져와서 쓴다

        // 메뉴 항목은 CanExecuteChanged 를 받아야 다시 켜진다: 문맥 키가 그대로여도 앞에 있는 문서가 바뀌면 알린다.
        var raised = 0;
        refresh.Command.CanExecuteChanged += (_, _) => raised++;
        desk.Show(monitor);
        HeadlessHost.Pump(4);
        Assert.True(raised > 0);
        Assert.True(refresh.Command!.CanExecute(null));
        Assert.Null(ToolTip.GetTip(refresh));
    });

    /// <summary>튜닝 도우미 명령도 그 화면이 앞에 있을 때만 쓴다.</summary>
    [Fact]
    public Task Tuning_assistant_commands_need_the_assistant_in_front() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var editor = desk.DocumentOf(desk.OpenTab("A"));
        var assistant = desk.Docking.OpenDocument(TuningCommands.AssistantPanelId)!;
        var commands = desk.Shell.Get<ICommandRegistry>().Commands.Where(c => (c.Enablement ?? string.Empty).Contains("tuningAssistantOpen", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(commands);
        AllowAll(desk, commands);

        desk.Show(editor);
        Assert.All(commands, c => Assert.False(Menu(desk).CanExecute(c.Id, desk.Keys), c.Id));
        desk.Show(assistant);
        Assert.All(commands, c => Assert.True(Menu(desk).CanExecute(c.Id, desk.Keys), c.Id));
    });

    // ---- 이동 ----

    /// <summary>앞에 PL/SQL 문서가 있으면 정의로 이동·객체 정보·참조 찾기는 가려진 SQL 탭의 커서를 보지 않는다(단축키도).</summary>
    [Theory]
    [InlineData("oranda.nav.goToDefinition")]
    [InlineData("oranda.nav.describeObject")]
    [InlineData("oranda.nav.findReferences")]
    public Task Navigation_commands_do_not_read_the_hidden_sql_tab_behind_plsql(string id) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.OpenTab("A");
        var registry = desk.Shell.Get<ICommandRegistry>();
        Assert.True(registry.CanExecute(id, desk.Keys));
        Assert.True(Menu(desk).CanExecute(id, desk.Keys));

        desk.OpenPlsql();
        Assert.False(registry.CanExecute(id, desk.Keys));
        Assert.False(Menu(desk).CanExecute(id, desk.Keys));
        var output = await RunExternal(desk, id);
        Assert.Equal(AgentErrorCodes.CommandDisabled, output.ErrorCode);
    });

    /// <summary>앞에 PL/SQL 탭이 있으면 메뉴의 실행 명령은 가려진 SQL 탭의 문장을 돌리지 않는다(fix-targets 가 남긴 것, 2026-12-18).</summary>
    [Theory]
    [InlineData("oranda.exec.runStatement")]
    [InlineData("oranda.exec.runScript")]
    [InlineData("oranda.exec.runFromCursor")]
    [InlineData("oranda.exec.runToNewResultTab")]
    public Task Run_commands_from_the_menu_do_not_run_the_hidden_sql_tab_behind_plsql(string id) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.OpenTab("A");
        desk.Keys.Set("hasSession", true);
        Assert.True(Menu(desk).CanExecute(id, desk.Keys));

        desk.OpenPlsql();
        Assert.False(Menu(desk).CanExecute(id, desk.Keys));
        Assert.False(await Menu(desk).ExecuteAsync(id, desk.Keys));
    });

    // ---- 뒤로·앞으로 ----

    /// <summary>
    /// 뒤로·앞으로는 SQL 탭 위치 기록을 오가며 지금 SQL 탭의 커서를 「여기」 로 남긴다. 앞에 PL/SQL 탭이 있으면 메뉴는 회색이고 외부 연결은 「앞에 없다」 로 거절한다:
    /// 가려진 SQL 탭의 커서와 기록을 건드리지 않고 PL/SQL 탭이 앞에 남는다(앞으로 2026-12-18).
    /// </summary>
    [Theory]
    [InlineData("oranda.nav.back")]
    [InlineData("oranda.nav.forward")]
    public Task Back_and_forward_do_not_move_the_hidden_sql_tab_behind_plsql(string id) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var hidden = desk.OpenTab("A");
        using var history = await NavHistory.UseAsync(desk);
        history.Prepare(hidden, id);
        hidden.Select(3, 0);
        Assert.True(Menu(desk).CanExecute(id, desk.Keys)); // 앞에 SQL 탭이 있으면 쓴다

        var plsql = desk.OpenPlsql();
        Assert.False(desk.Shell.Get<ICommandRegistry>().CanExecute(id, desk.Keys)); // 단축키도(PL/SQL 편집기도 editorFocus 다)
        Assert.False(Menu(desk).CanExecute(id, desk.Keys));
        Assert.False(await Menu(desk).ExecuteAsync(id, desk.Keys));
        var output = await RunExternal(desk, id);
        HeadlessHost.Pump(4);

        Assert.Equal(AgentErrorCodes.CommandDisabled, output.ErrorCode);
        Assert.Contains("in front", output.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(3, hidden.CaretOffset);
        Assert.Equal((id == "oranda.nav.back", id == "oranda.nav.forward"), (history.Value.CanGoBack, history.Value.CanGoForward));
        Assert.Same(plsql, desk.Docking.ActiveDocument);
    });

    /// <summary>앞에 SQL 탭이 있으면 뒤로·앞으로는 그 탭에서 움직이고, 기록의 위치가 다른 작업 공간의 탭이면 그 탭을 앞으로 가져온다(탭을 바꾸는 것이 이 명령이 하는 일이다).</summary>
    [Fact]
    public Task Back_and_forward_from_the_sql_tab_in_front_move_and_bring_the_target_tab_forward() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var other = desk.OpenTab("B");
        await desk.Shell.Get<ICommandRegistry>().ExecuteAsync("oranda.file.newWorkspace", desk.Keys);
        HeadlessHost.Pump(6);
        var front = desk.OpenTab("A");
        Assert.NotSame(desk.DocumentOf(other), desk.DocumentOf(front));
        using var history = await NavHistory.UseAsync(desk);
        history.Value.Push(new EditorLocation(other, 10));
        front.Select(3, 0);

        Assert.True(await Menu(desk).ExecuteAsync("oranda.nav.back", desk.Keys));
        HeadlessHost.Pump(6);
        Assert.Same(other, ResultDesk.Host.Active);
        Assert.Same(desk.DocumentOf(other), desk.Docking.ActiveDocument);
        Assert.Equal(10, other.CaretOffset);

        var output = await RunExternal(desk, "oranda.nav.forward");
        HeadlessHost.Pump(6);
        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Same(front, ResultDesk.Host.Active);
        Assert.Same(desk.DocumentOf(front), desk.Docking.ActiveDocument);
        Assert.Equal(3, front.CaretOffset);
    });

    /// <summary>
    /// 뒤로·앞으로의 문맥 키는 앱의 배선(<see cref="NavigationWiring"/>)이 기록을 따라 켜고 끈다: 정의로 이동이 위치를 남기면 뒤로가 켜지고,
    /// 처음 자리로 돌아오면 뒤로는 꺼지고 앞으로가 켜진다. 기록에 든 탭을 닫으면 그 탭의 위치는 기록에서 빠진다(시험은 키를 직접 켜지 않는다).
    /// </summary>
    [Fact]
    public Task Back_and_forward_turn_on_and_off_with_the_history_the_app_records() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        const string Text = "WITH x AS (SELECT 1 FROM DUAL) SELECT * FROM x";
        var tab = ResultDesk.Host.OpenTextTab(Text, "A", null);
        HeadlessHost.Pump(6);
        using var history = await NavHistory.UseAsync(desk);
        var use = Text.LastIndexOf('x');
        tab.Select(use, 0);
        Assert.Equal((false, false), Enabled());

        Assert.True(await Menu(desk).ExecuteAsync("oranda.nav.goToDefinition", desk.Keys));
        HeadlessHost.Pump(4);
        Assert.NotEqual(use, tab.CaretOffset); // WITH 절의 x 로 갔다
        Assert.Equal((true, false), Enabled());

        Assert.True(await Menu(desk).ExecuteAsync("oranda.nav.back", desk.Keys));
        HeadlessHost.Pump(4);
        Assert.Equal(use, tab.CaretOffset);
        Assert.Equal((false, true), Enabled());

        Assert.True(await Menu(desk).ExecuteAsync("oranda.nav.forward", desk.Keys));
        HeadlessHost.Pump(4);
        Assert.Equal((true, false), Enabled());

        // 기록의 위치가 든 탭을 닫으면 돌아갈 곳이 없다.
        var other = desk.OpenTab("B");
        ResultDesk.Host.Close(tab);
        HeadlessHost.Pump(4);
        Assert.Same(other, ResultDesk.Host.Active);
        Assert.Equal((false, false), Enabled());

        (bool Back, bool Forward) Enabled() =>
            (Menu(desk).CanExecute("oranda.nav.back", desk.Keys), Menu(desk).CanExecute("oranda.nav.forward", desk.Keys));
    });

    /// <summary>
    /// 뒤로·앞으로 기록과 서비스를 이 시험의 것으로 바꾸고 끝나면 되돌린다. 문맥 키는 앱처럼 <see cref="NavigationWiring"/> 을 돌려 기록이 켜게 한다
    /// (배선은 지금 기록을 듣는다: 바꾼 뒤에 돌린다).
    /// </summary>
    private sealed class NavHistory : IDisposable
    {
        private readonly NavigationService _service = NavigationService.Current;
        private readonly NavigationHistory _history = NavigationHistory.Current;

        private NavHistory(ResultDesk desk)
        {
            NavigationHistory.Current = Value;
            NavigationService.Current = new NavigationService(desk.Shell.Services) { History = Value }; // 서비스는 만들 때의 SQL 편집기 호스트를 쥔다
        }

        public NavigationHistory Value { get; } = new();

        public static async Task<NavHistory> UseAsync(ResultDesk desk)
        {
            var history = new NavHistory(desk);
            await desk.Shell.Get<IEnumerable<IStartupTask>>().OfType<NavigationWiring>().Single().RunAsync(default);
            HeadlessHost.Pump(4); // 배선은 UI 스레드에 올려 건다
            return history;
        }

        /// <summary>뒤로면 돌아갈 위치, 앞으로면 다시 갈 위치 하나를 <paramref name="tab"/> 의 10 자리에 둔다.</summary>
        public void Prepare(SqlEditorViewModel tab, string id)
        {
            if (id == "oranda.nav.back")
            {
                Value.Push(new EditorLocation(tab, 10));
                return;
            }

            Value.Push(new EditorLocation(tab, 5));
            Assert.NotNull(Value.GoBack(new EditorLocation(tab, 10)));
        }

        public void Dispose()
        {
            NavigationService.Current = _service;
            NavigationHistory.Current = _history;
        }
    }

    // ---- 외부 연결의 거절 글 ----

    /// <summary>
    /// 앞에 없어 거절한 외부 연결의 글은 화면 언어가 한국어여도 모두 영어다: 까닭 키와 영어 문장(탭 이름 없이). 메뉴의 까닭(툴팁·회색)은 지금처럼 화면 언어다.
    /// 관문이 오류 글을 300자에서 자르므로 가장 긴 까닭(필요한 종류 셋)도 그 안에 든다.
    /// </summary>
    [Fact]
    public Task External_refusals_for_what_is_not_in_front_are_english_while_the_menu_reason_stays_korean() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        Assert.False(Oranda.App.Features.Localization.LiteralTranslator.IsEnglish);
        var sql = desk.OpenTab("B");

        // 앞에 있는 SQL 탭에 보이는 결과가 없다.
        Assert.Equal("「B」 탭에 보이는 조회 결과가 없습니다. 먼저 조회를 실행하거나 결과 탭을 고르세요.", Menu(desk).WhyNot("oranda.grid.find"));
        AssertEnglish(await RunExternal(desk, "oranda.grid.find"), "no_visible_result", "the SQL editor in front shows no query result");

        // 그 종류의 탭이 하나도 없다.
        Assert.Equal("Lock 모니터 탭에서 쓰는 명령인데, 열린 탭이 없습니다.", Menu(desk).WhyNot("oranda.monitor.locks.refresh"));
        AssertEnglish(await RunExternal(desk, "oranda.monitor.locks.refresh"), "not_open", "no lock monitor is open");

        // 앞에 PL/SQL 탭이 있고 SQL 탭은 그 뒤에 있다. 필요한 종류가 셋인 명령이 가장 길다.
        desk.OpenPlsql();
        var behind = ResultDesk.NameOf(desk.DocumentOf(sql));
        Assert.Equal($"SQL 편집기·SQL 모니터·튜닝 도우미 탭에서 쓰는 명령입니다. 「{behind}」 탭을 앞으로 가져온 뒤 다시 하세요.", Menu(desk).WhyNot("oranda.tuning.report"));
        AssertEnglish(await RunExternal(desk, "oranda.tuning.report"), "not_in_front", "the SQL editor, SQL monitor or tuning assistant is not in front (the PL/SQL editor is)");
        Assert.Equal($"SQL 편집기 탭에서 쓰는 명령입니다. 「{behind}」 탭을 앞으로 가져온 뒤 다시 하세요.", Menu(desk).WhyNot("oranda.nav.goToDefinition"));
        AssertEnglish(await RunExternal(desk, "oranda.nav.goToDefinition"), "not_in_front", "the SQL editor is not in front (the PL/SQL editor is)");
    });

    /// <summary>
    /// 앱 안 대화(<c>run_menu_command</c>)도 앞 화면 규칙으로 거절하면 모델에게는 영어로 종류를 말하고 <c>reason:</c> 키를 붙인다. 이 도구에는 SQL 탭을 고르는 인자가 없어
    /// 사람에게 앞으로 가져와 달라고 하라고 한다. 사람만 하는 명령의 메뉴 자리는 화면에 보이는 이름 그대로다. 사람이 보는 확인 카드의 알림은 한국어 그대로다.
    /// </summary>
    [Fact]
    public Task In_app_chat_refusals_for_what_is_not_in_front_are_english_while_the_card_stays_korean() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        Assert.False(Oranda.App.Features.Localization.LiteralTranslator.IsEnglish);
        var sql = desk.OpenTab("B");

        AssertEnglish(await desk.Call("oranda.grid.find"), "no_visible_result", "the SQL editor in front shows no query result");
        AssertEnglish(await desk.Call("oranda.monitor.locks.refresh"), "not_open", "no lock monitor is open");

        await ResultDesk.AddResultAsync(sql);
        var card = await desk.AskAsync("oranda.grid.closeResultTab");
        var document = desk.OpenPlsql();

        var behind = await desk.Call("oranda.nav.goToDefinition");
        AssertEnglish(behind, "not_in_front", "the SQL editor is not in front (the PL/SQL editor is). Ask the user to bring it forward.");
        Assert.DoesNotContain("Pass tab", behind.ErrorMessage, StringComparison.Ordinal);

        // 사람만 하는 명령: 까닭은 영어, 메뉴 자리는 화면의 이름.
        Assert.Equal(AssistantCommandGrade.UserOnly, AssistantCommandGrades.Grade("oranda.format.document"));
        var userOnly = await desk.Call("oranda.format.document");
        Assert.Equal(AgentErrorCodes.CommandDisabled, userOnly.ErrorCode);
        Assert.Contains("the SQL editor is not in front (the PL/SQL editor is)", userOnly.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("(reason: not_in_front) Even then only the user may run it: menu ", userOnly.ErrorMessage, StringComparison.Ordinal);
        Assert.True(userOnly.ErrorMessage!.Length <= 300, $"{userOnly.ErrorMessage.Length}자: {userOnly.ErrorMessage}");

        // 앞에 있는 PL/SQL 탭이 컴파일 중이면 다른 탭을 가져오라고 하지 않고 그 탭의 컴파일 취소를 말한다.
        var plsql = document.Panel as PlsqlEditorViewModel ?? Assert.IsType<Oranda.App.Features.PlsqlWorkspace.PlsqlWorkspaceViewModel>(document.Panel).ActiveTab!;
        desk.Keys.Set("sessionBusy", true);
        plsql.IsCompiling = true;
        try
        {
            AssertEnglish(await desk.Call("oranda.exec.cancel"), "compile_running", "the PL/SQL editor in front is compiling");
        }
        finally
        {
            plsql.IsCompiling = false;
        }

        // 사람이 누른 카드의 알림은 화면 언어다.
        await card.RunCommand.ExecuteAsync(null);
        Assert.StartsWith("실행하지 않았습니다.", card.Status, StringComparison.Ordinal);
        Assert.Contains("앞으로", card.Status, StringComparison.Ordinal);
        Assert.False(card.IsFinished);
    });

    /// <summary>앞 화면 규칙의 거절이 에이전트가 읽는 영어 꼴이다: 그 까닭, <c>reason:</c> 키, 한글·낫표 없음, 게이트가 자르는 300자 안.</summary>
    private static void AssertEnglish(AgentToolOutput output, string key, string why)
    {
        Assert.Equal(AgentErrorCodes.CommandDisabled, output.ErrorCode);
        var text = output.ErrorMessage!;
        Assert.Contains("in front", text, StringComparison.Ordinal);
        Assert.Contains(why, text, StringComparison.Ordinal);
        Assert.Contains("reason: " + key, text, StringComparison.Ordinal);
        Assert.DoesNotContain(text, c => c is (>= '가' and <= '힣') or (>= 'ᄀ' and <= 'ᇿ') or (>= '㄰' and <= '㆏') or '「' or '」');
        Assert.True(text.Length <= 300, $"{text.Length}자: {text}");
    }

    // ---- 실행 취소 ----

    /// <summary>앞에 있는 PL/SQL 탭이 아무것도 돌리지 않으면 실행 취소는 가려진 SQL 탭의 실행을 끊지 않는다.</summary>
    [Fact]
    public Task Cancel_with_an_idle_plsql_tab_in_front_is_refused() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.OpenTab("A");
        desk.Keys.Set("sessionBusy", true); // 가려진 SQL 탭이 실행 중이다
        Assert.True(Menu(desk).CanExecute("oranda.exec.cancel", desk.Keys));

        desk.OpenPlsql();
        Assert.False(Menu(desk).CanExecute("oranda.exec.cancel", desk.Keys));
        Assert.False(await Menu(desk).ExecuteAsync("oranda.exec.cancel", desk.Keys));
        var output = await RunExternal(desk, "oranda.exec.cancel");
        Assert.Equal(AgentErrorCodes.CommandDisabled, output.ErrorCode);
        Assert.Contains("in front", output.ErrorMessage, StringComparison.Ordinal);
    });

    /// <summary>앞에 있는 PL/SQL 탭이 컴파일 중이면 메뉴의 실행 취소는 그 컴파일을 끊는다.</summary>
    [Fact]
    public Task Cancel_from_the_menu_stops_the_compile_of_the_plsql_tab_in_front() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.OpenTab("A");
        var exec = new FakeExec { BlockCreate = true };
        var tab = new PlsqlEditorViewModel(new FakeMeta { Source = "PROCEDURE p IS BEGIN\n  NULL;\nEND;\n" }, exec);
        Assert.True(await tab.OpenAsync(new FakeSession(), new Oranda.Core.Metadata.DbObjectRef("SCOTT", "P", "PROCEDURE")));
        desk.Show(Oranda.App.Features.PlsqlWorkspace.PlsqlWorkspaceRouter.Of(desk.Shell.Services)!.Place(tab)!);
        var compile = tab.CompileAsync();
        await exec.CreateStarted.Task.WaitAsync(TimeSpan.FromSeconds(60));
        desk.Keys.Set("sessionBusy", true);

        Assert.True(Menu(desk).CanExecute("oranda.exec.cancel", desk.Keys));
        Assert.True(await Menu(desk).ExecuteAsync("oranda.exec.cancel", desk.Keys));
        Assert.Equal(PlsqlCompileStatus.Cancelled, (await compile.WaitAsync(TimeSpan.FromSeconds(60))).Status);
        Assert.True(exec.CreateSawCancel);
    });
}
