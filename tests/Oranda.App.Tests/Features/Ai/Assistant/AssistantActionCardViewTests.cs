using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Oranda.App.Features.Ai.Assistant.Run;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>실행·저장 카드가 대화 창에 그려지고, 대화가 답하는 중에도 단추가 눌리며, 누른 뒤에는 알림을 보이고 꺼진다.</summary>
[ResetUiLanguage]
[Collection("GridEditStatics")]
public sealed class AssistantActionCardViewTests
{
    [Fact]
    public Task The_card_shows_the_statement_and_its_button_works_while_the_chat_is_busy() => HeadlessHost.Run(async () =>
    {
        var pressed = 0;
        var card = new AssistantActionCard(
            AssistantRunText.RunTitle, "AI·TB 컬럼 목록", "SELECT * FROM all_tab_columns", AssistantRunText.RunNote, AssistantRunText.Run,
            _ =>
            {
                pressed++;
                return Task.FromResult(new AssistantActionResult("실행했습니다 · 3행", Finished: true));
            });
        var chat = new AiChatViewModel();
        chat.BeginTurn("TB_ 컬럼 목록 돌려서 엑셀로");
        chat.AddCard(card);
        chat.IsBusy = true;
        var window = new Window { Width = 460, Height = 760, Content = new AiChatView { DataContext = chat } };
        window.Show();
        try
        {
            HeadlessHost.Pump(4);
            window.UpdateLayout();
            T Part<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

            Assert.Equal(AssistantRunText.RunTitle, Part<TextBlock>("ActionCardTitle").Text);
            Assert.Equal("대상: AI·TB 컬럼 목록", Part<TextBlock>("ActionCardTarget").Text);
            Assert.Equal("SELECT * FROM all_tab_columns", Part<SelectableTextBlock>("ActionCardDetail").Text);
            Assert.False(Part<TextBlock>("ActionCardStatus").IsVisible);
            var act = Part<Button>("ActionCardAct");
            Assert.Equal("실행", act.Content);
            Assert.True(act.IsEffectivelyEnabled);

            var at = act.TranslatePoint(new Point(act.Bounds.Width / 2, act.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            await HeadlessHost.WaitUntil(() => card.IsFinished);
            HeadlessHost.Pump(2);

            Assert.Equal(1, pressed);
            Assert.False(act.IsEffectivelyEnabled);
            Assert.False(Part<Button>("ActionCardDismiss").IsEffectivelyEnabled);
            Assert.True(Part<TextBlock>("ActionCardStatus").IsVisible);
            Assert.Equal("실행했습니다 · 3행", Part<TextBlock>("ActionCardStatus").Text);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task A_save_card_without_a_statement_hides_the_detail_and_keeps_the_button_after_a_retryable_failure() => HeadlessHost.Run(async () =>
    {
        var card = new AssistantActionCard(
            "Excel 로 저장", "AI·주문", null, AssistantRunText.SaveNote, AssistantRunText.Save,
            _ => Task.FromResult(new AssistantActionResult(AssistantRunText.NoResultYet, Finished: false)));
        var chat = new AiChatViewModel();
        chat.BeginTurn("엑셀로");
        chat.AddCard(card);
        var window = new Window { Width = 460, Height = 760, Content = new AiChatView { DataContext = chat } };
        window.Show();
        try
        {
            HeadlessHost.Pump(4);
            T Part<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

            Assert.DoesNotContain(window.GetVisualDescendants().OfType<SelectableTextBlock>(), c => c.Name == "ActionCardDetail" && c.IsEffectivelyVisible);
            await card.ActCommand.ExecuteAsync(null);
            HeadlessHost.Pump(2);

            Assert.True(Part<Button>("ActionCardAct").IsEffectivelyEnabled); // 실행한 뒤 다시 누를 수 있다
            Assert.Equal(AssistantRunText.NoResultYet, Part<TextBlock>("ActionCardStatus").Text);
        }
        finally
        {
            window.Close();
        }
    });
}
