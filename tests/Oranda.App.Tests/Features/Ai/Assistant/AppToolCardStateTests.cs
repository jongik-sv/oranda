using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.ProblemReport;
using Oranda.App.Features.Ai.Report;
using Oranda.App.Features.Localization;
using Oranda.App.Tests.Features.SqlEditor;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 도구 카드가 하지 않은 일을 한 것처럼 보이지 않는다: ✓ 는 문제 없이 끝난 호출뿐이고, 거부·실패·중단은 !, 사람을 기다리는 호출은 「확인 기다림」, 시작만 한 명령은 「시작함」 이다.
/// 처리자가 남긴 메모(<c>status=…</c>)가 게이트와 드라이버를 지나 <see cref="AiToolResult.Note"/> 로 온다.
/// </summary>
public sealed class AppToolCardStateTests
{
    private const string Waiting = "확인 기다림";
    private const string Started = "시작함";
    private const string Unchanged = "이미 그 상태";
    private const string Unconfirmed = "확인 안 됨";

    [Theory]
    [InlineData(AiToolJudgement.Allowed, "✓")]
    [InlineData(AiToolJudgement.Masked, "✓")]
    [InlineData(AiToolJudgement.Denied, "!")]
    [InlineData(AiToolJudgement.Failed, "!")]
    public void A_database_tool_card_shows_the_same_mark_as_its_group(AiToolJudgement judgement, string mark)
    {
        var chat = Chat(("get_table_stats", judgement, null));

        Assert.Equal(mark, Card(chat).Mark);
        Assert.Equal(mark, Group(chat).Mark);
    }

    [Fact]
    public void A_running_card_has_the_neutral_mark_and_an_interrupted_one_the_problem_mark()
    {
        var chat = new AiChatViewModel();
        chat.BeginTurn("락 모니터 열어줘");
        chat.Apply(new AiToolCall("c1", AssistantToolNames.RunMenuCommand, "{}"));
        Assert.Equal("…", Card(chat).Mark);

        chat.EndTurn(); // 결과가 오지 않았다

        Assert.Equal(("!", "중단"), (Card(chat).Mark, Card(chat).Verdict));
        Assert.Equal("!", Group(chat).Mark);
    }

