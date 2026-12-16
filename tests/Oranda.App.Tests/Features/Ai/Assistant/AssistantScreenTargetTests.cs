using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.LockMonitor;
using Oranda.App.Features.PlsqlEditor;
using Oranda.App.Features.PlsqlWorkspace;
using Oranda.App.Features.SessionMonitor;
using Oranda.App.Features.SqlMonitor;
using Oranda.App.Shell.Docking;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Shell;
using Oranda.Testing;
using static Oranda.App.Tests.Features.Ai.Assistant.AssistantCommandTests;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 대화에서 부른 모니터·실행 계획·튜닝 명령의 대상(설계 2026-12-16 ai-menu-help §3.2). 모니터 명령은 그 모니터에(뒤에 있으면 앞으로 가져와서),
/// 계획·튜닝 명령은 앞에 있는 문서에만 적용한다.
/// </summary>
[ResetUiLanguage]
[Collection("GridEditStatics")]
public class AssistantScreenTargetTests
{
    private static readonly string[] Areas = ["oranda.monitor.", "oranda.plan.", "oranda.tuning."];

    /// <summary>스스로 모니터를 열어 그 화면에만 동작하는 명령.</summary>
    private static readonly string[] Openers =
    [
        "oranda.monitor.locks", "oranda.monitor.sessions", "oranda.monitor.sql",
        "oranda.tuning.ashWaits", "oranda.tuning.awrHistory", "oranda.tuning.planControls", "oranda.tuning.recommend",
    ];

    /// <summary>활성 조건이 모두 참이라 남는 것은 대상의 조건뿐이게 한다.</summary>
    private static void AllowAll(ResultDesk desk)
    {
        foreach (var command in desk.Shell.Get<ICommandRegistry>().Commands.Where(c => Areas.Any(a => c.Id.StartsWith(a, StringComparison.Ordinal)) || c.Id == "oranda.exec.cancel"))
        {
            foreach (var word in (command.Enablement ?? string.Empty).Split([' ', '(', ')', '&', '|'], StringSplitOptions.RemoveEmptyEntries))
            {
                desk.Keys.Set(word.TrimStart('!'), !word.StartsWith('!'));
            }
        }
    }

    /// <summary>실제 명령 전부: 영역의 명령은 앞에 PL/SQL 문서가 있고 모니터가 열려 있지 않으면 돌지 않는다. 목록에 없어도 그렇다.</summary>
    [Fact]
    public Task No_command_of_these_areas_works_on_something_hidden() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        await ResultDesk.AddResultAsync(desk.OpenTab("A"));
        desk.OpenPlsql();
        var commands = desk.Shell.Get<ICommandRegistry>().Commands
            .Where(c => Areas.Any(a => c.Id.StartsWith(a, StringComparison.Ordinal)) || c.Id == "oranda.exec.cancel")
            .Where(c => AssistantCommandGrades.Grade(c.Id) != AssistantCommandGrade.UserOnly)
            .ToList();
        Assert.True(commands.Count >= 30, "명령이 이만큼은 있어야 한다: " + commands.Count);

        Assert.Equal(Openers, commands.Where(c => AssistantVisibleDocument.WhyNot(c, desk.Docking) is null).Select(c => c.Id).Order(StringComparer.Ordinal));

        var wrong = new List<string>();
        foreach (var command in commands.Where(c => !Openers.Contains(c.Id)))
        {
            AllowAll(desk);
            var output = await desk.Call(command.Id);
            if (output.ErrorCode != AgentErrorCodes.CommandDisabled)
            {
                wrong.Add(command.Id + ": " + (output.ErrorMessage ?? output.Result!.ToJsonString()));
            }
        }

