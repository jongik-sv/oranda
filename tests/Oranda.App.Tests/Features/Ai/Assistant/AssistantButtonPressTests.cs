using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Oranda.App.Features.Ai.Assistant.Buttons;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Localization;
using Oranda.App.Shell.Menus;
using Oranda.App.Tests.Features.Ai.External.Commands;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using static Oranda.App.Tests.Features.Ai.Assistant.ButtonRig;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// <c>press_button</c>(설계 2026-12-18 wiki-app-tools-and-buttons C): 펼치기·접기만 바로, 다른 단추는 카드(대화상자가 있으면 그 위 확인 창)를 거치고,
/// 메뉴 명령에 묶인 단추는 그 명령의 등급. AI 는 자기 확인 창·카드를 누를 수 없다.
/// </summary>
[ResetUiLanguage]
[Collection("GridEditStatics")] // 레지스트리 명령이 앱 전체의 문맥 키·처리기를 건드리지 않게 다른 명령 시험과 차례로 돈다
public class AssistantButtonPressTests
{
    /// <summary>후보가 다섯을 넘는 단추 이름들.</summary>
    private static readonly string[] SevenNames = ["실행", "닫기", "다음", "저장", "찾기", "다시 시도", "확인"];

    // ---- 바로 ----

    [Theory]
    [InlineData("펼치기")]
    [InlineData("모두 접기")]
    public Task Expand_and_collapse_are_pressed_at_once(string name) => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var button = rig.Add(name);

        var output = await rig.Press(" " + name.ToUpperInvariant() + " ");

