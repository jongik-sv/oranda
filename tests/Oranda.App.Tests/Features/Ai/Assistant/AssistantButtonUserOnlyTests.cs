using System.Text.RegularExpressions;
using Avalonia.Controls;
using Oranda.App.Features.Ai.Assistant.Buttons;
using Oranda.App.Features.HistoryScripts;
using Oranda.App.Shell.Menus;
using Oranda.App.Tests.Features.Ai.External.Commands;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using static Oranda.App.Tests.Features.Ai.Assistant.ButtonRig;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 파일·위키·설정 파일·DB 에 바로 쓰는 단추(설계 2026-12-18 wiki-app-tools-and-buttons C, 후속 3): <c>AssistantButtons.UserOnly="True"</c> 를 단 단추는
/// 목록에는 있어(모델이 사용자에게 어디 있는지 말할 수 있게) 사람 몫 표시가 붙고, <c>press_button</c> 은 이름 거부 목록과 같은 결과로 거절한다(카드도 띄우지 않는다).
/// </summary>
[ResetUiLanguage]
[Collection("GridEditStatics")]
public class AssistantButtonUserOnlyTests
{
    /// <summary>사람 몫 표시를 단 단추 이름.</summary>
    private static readonly string[] Marked = ["등록", "검토 완료", "펼치기", "다음"];

    /// <summary>표시가 단추 자신, 그 위의 판, 바로 누르는 이름(펼치기), 바로 실행하는 메뉴 명령 어디에 걸려도 사람 몫이다.</summary>
    [Fact]
    public Task A_user_only_button_is_listed_but_refused() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var register = rig.Add("등록");
        AssistantButtons.SetUserOnly(register, true);
        var box = new StackPanel();
        AssistantButtons.SetUserOnly(box, true);
        var reviewed = rig.Add("검토 완료", box);
        var expand = rig.Add("펼치기", box);
        rig.Panel.Children.Add(box);
        var history = new Button { Content = "다음", Command = new RegistryCommand(CommandIds.History, rig.Commands.Registry, rig.Commands.Keys) };
        AssistantButtons.SetUserOnly(history, true);
        rig.Panel.Children.Add(history);
        var next = rig.Add("다시 시도");
        HeadlessHost.Settle(rig.Main);

        var list = await rig.List();
        Assert.Equal(["등록", "검토 완료", "펼치기", "다음", "다시 시도"], Names(list));
        var flags = list.Result!["buttons"]!.AsArray().Select(b => b!["user_only"]?.GetValue<bool>() == true).ToList();
        Assert.Equal([true, true, true, true, false], flags);

        foreach (var name in Marked)
        {
            var output = await rig.Press(name);
            Assert.Equal((AgentErrorCodes.CommandDenied, PressButtonHandler.UserOnlyReason), (output.ErrorCode, output.ErrorMessage));
        }

