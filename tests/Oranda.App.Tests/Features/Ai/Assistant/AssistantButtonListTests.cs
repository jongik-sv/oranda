using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Oranda.App.Features.Ai.Assistant.Buttons;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.RecentFiles;
using Oranda.App.Shell;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Protocol;
using static Oranda.App.Tests.Features.Ai.Assistant.ButtonRig;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// <c>list_buttons</c> 와 단추 도구의 막(설계 2026-12-18 wiki-app-tools-and-buttons C): 앱이 정한 UI 글만 모델로 나가고, 대화 패널·숨김 표시·사람만 누르는 창·
/// 꺼지거나 안 보이는 단추는 목록에 없다. 가린 대화의 사전은 이 결과를 덮지 않으므로 이 규칙이 유일한 막이다.
/// </summary>
[ResetUiLanguage]
public class AssistantButtonListTests
{
    /// <summary>대화상자 뒤 창에 있는 단추 이름.</summary>
    private static readonly string[] BehindModal = ["실행", "그만두기"];

    /// <summary>데이터 이름이나 그 조각으로 단추를 찾으려는 말.</summary>
    private static readonly string[] DataGuesses = ["SCOTT@ORCL", "SCOTT", "EMP_LIST", "ORCL", "실"];

    // ---- 무엇이 목록에 오르나 ----

    [Fact]
    public Task Only_visible_enabled_buttons_named_by_a_ui_literal_are_listed() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        rig.Add("실행");
        var icon = new Button { Content = new Border { Width = 12, Height = 12 } };
        AutomationProperties.SetName(icon, "닫기");
        rig.Panel.Children.Add(icon);
        rig.Panel.Children.Add(new Button { Content = new StackPanel { Children = { new TextBlock { Text = "다음" } } } });
        rig.Panel.Children.Add(new ToggleButton { Content = "모두 펼치기", IsChecked = true });

        rig.Panel.Children.Add(new Button { Content = "저장", IsEnabled = false }); // 꺼짐
        rig.Panel.Children.Add(new Button { Content = "찾기", IsVisible = false }); // 안 보임
        rig.Panel.Children.Add(new Border { IsVisible = false, Child = new Button { Content = "다시 시도" } }); // 부모가 안 보임
        var data = new Button { Content = "확인" };
        AutomationProperties.SetName(data, "SCOTT@ORCL"); // 첫 출처가 데이터면 다음 출처(글 내용·도움말)로 넘어가지 않는다
        ToolTip.SetTip(data, "확인");
        rig.Panel.Children.Add(data);
        rig.Panel.Children.Add(new Button { Content = "EMP_LIST.sql" }); // 데이터 이름
        var hidden = new StackPanel { Children = { new Button { Content = "확인" } } };
        AssistantButtons.SetHidden(hidden, true);
        rig.Panel.Children.Add(hidden);
        var chat = new AiChatViewModel();
        chat.AddCard(new AssistantCommandCard("저장", "파일 > 저장", _ => Task.FromResult(new AssistantRunResult(AssistantRunStatus.Done))));
        rig.Panel.Children.Add(new AiChatView { DataContext = chat, Height = 200 });
        HeadlessHost.Settle(rig.Main);

        var output = await rig.List();