        Assert.Empty(wrong);
        Assert.Empty(desk.Cards);
    });

    [Theory]
    [InlineData("oranda.monitor.somethingNew", SessionMonitorCommands.PanelId)]
    [InlineData("oranda.monitor.locks.somethingNew", LockMonitorCommands.PanelId)]
    [InlineData("oranda.plan.somethingNew", null)]
    [InlineData("oranda.tuning.somethingNew", null)]
    public Task A_new_command_of_these_areas_needs_its_screen_without_being_listed(string id, string? screen) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var command = new CommandDefinition { Id = id, Title = id, Category = CommandCategory.Monitor };
        desk.OpenTab("A");
        if (screen is null)
        {
            Assert.Null(AssistantVisibleDocument.WhyNot(command, desk.Docking));
            desk.OpenPlsql();
            Assert.Contains("「", AssistantVisibleDocument.WhyNot(command, desk.Docking), StringComparison.Ordinal);
            return;
        }

        Assert.NotNull(AssistantVisibleDocument.WhyNot(command, desk.Docking));
        desk.Docking.OpenDocument(screen);
        Assert.Null(AssistantVisibleDocument.WhyNot(command, desk.Docking));
    });

    /// <summary>어느 모니터의 명령인지는 활성 조건이 말한다: 세션 모니터가 앞에 있어도 SQL 모니터의 명령은 SQL 모니터에.</summary>
    [Theory]
    [InlineData("oranda.monitor.sqlSearch", "monitorSqlOpen")]
    [InlineData("oranda.monitor.sqlShowPlan", "monitorSqlSelected")]
    [InlineData("oranda.tuning.baselineScript", "monitorSqlSelected")]
    public Task Sql_monitor_commands_bring_the_sql_monitor_forward(string id, string key) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.OpenTab("A");
        var monitor = desk.Docking.OpenDocument(SqlMonitorCommands.PanelId)!;
        desk.Show(desk.Docking.OpenDocument(SessionMonitorCommands.PanelId)!);
        desk.Keys.Set("monitorSqlOpen", true);
        desk.Keys.Set(key, true);

        var output = await desk.Call(id);
        Assert.False(output.IsError, output.ErrorMessage);
        if (Text(output, "status") == "needs_user")
        {
            await Assert.IsType<AssistantCommandCard>(desk.Cards[^1]).RunCommand.ExecuteAsync(null);
        }

        Assert.Same(monitor, desk.Docking.ActiveDocument);
    });

    [Fact]
    public Task Lock_monitor_commands_act_on_the_lock_monitor_and_bring_it_forward() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var monitor = desk.Docking.OpenDocument(LockMonitorCommands.PanelId)!;
        var vm = Assert.IsType<LockMonitorViewModel>(monitor.Panel);
        desk.Show(desk.DocumentOf(desk.OpenTab("A")));
        desk.Keys.Set("lockMonitorOpen", true);
        var before = vm.AutoRefresh;

        var card = await desk.AskAsync(LockMonitorCommands.ToggleAutoRefresh, before ? "off" : "on");
        await card.RunCommand.ExecuteAsync(null);

        Assert.True(card.IsFinished, card.Status);
        Assert.Equal(!before, vm.AutoRefresh);
        Assert.Same(monitor, desk.Docking.ActiveDocument);
    });

    /// <summary>실행 취소는 앞에 있는 탭의 실행에만. 처리기는 SQL 문서가 앞이 아니면 지금 접속의 실행을 끊는데, 그것은 가려진 탭의 것일 수 있다.</summary>
    [Fact]
    public Task Cancel_needs_the_sql_tab_in_front() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.OpenTab("A");
        desk.Keys.Set("sessionBusy", true);
        Assert.Equal("done", Text(await desk.Call("oranda.exec.cancel"), "status"));

        desk.OpenPlsql();
        desk.Keys.Set("sessionBusy", true);
        var refused = await desk.Call("oranda.exec.cancel");
        AssertRefused(refused, AgentErrorCodes.CommandDisabled);
        Assert.Contains("「", refused.ErrorMessage, StringComparison.Ordinal);
    });

    /// <summary>컴파일 중인 PL/SQL 탭이 앞이면 다른 탭을 가져오라고 하지 않고 그 탭에서 멈추는 법을 말한다.</summary>
    [Fact]
    public Task Cancel_with_a_running_compile_in_front_points_to_its_own_button() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.OpenTab("A");
        var document = desk.OpenPlsql();
        var tab = document.Panel as PlsqlEditorViewModel ?? Assert.IsType<PlsqlWorkspaceViewModel>(document.Panel).ActiveTab!;
        desk.Keys.Set("sessionBusy", true);
        tab.IsCompiling = true;
        try
        {
            var refused = await desk.Call("oranda.exec.cancel");
            AssertRefused(refused, AgentErrorCodes.CommandDisabled);
            Assert.Contains("컴파일 취소", refused.ErrorMessage, StringComparison.Ordinal);
        }
        finally
        {
            tab.IsCompiling = false;
        }
    });

    /// <summary>앞에 있는 것의 SQL 을 쓰는 명령은 SQL 모니터에서도 되고, 그때 탭을 옮기지 않는다.</summary>
    [Fact]
    public Task Commands_on_the_sql_in_front_accept_the_sql_monitor_too() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var commands = desk.Shell.Get<ICommandRegistry>();
        var editor = desk.DocumentOf(desk.OpenTab("A"));
        string? WhyNot(string id) => AssistantVisibleDocument.WhyNot(commands.Find(id)!, desk.Docking);
        Assert.Null(WhyNot("oranda.tuning.report"));

        var monitor = desk.Docking.OpenDocument(SqlMonitorCommands.PanelId)!;
        desk.Show(monitor);
        Assert.Null(WhyNot("oranda.tuning.report"));
        Assert.Null(WhyNot("oranda.tuning.childCursors"));
        Assert.Contains($"「{ResultDesk.NameOf(editor)}」", WhyNot("oranda.tuning.stats") ?? string.Empty, StringComparison.Ordinal);

        desk.Show(desk.Docking.OpenDocument(LockMonitorCommands.PanelId)!);
        Assert.NotNull(WhyNot("oranda.tuning.report"));
    });

    /// <summary>
    /// MyBatis 문서에 쓰는 명령은 매퍼 탭이 다른 탭 뒤에 있으면 안 보이는 매퍼를 저장하거나 펼치지 않는다. 카드는 매퍼 작업 공간을 대상으로 붙잡는다.
    /// </summary>
    [Fact]
    public Task Mybatis_commands_need_the_mapper_in_front() => HeadlessHost.Run(async () =>
    {
        using var root = new TempDirectory("oranda-ai-mapper-");
        Directory.CreateDirectory(root);
        using var desk = await ResultDesk.OpenAsync();
        var mapper = await desk.OpenMapperAsync(root);
        var commands = desk.Shell.Get<ICommandRegistry>().Commands
            .Where(c => c.Enablement is { } e && e.Contains("mybatisDocActive", StringComparison.Ordinal) && !e.Contains("!mybatisDocActive", StringComparison.Ordinal) && !e.Contains("||", StringComparison.Ordinal))
            .ToList();
        Assert.True(commands.Count >= 8, string.Join(", ", commands.Select(c => c.Id)));
        var expand = await desk.AskAsync("oranda.mybatis.expandMapper");
        Assert.Equal("대상: " + ResultDesk.NameOf(mapper), expand.TargetText);

        desk.OpenPlsql();
        var menu = AssistantMenuCommands.From(desk.Shell.Services)!;
        Assert.All(commands, c => Assert.NotNull(menu.WhyNotUsable(menu.Find(c.Id)!)));
        var tabs = ResultDesk.Host.Tabs.Count;
        AssertRefused(await desk.Call("oranda.mybatis.expandMapper"), AgentErrorCodes.CommandDisabled);
        await expand.RunCommand.ExecuteAsync(null);
        Assert.False(expand.IsFinished);
        Assert.Contains($"「{ResultDesk.NameOf(mapper)}」 탭을 앞으로", expand.Status, StringComparison.Ordinal);
        Assert.Equal(tabs, ResultDesk.Host.Tabs.Count);

        desk.Show(mapper);
        await expand.RunCommand.ExecuteAsync(null);
        Assert.True(expand.IsFinished, expand.Status);
    });
}
