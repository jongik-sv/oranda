using Avalonia.Automation;
using Avalonia.Controls;
using Oranda.App.Features.Ai.Assistant.Buttons;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Localization;
using Oranda.App.Shell.Menus;
using Oranda.App.Tests.Features.Ai.External.Commands;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Shell;
using static Oranda.App.Tests.Features.Ai.Assistant.ButtonRig;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 도구 막대처럼 아이콘과 풍선 도움말만 있는 단추(설계 2026-12-18 wiki-app-tools-and-buttons C, 후속 1): 내장 메뉴 명령에 묶였으면
/// 앱의 명령 제목 표(<c>CommandTitles*.json</c>)에서 그 명령의 제목을 이름으로 쓴다. 단추의 글·도움말은 보지 않는다.
/// 실행 중에 사용자가 이름을 지은 명령(표에 없는 id)과 데이터 이름 단추는 여전히 목록에 없다.
/// </summary>
[ResetUiLanguage]
[Collection("GridEditStatics")] // 레지스트리 명령이 앱 전체의 문맥 키·처리기를 건드리지 않게 다른 명령 시험과 차례로 돈다
public class AssistantButtonCommandNameTests
{
    /// <summary>바로: 「DB 정보」(서버 사전만 읽는다).</summary>
    private const string DbInfo = "oranda.db.info";

    /// <summary>사용자만: 「세션 종료(KILL)…」.</summary>
    private const string KillSession = "oranda.monitor.killSession";

    /// <summary>확인: 「레이아웃 초기화」.</summary>
    private const string ResetLayout = AssistantMenuCommands.ResetLayout;

    private static readonly string[] Graded = [DbInfo, KillSession, ResetLayout];

    /// <summary>목록에 없어야 하는 이름: 사용자가 지은 명령 제목, 데이터 인자를 든 단추의 이름, 데이터 이름 단추, 그 내장 명령의 제목.</summary>
    private static readonly string[] NotListed = ["SCOTT 배치", "EMP_LIST.sql", "SCOTT_EMP.sql", "실행 이력"];

    [Fact]
    public Task A_toolbar_icon_button_goes_by_its_command_title_and_follows_the_command_grade() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        Assert.Equal(AssistantCommandGrade.Now, AssistantCommandGrades.Grade(DbInfo));
        Assert.Equal(AssistantCommandGrade.UserOnly, AssistantCommandGrades.Grade(KillSession));
        Assert.Equal(AssistantCommandGrade.Confirm, AssistantCommandGrades.Grade(ResetLayout));
        foreach (var id in Graded)
        {
            rig.Commands.Add(id);
            var title = StringCatalog.Get("ko", "Cmd." + id)!;
            Assert.False(UiLiterals.IsKnown(title), title); // 옛 길(UI 글)로는 이름이 없는 단추다
            Toolbar(rig, id, title + " (Ctrl+Alt+I)");
        }

        HeadlessHost.Settle(rig.Main);

        // 「세션 종료(KILL)…」 의 끝 「…」 는 뗀다. 사람만 누르는 단추도 목록에 있다(어디 있는지 말할 수 있게).
        var list = await rig.List();
        Assert.Equal(["DB 정보", "세션 종료(KILL)", "레이아웃 초기화"], Names(list));
        Assert.True(list.Result!["buttons"]![1]!["user_only"]!.GetValue<bool>());
        Assert.Null(list.Result!["buttons"]![0]!["user_only"]);

        var now = await rig.Press(" db  정보 ");
        Assert.Equal(AssistantStatus.Done, Field(now, "status"));
        await HeadlessHost.WaitUntil(() => rig.Commands.Handlers[DbInfo].Runs == 1);

        var kill = await rig.Press("세션 종료(KILL)");
        Assert.Equal((AgentErrorCodes.CommandDenied, PressButtonHandler.UserOnlyReason), (kill.ErrorCode, kill.ErrorMessage));
        Assert.Equal(0, rig.Commands.Handlers[KillSession].Runs);