        Assert.Null(output.ErrorCode);
        Assert.Equal(["실행", "닫기", "다음", "모두 펼치기"], Names(output));
        var toggle = output.Result!["buttons"]![3]!;
        Assert.Equal(("toggle", "on"), (toggle["kind"]!.GetValue<string>(), toggle["state"]!.GetValue<string>()));
        Assert.Equal("button", output.Result!["buttons"]![0]!["kind"]!.GetValue<string>());
        Assert.Equal(AssistantButtonText.MainWindow, Field(output, "window"));
        rig.AssertNoDataLeft();
    });

    /// <summary>대화 카드의 「실행」·「그만두기」 는 AI 가 스스로 누르면 확인이 무의미하다: 떼어 낸(소유자 없는) 창에 떠 있어도 찾지 않는다.</summary>
    [Fact]
    public Task Chat_cards_are_never_listed_or_pressed_even_in_a_floating_window() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var ran = 0;
        var chat = new AiChatViewModel();
        chat.AddCard(new AssistantCommandCard("저장", "파일 > 저장", _ =>
        {
            ran++;
            return Task.FromResult(new AssistantRunResult(AssistantRunStatus.Done));
        }));
        var floating = rig.Open("AI 대화", owner: null, modal: false, new AiChatView { DataContext = chat, Height = 300 });
        HeadlessHost.Settle(floating);
        Assert.Contains(floating.GetVisualDescendantsOf<Button>(), b => AutomationProperties.GetName(b) == "실행");

        foreach (var label in WindowNames(await rig.List()))
        {
            Assert.Empty(Names(await rig.List(label)));
        }

        foreach (var name in BehindModal)
        {
            // 사람 몫이라 거절된 것이 아니라 아예 찾지 못해야 한다(「실행」 은 이름만으로도 사람 몫이다).
            foreach (var output in new[] { await rig.Press(name), await rig.Press(name, WindowNames(await rig.List())[^1]) })
            {
                Assert.NotNull(output.ErrorCode);
                Assert.NotEqual(PressButtonHandler.UserOnlyReason, output.ErrorMessage);
            }
        }

        Assert.Equal(0, ran);
    });

    [Fact]
    public Task A_start_page_recent_file_is_not_listed() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        using var recent = new RecentFilesService(dataDirectory: null);
        recent.Add(Path.Combine(Path.GetTempPath(), "work", "SCOTT_EMP_LIST.sql"));
        var page = new StartPage(rig.Commands.Registry, rig.Commands.Keys, rig.Commands.Text, _ => null, recent);
        rig.Panel.Children.Add(page);
        HeadlessHost.Settle(rig.Main);
        Assert.Contains(page.GetVisualDescendantsOf<Button>(), b => AutomationProperties.GetName(b)?.Contains("SCOTT", StringComparison.Ordinal) == true);

        var output = await rig.List();

        Assert.DoesNotContain(Names(output), n => n.Contains("SCOTT", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull((await rig.Press("SCOTT_EMP_LIST.sql")).ErrorCode);
        rig.AssertNoDataLeft();
    });

    // ---- 창 이름 ----

    /// <summary>접속·탭 이름이 든 제목은 「주 창」·「창 n」 으로, UI 글 제목은 그대로. 같은 UI 글 제목이 둘이면 뒤의 것은 「창 n」.</summary>
    [Fact]
    public Task Window_titles_with_data_go_out_as_fixed_names() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var find = rig.Open("찾기", rig.Main, modal: false, new Button { Content = "다음" });
        var again = rig.Open("찾기", rig.Main, modal: false, new Button { Content = "닫기" });
        var floating = rig.Open("EMP_LIST - DEV-DB", owner: null, modal: false, new Button { Content = "실행" });

        var output = await rig.List(AssistantButtonText.MainWindow);

        Assert.Equal([AssistantButtonText.MainWindow, "찾기", "창 3", "창 4"], WindowNames(output));
        Assert.Equal(["다음"], Names(await rig.List("찾기")));
        Assert.Equal(["닫기"], Names(await rig.List("창 3")));
        Assert.Equal(["실행"], Names(await rig.List(" 창   4 ")));
        Assert.Equal(AgentErrorCodes.CommandDenied, (await rig.List("EMP_LIST - DEV-DB")).ErrorCode);
        Assert.Equal(AgentErrorCodes.CommandDenied, (await rig.List("SCOTT@ORCL")).ErrorCode);
        Assert.True(find.IsVisible && again.IsVisible && floating.IsVisible);
        rig.AssertNoDataLeft();
    });

    // ---- 사람만 누르는 창 ----

    /// <summary>숨김 표시를 단 창과, 표시를 잊었어도 비밀번호 칸이 있는 창은 단추를 보이지도 누르지도 않는다.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Permission_and_password_windows_are_for_the_user_only(bool marked) => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var ok = new Button { Content = "확인" };
        ok.Click += (_, _) => rig.Clicks[ok] = 1;
        var secret = rig.Open("확인", rig.Main, modal: false, marked ? ok : new StackPanel { Children = { new TextBox { PasswordChar = '●' }, ok } });
        if (marked)
        {
            AssistantButtons.SetHidden(secret, true);
        }

        var output = await rig.List("확인");

        Assert.Null(output.ErrorCode);
        Assert.Empty(Names(output));
        Assert.True(output.Result!["user_only"]!.GetValue<bool>());
        var press = await rig.Press("확인", "확인");
        Assert.Equal(AgentErrorCodes.CommandDenied, press.ErrorCode);
        Assert.Equal(0, rig.ClicksOf(ok));
        Assert.Empty(rig.Cards);
    });

    /// <summary>허가·동의·비밀번호·API 키를 받는 화면은 뿌리에 숨김 표시가 있다(외부 명령 확인 띠, 보내기 확인 창, 허용 수준, 설정 창, 접속 관리자).</summary>
    [Theory]
    [InlineData(typeof(AiChatView))]
    [InlineData(typeof(Oranda.App.Features.Ai.External.Editor.AgentEditorBar))]
    [InlineData(typeof(AiTextWarningDialog))]
    [InlineData(typeof(AiImageWarningDialog))]
    [InlineData(typeof(Oranda.App.Features.Ai.Wiki.WikiConsentDialog))]
    [InlineData(typeof(Oranda.App.Features.Ai.Tuning.TuningStartDialog))]
    [InlineData(typeof(Oranda.App.Features.Ai.Settings.ConnectionAiAccessView))]
    [InlineData(typeof(Oranda.App.Features.Ai.Settings.AiModelSettingsView))]
    [InlineData(typeof(Oranda.App.Features.Ai.Settings.AiSettingsHubView))]
    [InlineData(typeof(Oranda.App.Features.Ai.Settings.AiProfileManagerWindow))]
    [InlineData(typeof(Oranda.App.Features.Ai.External.Connect.ExternalAgentStatusView))]
    [InlineData(typeof(ConnectionManagerWindow))]
    [InlineData(typeof(ProfileEditorView))] // 비밀번호 저장·읽기 전용 접속 확인란(접속 관리자 밖에 놓여도 숨김)
    [InlineData(typeof(Oranda.App.Shell.Settings.SettingsWindow))]
    [InlineData(typeof(Oranda.App.Features.Ai.Kit.AiInlineStrip))] // AI 띠의 「받아들이기」 는 AI 제안의 승인
    [InlineData(typeof(Oranda.App.Features.TableEdit.Advisor.PartitionAdvisorStartWindow))] // AI 에 보내기 동의
    [InlineData(typeof(Oranda.App.Features.Ai.Wiki.Team.TeamShareWindow))] // 팀 원격에 올리기
    public Task Permission_consent_and_secret_screens_are_marked_hidden(Type type) => HeadlessHost.Run(() =>
    {
        var control = (Control)Activator.CreateInstance(type)!;
        Assert.True(AssistantButtons.GetHidden(control), type.Name);
        (control as Window)?.Close();
    });

    /// <summary>뷰 모델 없이 만들 수 없는 창은 소스에서 표시를 확인한다.</summary>
    [Theory]
    [InlineData("src/Oranda.App/Features/Ai/External/Connect/ExternalAgentConnectWindow.cs", 1)]
    [InlineData("src/Oranda.App/Features/Ai/External/Connect/AgentSkillInstallWindow.cs", 1)]
    [InlineData("src/Oranda.App/Features/AiSetup/Wizard/AiSetupWindow.cs", 1)]
    [InlineData("src/Oranda.App/Features/ConnectionManager/ConnectionManagerWindow.axaml.cs", 4)] // 비밀번호 묻기·바꾸기, 예/아니오 확인(세션 끝내기·위키 지우기도 쓴다)·저장 안 한 변경
    public void Windows_built_from_view_models_are_marked_hidden_in_source(string file, int count)
    {
        var text = File.ReadAllText(Path.Combine(Oranda.App.Tests.Features.TableEdit.PartitionAdvisorTests.FindRepoRoot(), file));
        Assert.Equal(count, System.Text.RegularExpressions.Regex.Count(text, @"AssistantButtons\.SetHidden\((this|window), true\)"));
    }

    /// <summary>데이터 복사의 「계속」 은 멈춘 복사를 대상 DB 에 다시 써 넣는다: 이름에 「실행」 이 없어도 AI 가 누르지 못한다.</summary>
    [Fact]
    public void Data_copy_resume_is_marked_hidden_in_source()
    {
        var text = File.ReadAllText(Path.Combine(Oranda.App.Tests.Features.TableEdit.PartitionAdvisorTests.FindRepoRoot(), "src/Oranda.App/Features/DataCopy/DataCopyWindow.axaml"));
        var start = text.IndexOf("x:Name=\"ResumeButton\"", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var element = text[start..text.IndexOf("/>", start, StringComparison.Ordinal)];
        Assert.Contains("ab:AssistantButtons.Hidden=\"True\"", element, StringComparison.Ordinal);
    }

    // ---- 누출 ----

    /// <summary>모든 결과와 오류(없는 이름·없는 창·데이터 이름 그대로)에 데이터 글이 없다. 오류의 가까운 이름·후보도 거른 이름에서만 나온다.</summary>
    [Fact]
    public Task No_output_or_error_carries_data_names() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        rig.Add("실행");
        var named = new Button { Content = new Border() };
        AutomationProperties.SetName(named, "SCOTT@ORCL");
        rig.Panel.Children.Add(named);
        rig.Add("EMP_LIST");
        rig.Open("DEV-DB 세션", owner: null, modal: false, new Button { Content = "SCOTT" }, new Button { Content = "닫기" });
        rig.Open("SCOTT 편집", rig.Main, modal: false, new Button { Content = "ORCL" }, new Button { Content = "닫기" });
        HeadlessHost.Settle(rig.Main);

        await rig.List();
        foreach (var label in WindowNames(await rig.List()))
        {
            await rig.List(label);
        }

        foreach (var name in DataGuesses)
        {
            Assert.NotNull((await rig.Press(name)).ErrorCode);
        }

        await rig.Press("실행", "SCOTT 편집");
        await rig.List("DEV-DB 세션");
        rig.AssertNoDataLeft();
    });
}

/// <summary>시험용: 창 안의 컨트롤을 비주얼 트리에서 찾는다.</summary>
internal static class VisualFind
{
    public static IEnumerable<T> GetVisualDescendantsOf<T>(this Avalonia.Visual root) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<T>();
}