    /// <summary>메모의 모양은 두 처리자가 실제로 남기는 것이다(메뉴 실행은 grade 가 앞에, 설정은 status 가 앞에 온다). <c>running=true</c> 는 시작만 하고 아직 끝나지 않은 명령이다.</summary>
    [Theory]
    [InlineData(AssistantToolNames.RunMenuCommand, "grade=confirm,status=needs_user", Waiting)]
    [InlineData(AssistantToolNames.ChangeSetting, "status=needs_user,key=history.maxAgeDays,old=180,new=30", Waiting)]
    [InlineData(AssistantToolNames.RunMenuCommand, "grade=confirm,status=needs_user, audit_failed", Waiting)]
    [InlineData(AssistantToolNames.RunMenuCommand, "grade=now,status=done,running=true", Started)]
    [InlineData(AssistantToolNames.RunMenuCommand, "grade=now,status=done,running=true,wanted=on", Started)]
    [InlineData(AssistantToolNames.RunMenuCommand, "grade=now,status=done,running=true, audit_failed", Started)]
    public void A_call_that_waits_for_the_user_or_has_only_started_does_not_read_as_done(string tool, string note, string verdict)
    {
        var chat = Chat((tool, AiToolJudgement.Allowed, note));
        var (card, group) = (Card(chat), Group(chat));

        Assert.Equal((verdict, "…"), (card.Verdict, card.Mark));
        Assert.False(card.IsSpinning);
        Assert.Null(card.Reason);

        // 차례가 끝나면 카드는 접히고 묶음 머리 줄만 남으므로 머리 줄도 끝난 것으로 보이면 안 된다.
        Assert.Equal("…", group.Mark);
        Assert.False(group.ShowDoneMark);
        Assert.False(group.HasProblem);
        Assert.Contains(verdict, group.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain("허용", group.Summary, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AssistantToolNames.RunMenuCommand, "grade=now,status=done", "허용")]
    [InlineData(AssistantToolNames.ChangeSetting, "status=changed,key=editor.tabSize,old=4,new=8", "허용")]
    [InlineData(AssistantToolNames.ChangeSetting, "status=unchanged,key=editor.tabSize,old=4,new=4", Unchanged)]
    [InlineData(AssistantToolNames.ChangeSetting, "status=changed,key=editor.fontFamily,old=\"a, status=needs_user\",new=\"b\"", "허용")] // 전 값의 글은 상태가 아니다
    [InlineData(AssistantToolNames.ChangeSetting, "status=changed,key=editor.fontFamily,old=\"a,running=true\",new=\"b\"", "허용")]
    [InlineData(AssistantToolNames.RunMenuCommand, "grade=now,status=done,wanted=on", "허용")]
    public void A_finished_call_is_marked_as_done_without_a_reason_line(string tool, string note, string verdict)
    {
        var chat = Chat((tool, AiToolJudgement.Allowed, note));
        var card = Card(chat);

        Assert.Equal((verdict, "✓"), (card.Verdict, card.Mark));
        Assert.Null(card.Reason); // 성공 메모를 「사유 코드 …」 로 보이지 않는다
        Assert.Equal("✓", Group(chat).Mark);
    }

    /// <summary>일부 CLI 드라이버는 Oranda 에 닿지 않은 호출도 오류 표시가 없으면 허용으로 낸다. 상태를 받지 못한 실행은 했다고 보이지 않는다.</summary>
    [Theory]
    [InlineData(AssistantToolNames.RunMenuCommand, null)]
    [InlineData(AssistantToolNames.ChangeSetting, null)]
    [InlineData(AssistantToolNames.ChangeSetting, "audit_failed")]
    public void An_action_without_a_status_is_not_confirmed(string tool, string? note)
    {
        var chat = Chat((tool, AiToolJudgement.Allowed, note));

        Assert.Equal((Unconfirmed, "!"), (Card(chat).Verdict, Card(chat).Mark));
        Assert.Equal("!", Group(chat).Mark);
    }

    [Theory]
    [InlineData(AssistantToolNames.SearchOranda)]
    [InlineData(AssistantToolNames.ReadManual)]
    public void Reading_tools_need_no_status(string tool)
    {
        var chat = Chat((tool, AiToolJudgement.Allowed, null));

        Assert.Equal(("허용", "✓"), (Card(chat).Verdict, Card(chat).Mark));
    }

    [Fact]
    public void A_refused_action_keeps_its_verdict_and_reason()
    {
        var chat = Chat((AssistantToolNames.RunMenuCommand, AiToolJudgement.Denied, AgentErrorCodes.CommandDenied));

        Assert.Equal(("거부", "!"), (Card(chat).Verdict, Card(chat).Mark));
        Assert.Equal(ToolCardText.ReasonText(AgentErrorCodes.CommandDenied), Card(chat).Reason);
    }

    [Fact]
    public void A_problem_in_the_group_wins_over_a_waiting_call()
    {
        var chat = Chat(
            (AssistantToolNames.RunMenuCommand, AiToolJudgement.Allowed, "grade=confirm,status=needs_user"),
            (AssistantToolNames.ChangeSetting, AiToolJudgement.Failed, AgentErrorCodes.SettingsReadOnly));

        Assert.Equal("!", Group(chat).Mark);
        Assert.Contains(Waiting + " 1 · 실패 1", Group(chat).Summary, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Waiting)]
    [InlineData(Started)]
    [InlineData(Unchanged)]
    [InlineData(Unconfirmed)]
    public void Each_new_text_has_its_english_entry(string text) =>
        Assert.True(LiteralTranslator.Table.ContainsKey(text), "literals-en 없음: " + text);

    [Theory]
    [InlineData("grade=confirm,status=needs_user", Waiting)]
    [InlineData("grade=now,status=done,running=true", Started)]
    public void The_problem_report_and_the_exported_report_do_not_call_an_unfinished_action_allowed(string note, string verdict)
    {
        var chat = Chat((AssistantToolNames.RunMenuCommand, AiToolJudgement.Allowed, note));

        var report = ProblemReportBuilder.Build(new ProblemReportInput
        {
            CreatedAt = DateTimeOffset.UnixEpoch, TimeZone = TimeZoneInfo.Utc, Conversation = [.. chat.Entries.Select(e => (DateTime.UnixEpoch, e))],
        }).ReportMd;
        var line = Assert.Single(report.Split('\n'), l => l.Contains(AssistantToolNames.RunMenuCommand, StringComparison.Ordinal));
        Assert.Contains(verdict, line, StringComparison.Ordinal);
        Assert.DoesNotContain("허용", line, StringComparison.Ordinal);

        var source = new AiTuningReportSource(DateTimeOffset.UnixEpoch, null, null, false, "SELECT 1 FROM dual", [new AiTuningReportTurn(0, new TuningResult("요약", [], [], []), [])]);
        Assert.Equal(verdict, Assert.Single(AiTuningReportAssembler.Build(source, "대화", chat.Entries).Tools).Verdict);
    }

    [Fact]
    public Task The_card_uses_the_colours_of_the_group_header() => Ui.Run(() =>
    {
        var chat = Chat(
            ("get_table_stats", AiToolJudgement.Allowed, null),
            ("run_query", AiToolJudgement.Denied, "level"),
            (AssistantToolNames.RunMenuCommand, AiToolJudgement.Allowed, "grade=confirm,status=needs_user"));
        var window = new Window { Width = 460, Height = 760, Content = new AiChatView { DataContext = chat } };
        window.Show();
        try
        {
            HeadlessHost.Pump(4);
            window.UpdateLayout();
            var marks = window.GetVisualDescendants().OfType<Expander>().Where(e => e.Name == "ToolCard").Select(Mark).ToList();

            Assert.Equal(["✓", "!", "…"], marks.Select(m => m.Text));
            Assert.Equal(Colour(window, "OrandaSuccessForegroundBrush"), marks[0].Colour);
            Assert.Equal(Colour(window, "OrandaWarningForegroundBrush"), marks[1].Colour);
            Assert.DoesNotContain(marks[2].Colour, new[] { marks[0].Colour, marks[1].Colour });

            var header = Mark(Assert.Single(window.GetVisualDescendants().OfType<Control>(), c => c.Name == "ToolGroupToggle"));
            Assert.Equal(marks[1], header);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData("grade=confirm,status=needs_user")]
    [InlineData("grade=now,status=done,running=true")]
    public Task The_header_of_an_unfinished_group_shows_the_neutral_mark(string note) => Ui.Run(() =>
    {
        var chat = Chat((AssistantToolNames.RunMenuCommand, AiToolJudgement.Allowed, note));
        var window = new Window { Width = 460, Height = 760, Content = new AiChatView { DataContext = chat } };
        window.Show();
        try
        {
            HeadlessHost.Pump(4);
            window.UpdateLayout();
            var header = Mark(Assert.Single(window.GetVisualDescendants().OfType<Control>(), c => c.Name == "ToolGroupToggle"));

            Assert.Equal("…", header.Text);
            Assert.NotEqual(Colour(window, "OrandaSuccessForegroundBrush"), header.Colour);
        }
        finally
        {
            window.Close();
        }
    });

    private static AiChatViewModel Chat(params (string Tool, AiToolJudgement Judgement, string? Note)[] calls)
    {
        var chat = new AiChatViewModel();
        chat.BeginTurn("부탁");
        for (var i = 0; i < calls.Length; i++)
        {
            var id = "c" + i;
            chat.Apply(new AiToolCall(id, calls[i].Tool, "{}"));
            chat.Apply(new AiToolResult(id, calls[i].Tool, 40, calls[i].Judgement, calls[i].Note));
        }

        return chat;
    }

    private static ChatToolEntry Card(AiChatViewModel chat) => Assert.Single(chat.Entries.OfType<ChatToolEntry>());

    private static ChatToolGroup Group(AiChatViewModel chat) => Assert.Single(chat.Entries.OfType<ChatToolGroupEntry>()).Group;

    /// <summary>보이는 표식 글 하나와 그 색.</summary>
    private static (string? Text, Color Colour) Mark(Control host)
    {
        var mark = Assert.Single(host.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && (t.Text is "✓" or "!" or "…"));
        return (mark.Text, Assert.IsAssignableFrom<ISolidColorBrush>(mark.Foreground).Color);
    }

    private static Color Colour(Window window, string key)
    {
        Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out var brush), key);
        return Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
    }
}