        Assert.Equal(0, rig.ClicksOf(register) + rig.ClicksOf(reviewed) + rig.ClicksOf(expand));
        Assert.Equal(0, rig.Commands.Handlers[CommandIds.History].Runs);
        Assert.Empty(rig.Cards);
        Assert.Equal(0, rig.ClicksOf(next));
    });

    /// <summary>카드를 남긴 뒤 단추가 사람 몫이 되었으면 「누르기」 에도 누르지 않는다.</summary>
    [Fact]
    public Task A_card_whose_button_became_user_only_refuses() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var next = rig.Add("다시 시도");
        await rig.Press("다시 시도");
        var card = Assert.IsType<AssistantButtonCard>(Assert.Single(rig.Cards));

        AssistantButtons.SetUserOnly(next, true);
        card.PressCommand.Execute(null);

        Assert.Equal(0, rig.ClicksOf(next));
        Assert.Contains(AssistantButtonText.UserOnlyNow, card.Status, StringComparison.Ordinal);
    });

    /// <summary>새 스크립트 창의 「만들기」 는 디스크에 파일을 만든다.</summary>
    [Fact]
    public Task The_new_script_create_button_is_user_only() => HeadlessHost.Run(() =>
    {
        var dialog = new NewScriptDialog(new NewScriptRequest(Path.GetTempPath(), "new.sql", false, (_, _) => throw new InvalidOperationException()));
        Assert.True(AssistantButtons.GetUserOnly(dialog.CreateButton));
        Assert.False(AssistantButtons.GetUserOnly(dialog.CancelButton));
        dialog.Close();
    });

    /// <summary>
    /// 바로 쓰는 단추(저장 대화상자를 거치지 않는다)에 표시가 있다: 위키 등록·자동 등록 시작·검토 완료·다시 정리, MyBatis 쿼리 막대(메뉴 명령은 사용자만),
    /// 튜닝 레포트 만들기, 데이터 복사 작업 저장, 포매터 프로필 저장·기본으로 지정, 스니펫·키맵 저장.
    /// </summary>
    [Theory]
    [InlineData("src/Oranda.App/Features/Ai/Wiki/Register/WikiRegisterWindow.axaml", "x:Name=\"RegisterButton\"")]
    [InlineData("src/Oranda.App/Features/Ai/Wiki/Register/WikiAutoRegisterWindow.axaml", "x:Name=\"StartButton\"")]
    [InlineData("src/Oranda.App/Features/Ai/Wiki/Library/MyWikiQueriesWindow.axaml", "x:Name=\"MarkReviewedButton\"")]
    [InlineData("src/Oranda.App/Features/Ai/Wiki/Library/MyWikiQueriesWindow.axaml", "x:Name=\"ReIngestButton\"")]
    [InlineData("src/Oranda.App/Features/MyBatisWorkspace/Statements/MyBatisStatementsView.axaml", "x:Name=\"NewButton\"")]
    [InlineData("src/Oranda.App/Features/MyBatisWorkspace/Statements/MyBatisStatementsView.axaml", "x:Name=\"RenameButton\"")]
    [InlineData("src/Oranda.App/Features/MyBatisWorkspace/Statements/MyBatisStatementsView.axaml", "x:Name=\"DeleteButton\"")]
    [InlineData("src/Oranda.App/Features/MyBatisWorkspace/Statements/MyBatisStatementsView.axaml", "x:Name=\"FormatAllButton\"")]
    [InlineData("src/Oranda.App/Features/Tuning/Report/TuningReportDialog.axaml", "x:Name=\"CreateButton\"")]
    [InlineData("src/Oranda.App/Features/DataCopy/DataCopyWindow.axaml", "x:Name=\"SaveJobButton\"")]
    [InlineData("src/Oranda.App/Features/FormatterProfiles/FormatterProfilesView.axaml", "x:Name=\"SaveButton\"")]
    [InlineData("src/Oranda.App/Features/FormatterProfiles/FormatterProfilesView.axaml", "x:Name=\"DefaultButton\"")]
    [InlineData("src/Oranda.App/Features/Templates/SnippetEditWindow.axaml", "x:Name=\"SaveButton\"")]
    [InlineData("src/Oranda.App/Features/Templates/KeymapEditorWindow.axaml", "Click=\"OnSave\"")]
    [InlineData("src/Oranda.App/Features/FormatterProfiles/FormatterProfilesView.axaml", "x:Name=\"NewButton\"")] // 이름을 묻지 않고 바로 프로필 파일을 쓴다
    // 사람만 쓰는 명령(등급 Deny)을 RegistryCommand 가 아니라 클릭·VM 명령으로 부르는 단추: 이름 등급(확인 뒤)으로 떨어지지 않게 표시한다.
    [InlineData("src/Oranda.App/Features/ExecutionPlan/PlanView.axaml", "x:Name=\"ExplainButton\"")]
    [InlineData("src/Oranda.App/Features/ExecutionPlan/PlanView.axaml", "x:Name=\"ActualButton\"")]
    [InlineData("src/Oranda.App/Features/ExecutionPlan/PlanView.axaml", "x:Name=\"RunActualButton\"")]
    [InlineData("src/Oranda.App/Features/Execution/BindVariablesView.axaml", "Content=\"편집기에 값 붙여 넣기\"")]
    public void Buttons_that_write_files_or_the_wiki_are_marked_user_only_in_source(string file, string anchor)
    {
        var text = File.ReadAllText(Path.Combine(Oranda.App.Tests.Features.TableEdit.PartitionAdvisorTests.FindRepoRoot(), file));
        var at = text.IndexOf(anchor, StringComparison.Ordinal);
        Assert.True(at >= 0, anchor);
        var start = text.LastIndexOf('<', at);
        var element = text[start..text.IndexOf('>', at)];
        Assert.Contains("ab:AssistantButtons.UserOnly=\"True\"", element, StringComparison.Ordinal);
        Assert.Contains("xmlns:ab=\"using:Oranda.App.Features.Ai.Assistant.Buttons\"", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// 결과 그리드 편집 막대(행 추가·복제·붙여넣기·삭제·반영·되돌리기)는 Tag 의 grid.edit.* 명령(사람만)을 클릭으로 부른다:
    /// 단추마다 RegistryCommand 가 아니므로 막대 판 전체에 표시가 있어야 「행 추가」 같은 이름이 확인 카드로 눌리지 않는다.
    /// </summary>
    [Fact]
    public void The_result_grid_edit_toolbar_is_marked_user_only_in_source()
    {
        var text = File.ReadAllText(Path.Combine(Oranda.App.Tests.Features.TableEdit.PartitionAdvisorTests.FindRepoRoot(), "src/Oranda.App/Features/ResultGrid/SqlResultPaneView.axaml"));
        Assert.Contains("xmlns:ab=\"using:Oranda.App.Features.Ai.Assistant.Buttons\"", text, StringComparison.Ordinal);
        var tags = Regex.Matches(text, "Tag=\"oranda\\.grid\\.edit\\.");
        Assert.Equal(9, tags.Count);
        foreach (Match tag in tags)
        {
            var panel = text.LastIndexOf("<StackPanel", tag.Index, StringComparison.Ordinal);
            Assert.True(panel >= 0);
            Assert.DoesNotContain("</StackPanel>", text[panel..tag.Index], StringComparison.Ordinal);
            Assert.Contains("ab:AssistantButtons.UserOnly=\"True\"", text[panel..text.IndexOf('>', panel)], StringComparison.Ordinal);
        }
    }

    /// <summary>MyBatis 문서 막대의 「저장」(메뉴 명령은 확인 등급)은 매퍼 파일에 바로 쓴다: 단추는 사람 몫이다.</summary>
    [Fact]
    public void The_mybatis_save_button_is_marked_user_only_in_source()
    {
        var text = File.ReadAllText(Path.Combine(Oranda.App.Tests.Features.TableEdit.PartitionAdvisorTests.FindRepoRoot(), "src/Oranda.App/Features/MyBatisWorkspace/Editor/MyBatisDocumentToolbar.cs"));
        Assert.Matches(new Regex(@"AssistantButtons\.SetUserOnly\(button, definition\.Id == SaveCommandId\)"), text);
    }
}