        Assert.Null(output.ErrorCode);
        Assert.Equal(AssistantStatus.Done, Field(output, "status"));
        Assert.Equal(name, Field(output, "button"));
        Assert.Empty(output.Result!["opened"]!.AsArray());
        Assert.Equal(1, rig.ClicksOf(button));
        Assert.Empty(rig.Cards);
        Assert.Equal("grade=now,status=done", output.AuditNote);
    });

    [Fact]
    public Task A_toggle_is_toggled_through_its_peer_and_reports_the_new_state() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var toggle = new ToggleButton { Content = "모두 펼치기", IsChecked = false };
        rig.Panel.Children.Add(toggle);
        HeadlessHost.Settle(rig.Main);

        var output = await rig.Press("모두 펼치기");

        Assert.True(toggle.IsChecked);
        Assert.Equal(("toggle", "on"), (Field(output, "kind"), Field(output, "state")));
    });

    /// <summary>누른 뒤 열린 창은 같은 규칙으로 이름을 보인다: UI 글 제목은 그대로, 데이터 제목은 「창 n」.</summary>
    [Theory]
    [InlineData("찾기", "찾기")]
    [InlineData("EMP_LIST - SCOTT", "창 2")]
    public Task Opened_windows_are_reported_by_their_ui_name(string title, string label) => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var button = rig.Add("펼치기");
        Window? opened = null;
        button.Click += (_, _) =>
        {
            opened = new Window { Title = title, Width = 200, Height = 100 };
            opened.Show(rig.Main);
        };

        var output = await rig.Press("펼치기");

        Assert.Equal([label], output.Result!["opened"]!.AsArray().Select(n => n!.GetValue<string>()));
        opened!.Close();
        rig.AssertNoDataLeft();
    });

    // ---- 카드 ----

    [Fact]
    public Task Another_button_asks_with_a_card_and_is_pressed_only_after_Press() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var next = rig.Add("다음");

        var output = await rig.Press("다음");

        Assert.Equal((AssistantStatus.NeedsUser, "card"), (Field(output, "status"), Field(output, "ask")));
        Assert.Equal("grade=confirm,status=needs_user", output.AuditNote);
        Assert.Equal(0, rig.ClicksOf(next));
        var card = Assert.IsType<AssistantButtonCard>(Assert.Single(rig.Cards));
        Assert.Equal("「다음」 단추", card.Title);
        Assert.Equal("창: 주 창", card.WindowText);

        await rig.Press("다음"); // 같은 부탁: 카드를 또 넣지 않는다
        Assert.Single(rig.Cards);

        card.PressCommand.Execute(null);
        Assert.Equal(1, rig.ClicksOf(next));
        Assert.Equal(AssistantButtonText.Pressed, card.Status);
        Assert.True(card.IsFinished);
        Assert.False(card.PressCommand.CanExecute(null));
    });

    /// <summary>
    /// 메뉴 명령에 묶이지 않은 단추라도 커밋·실행·컴파일·세션 끝내기·복사·DB 저장·적용처럼 DB·파일에 쓰거나 돌리는 단추는 이름만으로 사람 몫이다.
    /// 같은 일의 메뉴 명령이 사람 몫이라 카드로 비켜 가지 못하게 카드도 띄우지 않고, 까닭은 단추가 하는 일을 말하지 않는 고정 문장 하나다.
    /// </summary>
    [Theory]
    [InlineData("반영 후 커밋")] // 커밋
    [InlineData("실행하고 실제 계획(A-Rows)")] // 실행
    [InlineData("INVALID 객체 일괄 컴파일")] // 컴파일
    [InlineData("세션 종료")] // Kill
    [InlineData("DDL 복사")] // 복사(클립보드)
    [InlineData("DB 에 저장")] // DB 저장
    [InlineData("적용")] // 적용(테이블 편집 DDL)
    public Task A_button_that_writes_or_runs_is_for_the_user_even_without_a_menu_command(string name) => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var button = rig.Add(name);

        var output = await rig.Press(name);

        Assert.Equal(AgentErrorCodes.CommandDenied, output.ErrorCode);
        Assert.Equal(PressButtonHandler.UserOnlyReason, output.ErrorMessage);
        Assert.Equal("Not pressed: the user must press this button themselves.", PressButtonHandler.UserOnlyReason);
        Assert.Equal(0, rig.ClicksOf(button));
        Assert.Empty(rig.Cards);
    });

    /// <summary>지우기는 막는 낱말이 아니다: 「출력 지우기」 는 앱 안의 글만 지우므로 여전히 카드로 묻고, 「누르기」 를 눌러야 눌린다.</summary>
    [Fact]
    public Task Clearing_the_output_still_asks_with_a_card() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var clear = rig.Add("출력 지우기");

        var output = await rig.Press("출력 지우기");

        Assert.Equal((AssistantStatus.NeedsUser, "card"), (Field(output, "status"), Field(output, "ask")));
        Assert.Equal(0, rig.ClicksOf(clear));
        var card = Assert.IsType<AssistantButtonCard>(Assert.Single(rig.Cards));
        card.PressCommand.Execute(null);
        Assert.Equal(1, rig.ClicksOf(clear));
    });

    /// <summary>
    /// 영어 화면에서도 같은 단추가 막힌다. 한국어와 영어 짝 가운데 한쪽만 걸려도 막는다:
    /// 「Clear all」 은 휴지통을 비우는 「전체 비우기」 의 영어라 막히고, 「Clear output」 은 카드로 묻는다.
    /// </summary>
    [Fact]
    public Task In_english_a_button_is_for_the_user_when_either_side_of_its_name_says_so() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        LiteralTranslator.Install(new Oranda.App.Shell.ShellText(language: "en"));
        var commit = rig.Add("Apply and commit");
        var purge = rig.Add("Clear all");
        var clear = rig.Add("Clear output");

        Assert.Equal(PressButtonHandler.UserOnlyReason, (await rig.Press("apply and commit")).ErrorMessage);
        Assert.Equal(PressButtonHandler.UserOnlyReason, (await rig.Press("Clear all")).ErrorMessage);
        Assert.Equal(AssistantStatus.NeedsUser, Field(await rig.Press("Clear output"), "status"));
        Assert.Equal(0, rig.ClicksOf(commit) + rig.ClicksOf(purge) + rig.ClicksOf(clear));
    });

    /// <summary>카드를 띄운 뒤 단추 글이 사람 몫인 이름으로 바뀌었으면 「누르기」 에도 누르지 않는다.</summary>
    [Fact]
    public Task A_card_whose_button_turned_into_a_user_only_name_refuses() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var next = rig.Add("다음");
        await rig.Press("다음");
        var card = Assert.IsType<AssistantButtonCard>(Assert.Single(rig.Cards));

        next.Content = "실행";
        HeadlessHost.Settle(rig.Main);
        card.PressCommand.Execute(null);

        Assert.Equal(0, rig.ClicksOf(next));
        Assert.Contains(AssistantButtonText.UserOnlyNow, card.Status, StringComparison.Ordinal);
    });

    [Fact]
    public Task Dismissing_the_card_presses_nothing() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var next = rig.Add("다음");
        await rig.Press("다음");
        var card = Assert.IsType<AssistantButtonCard>(Assert.Single(rig.Cards));

        card.DismissCommand.Execute(null);
        card.PressCommand.Execute(null);

        Assert.Equal(0, rig.ClicksOf(next));
        Assert.Equal(AssistantButtonText.Dismissed, card.Status);
    });

    [Fact]
    public Task Without_an_open_chat_it_refuses_instead_of_pressing() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var next = rig.Add("다음");
        var handler = new PressButtonHandler(new NoServices()) { Screen = rig.Screen, OnUiThread = body => body() };

        var output = await handler.ExecuteAsync(
            new Oranda.Core.Ai.Gate.AssistantToolInvocation(Session(), new System.Text.Json.Nodes.JsonObject { [AssistantFields.Button] = "다음" }), CancellationToken.None);

        Assert.Equal(AgentErrorCodes.ToolFailed, output.ErrorCode);
        Assert.Equal(0, rig.ClicksOf(next));
    });

    /// <summary>카드를 남긴 뒤 단추가 꺼졌거나, 창이 닫혔거나, 그 위에 대화상자가 떴으면 누르지 않고 까닭을 보인다(단추는 남아 다시 누를 수 있다).</summary>
    [Fact]
    public Task A_stale_card_refuses_with_a_reason() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var next = rig.Add("다음");
        await rig.Press("다음");
        var card = Assert.IsType<AssistantButtonCard>(Assert.Single(rig.Cards));

        next.IsEnabled = false;
        card.PressCommand.Execute(null);
        Assert.Equal(AssistantButtonText.F(AssistantButtonText.NotPressed, AssistantButtonText.Gone), card.Status);
        Assert.False(card.IsFinished);

        next.IsEnabled = true;
        var dialog = rig.Open("찾기", rig.Main, modal: true, new Button { Content = "닫기" });
        card.PressCommand.Execute(null);
        Assert.Equal(AssistantButtonText.F(AssistantButtonText.NotPressed, AssistantButtonText.Blocked), card.Status);
        dialog.Close();
        HeadlessHost.Pump(4);

        Assert.Equal(0, rig.ClicksOf(next));
        card.PressCommand.Execute(null);
        Assert.Equal(1, rig.ClicksOf(next));
    });

    [Fact]
    public Task A_card_for_a_closed_window_refuses() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var next = new Button { Content = "다음" };
        var clicked = 0;
        next.Click += (_, _) => clicked++;
        var tool = rig.Open("찾기", rig.Main, modal: false, next);
        await rig.Press("다음", "찾기");
        var card = Assert.IsType<AssistantButtonCard>(Assert.Single(rig.Cards));

        tool.Close();
        HeadlessHost.Pump(4);
        card.PressCommand.Execute(null);

        Assert.Equal(AssistantButtonText.F(AssistantButtonText.NotPressed, AssistantButtonText.WindowClosed), card.Status);
        Assert.Equal(0, clicked);
    });

    // ---- 메뉴 명령에 묶인 단추 ----

    /// <summary>메뉴 명령에 묶인 단추는 그 명령의 앱 안 등급: 사람만(거부)·바로(누름)·확인(명령 카드, 「실행」 뒤 누름).</summary>
    [Fact]
    public Task A_button_bound_to_a_menu_command_keeps_the_command_grade() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        Assert.Equal(AssistantCommandGrade.UserOnly, AssistantCommandGrades.Grade(CommandIds.Commit));
        Assert.Equal(AssistantCommandGrade.Now, AssistantCommandGrades.Grade(CommandIds.History));
        Assert.Equal(AssistantCommandGrade.Confirm, AssistantCommandGrades.Grade(CommandIds.Save));
        Bind(rig, "실행", CommandIds.Commit);
        var history = Bind(rig, "다음", CommandIds.History);
        Bind(rig, "저장", CommandIds.Save);
        HeadlessHost.Settle(rig.Main);

        var commit = await rig.Press("실행");
        Assert.Equal(AgentErrorCodes.CommandDenied, commit.ErrorCode);
        Assert.Equal(0, rig.Commands.Handlers[CommandIds.Commit].Runs);

        var now = await rig.Press("다음");
        Assert.Equal(AssistantStatus.Done, Field(now, "status"));
        await ((RegistryCommand)history.Command!).LastRun!;
        Assert.Equal(1, rig.Commands.Handlers[CommandIds.History].Runs);

        var save = await rig.Press("저장");
        Assert.Equal(AssistantStatus.NeedsUser, Field(save, "status"));
        Assert.Equal(0, rig.Commands.Handlers[CommandIds.Save].Runs);
        var card = Assert.IsType<AssistantCommandCard>(Assert.Single(rig.Cards));
        await card.RunCommand.ExecuteAsync(null);
        await HeadlessHost.WaitUntil(() => rig.Commands.Handlers[CommandIds.Save].Runs == 1);
        Assert.True(card.IsFinished, card.Status);
    });

    private static Button Bind(ButtonRig rig, string name, string id)
    {
        var button = new Button { Content = name, Command = new RegistryCommand(id, rig.Commands.Registry, rig.Commands.Keys) };
        rig.Panel.Children.Add(button);
        return button;
    }

    // ---- 이름 ----

    [Fact]
    public Task Two_buttons_with_one_name_in_a_window_cannot_be_told_apart() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var a = rig.Add("닫기");
        var b = rig.Add("닫기");

        var output = await rig.Press("닫기");

        Assert.Equal(AgentErrorCodes.CommandDenied, output.ErrorCode);
        Assert.Contains("cannot be told apart", output.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, rig.ClicksOf(a) + rig.ClicksOf(b));
        Assert.Empty(rig.Cards);
    });

    /// <summary>앞 창에 없으면 막히지 않은 다른 창도 본다. 둘 이상이면 창 이름 후보를 주고, 창을 말하면 그 창의 것을 누른다.</summary>
    [Fact]
    public Task A_name_in_more_than_one_window_lists_the_windows() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        rig.Open("찾기", rig.Main, modal: false, new Button { Content = "모두 접기" });
        var other = new Button { Content = "모두 접기" };
        var clicked = 0;
        other.Click += (_, _) => clicked++;
        rig.Open("EMP_LIST", owner: null, modal: false, other);
        rig.Main.Activate();
        HeadlessHost.Pump(4);
        var main = ScreenSnapshot.Scan(rig.Screen).Default;
        Assert.True(main?.IsMain, "앞 창이 주 창이어야 한다");

        var output = await rig.Press("모두 접기");

        Assert.Equal(AgentErrorCodes.CommandDenied, output.ErrorCode);
        Assert.Contains("\"찾기\"", output.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("\"창 3\"", output.ErrorMessage, StringComparison.Ordinal);
        Assert.Null((await rig.Press("모두 접기", "창 3")).ErrorCode);
        Assert.Equal(1, clicked);
        rig.AssertNoDataLeft();
    });

    [Fact]
    public Task An_unknown_name_gets_up_to_five_closest_ui_names() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        foreach (var name in SevenNames)
        {
            rig.Add(name);
        }

        var output = await rig.Press("닫기기");

        Assert.Equal(AgentErrorCodes.CommandDenied, output.ErrorCode);
        Assert.Contains("Closest names: \"닫기\"", output.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(5, System.Text.RegularExpressions.Regex.Count(output.ErrorMessage!, "\"[^\"]+\"") - 1); // 창 이름 하나 + 후보 5개
        Assert.True(output.ErrorMessage!.Length <= 300);
    });

    // ---- 대화상자 ----

    /// <summary>
    /// 대화상자가 열리면 그 대화상자의 단추만 누를 수 있다. 확인은 대화 카드가 아니라 대화상자가 주인인 확인 창으로 묻고,
    /// 그 확인 창은 AI 가 보지도 누르지도 못한다(스스로 승인하지 못한다). 사람이 「누르기」 를 눌러야 눌린다.
    /// </summary>
    [Fact]
    public Task With_a_dialog_open_only_its_buttons_count_and_the_confirm_window_is_out_of_reach() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var behind = rig.Add("다음");
        var ok = new Button { Content = "확인" };
        var clicked = 0;
        ok.Click += (_, _) => clicked++;
        var dialog = rig.Open("찾기", rig.Main, modal: true, ok, new Button { Content = "취소" });

        var list = await rig.List();
        Assert.Equal("찾기", Field(list, "window"));
        Assert.Equal(["확인", "취소"], Names(list));
        var blocked = await rig.List(AssistantButtonText.MainWindow);
        Assert.Empty(Names(blocked));
        Assert.Equal("찾기", Field(blocked, "blocked_by"));
        Assert.Equal(AgentErrorCodes.CommandDisabled, (await rig.Press("다음", AssistantButtonText.MainWindow)).ErrorCode);
        Assert.Equal(AgentErrorCodes.CommandDenied, (await rig.Press("다음")).ErrorCode); // 대화상자 안에 없다. 뒤 창은 찾지 않는다
        Assert.Equal(0, rig.ClicksOf(behind));

        var asked = await rig.Press("확인");
        Assert.Equal((AssistantStatus.NeedsUser, "window"), (Field(asked, "status"), Field(asked, "ask")));
        Assert.Empty(rig.Cards);
        Assert.Equal(0, clicked);
        var confirm = Assert.IsType<ButtonConfirmWindow>(Assert.Single(dialog.OwnedWindows));
        Assert.True(confirm.IsDialog);

        // AI 는 확인 창을 볼 수도 누를 수도 없고, 그 아래 대화상자도 이제 막혀 있다.
        var top = await rig.List();
        Assert.Equal(AssistantButtonText.ConfirmTitle, Field(top, "window"));
        Assert.Empty(Names(top));
        Assert.True(top.Result!["user_only"]!.GetValue<bool>());
        Assert.Empty(Names(await rig.List("찾기")));
        foreach (var name in new[] { AssistantButtonText.Press, AssistantButtonText.Cancel, "취소" })
        {
            Assert.NotNull((await rig.Press(name)).ErrorCode);
            Assert.NotNull((await rig.Press(name, AssistantButtonText.ConfirmTitle)).ErrorCode);
        }

        Assert.Equal(AssistantStatus.NeedsUser, Field(await rig.Press("확인"), "status")); // 같은 부탁: 창을 또 띄우지 않는다
        Assert.Single(dialog.OwnedWindows);
        Assert.Equal(0, clicked);
        Assert.True(confirm.IsVisible);

        // 사람이 「누르기」 를 누른다.
        confirm.PressButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        HeadlessHost.Pump(4);
        Assert.False(confirm.IsVisible);
        Assert.Equal(1, clicked);
        Assert.Equal(AssistantRunStatus.Done, confirm.Result?.Status);
        dialog.Close();
    });

    /// <summary>확인 창을 띄운 뒤 단추가 꺼졌으면 「누르기」 를 눌러도 누르지 않고 까닭을 보이며 창이 남는다.</summary>
    [Fact]
    public Task A_stale_confirm_window_refuses_with_a_reason() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var ok = new Button { Content = "확인" };
        var clicked = 0;
        ok.Click += (_, _) => clicked++;
        var dialog = rig.Open("찾기", rig.Main, modal: true, ok);
        await rig.Press("확인");
        var confirm = Assert.IsType<ButtonConfirmWindow>(Assert.Single(dialog.OwnedWindows));

        ok.IsEnabled = false;
        confirm.PressButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        HeadlessHost.Pump(4);

        Assert.True(confirm.IsVisible);
        Assert.Equal(AssistantButtonText.F(AssistantButtonText.NotPressed, AssistantButtonText.Gone), confirm.StatusText);
        Assert.Equal(0, clicked);
        confirm.Close();
        dialog.Close();
    });

    // ---- 화면 ----

    /// <summary>카드의 모양: 제목·창 줄·안내·「취소」·「누르기」. 「누르기」 를 누르면 단추가 눌린다.</summary>
    [Fact]
    public Task The_card_renders_in_the_chat_and_its_Press_presses() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var next = rig.Add("다음");
        await rig.Press("다음");
        var chat = new AiChatViewModel();
        chat.AddCard(Assert.Single(rig.Cards));
        var window = new Window { Width = 420, Height = 600, Content = new AiChatView { DataContext = chat } };
        window.Show();
        HeadlessHost.Settle(window);
        try
        {
            var buttons = window.GetVisualDescendantsOf<Button>().ToList();
            var press = Assert.Single(buttons, b => b.Name == "ButtonCardPress");
            Assert.Single(buttons, b => b.Name == "ButtonCardDismiss");
            Assert.Contains(window.GetVisualDescendantsOf<TextBlock>(), t => t.Text == "「다음」 단추");

            press.Command!.Execute(null);
            HeadlessHost.Pump(4);

            Assert.Equal(1, rig.ClicksOf(next));
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>영어 화면: 창 이름·카드 글은 영어, 「Expand」 도 바로 누른다.</summary>
    [Fact]
    public Task In_english_the_fixed_names_and_the_card_are_english() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        LiteralTranslator.Install(new Oranda.App.Shell.ShellText(language: "en"));
        var expand = rig.Add("Expand");
        rig.Add("Next");

        var list = await rig.List();
        Assert.Equal("Main window", Field(list, "window"));
        Assert.Equal(["Expand", "Next"], Names(list));
        Assert.Equal(AssistantStatus.Done, Field(await rig.Press("expand"), "status"));
        Assert.Equal(1, rig.ClicksOf(expand));

        await rig.Press("Next");
        var card = Assert.IsType<AssistantButtonCard>(Assert.Single(rig.Cards));
        Assert.Equal(("\"Next\" button", "Window: Main window"), (card.Title, card.WindowText));
    });

    [Fact]
    public void Every_button_text_has_an_english_entry()
    {
        foreach (var text in AssistantButtonText.All)
        {
            Assert.True(LiteralTranslator.Table.TryGetValue(text, out var english), "literals-en 없음: " + text);
            Assert.False(string.IsNullOrWhiteSpace(english));
        }
    }

    [Theory]
    [InlineData("grade=now,status=done", nameof(ToolCardText.ActionState.Done))]
    [InlineData("grade=confirm,status=needs_user", nameof(ToolCardText.ActionState.Waiting))]
    [InlineData(null, nameof(ToolCardText.ActionState.Unconfirmed))]
    public void The_tool_card_reads_what_a_press_did(string? note, string state) =>
        Assert.Equal(state, ToolCardText.ActionOf(AssistantToolNames.PressButton, note).ToString());

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