        var reset = await rig.Press("레이아웃 초기화");
        Assert.Equal((AssistantStatus.NeedsUser, "card"), (Field(reset, "status"), Field(reset, "ask")));
        Assert.Equal(0, rig.Commands.Handlers[ResetLayout].Runs);
        var card = Assert.IsType<AssistantCommandCard>(Assert.Single(rig.Cards));
        await card.RunCommand.ExecuteAsync(null);
        await HeadlessHost.WaitUntil(() => rig.Commands.Handlers[ResetLayout].Runs == 1);
        rig.AssertNoDataLeft();
    });

    /// <summary>영어 화면이면 영어 명령 제목으로 나간다(메뉴와 같은 글).</summary>
    [Fact]
    public Task In_english_a_toolbar_button_goes_by_the_english_command_title() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        LiteralTranslator.Install(new Oranda.App.Shell.ShellText(language: "en"));
        rig.Commands.Add(DbInfo);
        rig.Commands.Add(KillSession);
        Toolbar(rig, DbInfo, "DB 정보");
        Toolbar(rig, KillSession, "세션 종료(KILL)…");
        HeadlessHost.Settle(rig.Main);

        Assert.Equal(["Database Info", "Kill Session (KILL)"], Names(await rig.List()));
        Assert.Equal(AssistantStatus.Done, Field(await rig.Press("database info"), "status"));
    });

    /// <summary>
    /// 실행 중에 등록한 명령(사용자가 제목을 지은 배치·외부 도구 같은 것)은 앱의 제목 표에 없다: 단추의 글·도움말이 무엇이든 목록에 없고 누를 수 없다.
    /// 내장 명령이라도 데이터를 인자로 넘기는 단추(최근 파일 한 줄 같은)와 명령 없는 데이터 이름 단추도 그대로 목록에 없다.
    /// </summary>
    [Fact]
    public Task Buttons_bound_to_user_titled_commands_or_carrying_data_are_not_listed() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        const string runtime = "oranda.user.batch.EMP_LIST";
        var handler = new Counting();
        using var registration = rig.Commands.Registry.Register(new CommandDefinition { Id = runtime, Title = "SCOTT 배치", Category = CommandCategory.Tools }, handler);
        Assert.Null(StringCatalog.Get("ko", "Cmd." + runtime));
        Toolbar(rig, runtime, "SCOTT 배치");
        var withData = Toolbar(rig, CommandIds.History, "EMP_LIST.sql");
        withData.CommandParameter = "EMP_LIST.sql";
        AutomationProperties.SetName(withData, "EMP_LIST.sql");
        rig.Add("SCOTT_EMP.sql");
        HeadlessHost.Settle(rig.Main);

        Assert.Empty(Names(await rig.List()));
        foreach (var name in NotListed)
        {
            Assert.NotNull((await rig.Press(name)).ErrorCode);
        }

        Assert.Equal(0, handler.Runs);
        Assert.Equal(0, rig.Commands.Handlers[CommandIds.History].Runs);
        Assert.Empty(rig.Cards);
        rig.AssertNoDataLeft();
    });

    /// <summary>주 도구 막대(<c>MenuControls.BuildToolbarItems</c>)처럼: 아이콘만 그리고, 이름은 자동화 이름·풍선 도움말(단축키 붙음)에 있다.</summary>
    private static Button Toolbar(ButtonRig rig, string id, string tip)
    {
        var button = new Button
        {
            Content = new Border { Width = 14, Height = 14 },
            Command = new RegistryCommand(id, rig.Commands.Registry, rig.Commands.Keys),
            Classes = { "toolbar", "toolbar-icon" },
        };
        AutomationProperties.SetName(button, tip);
        ToolTip.SetTip(button, tip);
        rig.Panel.Children.Add(button);
        return button;
    }
}
