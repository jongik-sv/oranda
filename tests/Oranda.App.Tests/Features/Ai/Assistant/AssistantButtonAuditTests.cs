using System.Text.RegularExpressions;
using Avalonia.Controls;
using Oranda.App.Features.Ai.Assistant.Buttons;
using Oranda.App.Features.Execution;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Protocol;
using static Oranda.App.Tests.Features.Ai.Assistant.ButtonRig;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 코드로 만든 단추·확인 창 점검(설계 2026-12-18 wiki-app-tools-and-buttons C, 후속 2): 위험한 일 앞에서 앱이 묻는 확인 창(실행·커밋·롤백·세션 끝내기·통계 수집·
/// 데이터 복사·원복·반영 묶음·AI 에 보내기·저장 안 함·매퍼 저장)은 AI 가 답하지 못한다 — 창 전체에 숨김 표시가 있다.
/// 사람만 누르는 창이 띄운 창(그 창이 주인인 확인 창)도 사람만 누른다.
/// </summary>
[ResetUiLanguage]
public class AssistantButtonAuditTests
{
    private static readonly Regex HiddenMark = new(@"AssistantButtons\.SetHidden\(\w+, true\)");

    /// <summary>실행·트랜잭션 대화상자(실행 확인·커밋 확인·치환 변수·스크립트 오류·미커밋·공유 세션·접속 안 됨·DML 미리보기·실행 중 닫기)는 한 틀에서 나온다.</summary>
    [Fact]
    public Task Execution_dialogs_are_hidden_from_the_assistant() => HeadlessHost.Run(() =>
    {
        foreach (var dialog in new[]
        {
            AvaloniaExecutionDialogs.CreateCancelRunningDialog(["DEV"], uncommitted: true, TimeSpan.FromSeconds(5)),
            AvaloniaExecutionDialogs.CreateCloseWithoutCommitDialog("DEV", TimeSpan.FromSeconds(5)),
        })
        {
            Assert.True(AssistantButtons.GetHidden(dialog), dialog.Title);
            dialog.Close();
        }

        Assert.Equal(1, HiddenMark.Count(Source("src/Oranda.App/Features/Execution/AvaloniaExecutionDialogs.cs")));
    });

    /// <summary>편집기 대화상자: 예/아니오 확인·이름 입력·AI 제안 「적용」/「거절」 비교(한 틀), 단추 여럿 질문(업데이트 설치 확인도), 「저장 안 함」 이 든 닫기 확인.</summary>
    [Fact]
    public Task Editor_dialogs_are_hidden_from_the_assistant() => HeadlessHost.Run(() =>
    {
        foreach (var dialog in new[]
        {
            AvaloniaEditorDialogs.BuildDialog("Oranda", new TextBlock { Text = "?" }, null, "", () => { }),
            AvaloniaEditorDialogs.BuildButtonsDialog("Oranda", "?", ["예", "아니요"], 0, _ => { }),
            AvaloniaEditorDialogs.BuildSaveChangesDialog("EMP_LIST.sql", _ => { }),
        })
        {
            Assert.True(AssistantButtons.GetHidden(dialog), dialog.Title);
            dialog.Close();
        }
    });

    /// <summary>창을 띄우는 길에서 만드는 확인 창(뷰 모델·주인 창이 있어야 띄운다)은 소스에서 표시를 확인한다.</summary>
    [Theory]
    [InlineData("src/Oranda.App/Features/DataCopy/DataCopyDialogs.cs", 1)] // 「복사 실행」 확인
    [InlineData("src/Oranda.App/Features/Ai/Settings/AiConfirmDialog.cs", 1)] // AI 에 「보내기」·프로필 지우기·「멈추고 새 대화」
    [InlineData("src/Oranda.App/Features/ChangeBundle/ChangeBundleDialogs.cs", 1)] // 반영 묶음 확인·이름·문장 고치기
    [InlineData("src/Oranda.App/Features/Rollback/RollbackScriptDialogs.cs", 1)] // 원복 스크립트 확인
    [InlineData("src/Oranda.App/Features/LockMonitor/LockKillDialog.cs", 1)] // 세션 KILL·DISCONNECT
    [InlineData("src/Oranda.App/Features/Tuning/Stats/GatherStatsDialog.cs", 1)] // 통계 수집
    [InlineData("src/Oranda.App/Features/MyBatisWorkspace/Save/SaveDiffWindow.cs", 1)] // 매퍼 파일 저장 확인
    [InlineData("src/Oranda.App/Features/MyBatisWorkspace/Save/MergeChoiceWindow.cs", 1)] // 매퍼 파일 합치기
    public void Confirm_dialogs_built_in_code_are_marked_hidden_in_source(string file, int count) =>
        Assert.Equal(count, HiddenMark.Count(Source(file)));

    /// <summary>반영 묶음의 「묶음 실행」 창은 DB 에 DDL 을 돌린다.</summary>
    [Fact]
    public void The_change_bundle_run_window_is_marked_hidden_in_source()
    {
        var text = Source("src/Oranda.App/Features/ChangeBundle/ChangeBundleRunWindow.axaml");
        var root = text[..text.IndexOf('>', text.IndexOf("<Window", StringComparison.Ordinal))];
        Assert.Contains("ab:AssistantButtons.Hidden=\"True\"", root, StringComparison.Ordinal);
    }

    /// <summary>
    /// 숨김 표시가 있는 창(접속 관리자·설정·AI 프로필 같은)이 띄운 확인 창은 자기에게 표시가 없어도 사람만 누른다:
    /// 맨 위 대화상자가 되어도 그 「확인」 은 목록에 없고 누를 수 없다.
    /// </summary>
    [Fact]
    public Task A_dialog_owned_by_a_hidden_window_is_for_the_user_only() => HeadlessHost.Run(async () =>
    {
        using var rig = new ButtonRig();
        var manager = rig.Open("찾기", rig.Main, modal: false, new Button { Content = "닫기" });
        AssistantButtons.SetHidden(manager, true);
        var ok = new Button { Content = "확인" };
        var clicked = 0;
        ok.Click += (_, _) => clicked++;
        var confirm = rig.Open("확인", manager, modal: true, ok, new Button { Content = "취소" });

        var list = await rig.List();
        Assert.Equal("확인", Field(list, "window"));
        Assert.Empty(Names(list));
        Assert.True(list.Result!["user_only"]!.GetValue<bool>());
        Assert.Equal(AgentErrorCodes.CommandDenied, (await rig.Press("확인")).ErrorCode);
        Assert.Equal(0, clicked);
        Assert.Empty(rig.Cards);
        confirm.Close();
    });

    private static string Source(string file) =>
        File.ReadAllText(Path.Combine(Oranda.App.Tests.Features.TableEdit.PartitionAdvisorTests.FindRepoRoot(), file));
}
