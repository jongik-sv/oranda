using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Features.Update;
using Oranda.App.Tests.Shell.Headless;
using Xunit;

namespace Oranda.App.Tests.Features.Ai;

/// <summary>AI 대화 입력칸의 높이를 위 경계의 손잡이로 바꾼다(사용자 요청 2026-12-16).</summary>
public class AiChatInputResizeTests
{
    private const string LongText = "한 줄\n두 줄\n세 줄\n네 줄\n다섯 줄\n여섯 줄\n일곱 줄\n여덟 줄\n아홉 줄\n열 줄";

    /// <summary>대화 창 하나. 설정 서비스는 <paramref name="settings"/>(없으면 이번 화면에서만 크기를 기억한다).</summary>
    private sealed class Rig : IDisposable
    {
        public Rig(SettingsService? settings = null, double height = 600)
        {
            View = new AiChatView { DataContext = new AiChatViewModel(), InputSettings = () => settings };
            Window = new Window { Width = 420, Height = height, Content = View };
            Window.Show();
            Settle();
        }

        public AiChatView View { get; }

        public Window Window { get; }

        public TextBox Box => View.FindControl<TextBox>("DraftBox")!;

        public ScrollViewer Conversation => View.FindControl<ScrollViewer>("ConversationScroll")!;

        public Border Handle => View.FindControl<Border>("InputResizeHandle")!;

        public void Settle() => HeadlessHost.Settle(Window);

        public Point Grip() => Handle.TranslatePoint(new Point(Handle.Bounds.Width / 2, Handle.Bounds.Height / 2), Window)!.Value;

        /// <summary>손잡이를 잡아 세로로 끈다(위가 음수). 실제 끌기처럼 나눠 움직인다.</summary>
        public void Drag(double dy)
        {
            var from = Grip();
            Window.MouseDown(from, MouseButton.Left);
            foreach (var part in new[] { 0.25, 0.6, 1 })
            {
                Window.MouseMove(from + new Point(0, dy * part));
                Settle();
            }

            Assert.Contains("dragging", Handle.Classes);

            Window.MouseUp(from + new Point(0, dy), MouseButton.Left);
            Settle();
            Assert.DoesNotContain("dragging", Handle.Classes);
        }

        public void DoubleClick()
        {
            var at = Grip();
            for (var i = 0; i < 2; i++)
            {
                Window.MouseDown(at, MouseButton.Left);
                Window.MouseUp(at, MouseButton.Left);
            }

            Settle();
        }

        public void Dispose() => Window.Close();
    }

    [Fact]
    public Task Dragging_the_handle_up_makes_the_input_taller_and_the_conversation_shorter() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        var (box, conversation) = (rig.Box.Bounds.Height, rig.Conversation.Bounds.Height);

        rig.Drag(-150);
        Assert.Equal(box + 150, rig.Box.Bounds.Height, 1.0);
        Assert.Equal(conversation - 150, rig.Conversation.Bounds.Height, 1.0);

        rig.Drag(60);
        Assert.Equal(box + 90, rig.Box.Bounds.Height, 1.0);
    });

    /// <summary>정한 높이는 글의 길이와 상관없이 그대로다. 정하지 않았으면 전처럼 글에 맞춰 늘고 상한이 있다.</summary>
    [Fact]
    public Task A_chosen_height_stays_while_typing_and_the_default_grows_with_the_text() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        var empty = rig.Box.Bounds.Height;
        rig.Box.Text = LongText;
        rig.Settle();
        Assert.True(rig.Box.Bounds.Height > empty);
        Assert.Equal(120, rig.Box.Bounds.Height, 1.0);

        rig.Drag(-80);
        var chosen = rig.Box.Bounds.Height;
        Assert.Equal(200, chosen, 1.0);
        rig.Box.Text = string.Empty;
        rig.Settle();
        Assert.Equal(chosen, rig.Box.Bounds.Height, 1.0);
    });

    [Fact]
    public Task The_input_never_gets_smaller_than_before_nor_hides_the_conversation() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        rig.Drag(-2000);
        Assert.Equal(80, rig.Conversation.Bounds.Height, 1.0);

        rig.Drag(2000);
        Assert.Equal(48, rig.Box.Bounds.Height, 1.0);
        Assert.True(rig.Handle.IsEffectivelyVisible);
    });

    /// <summary>가장 작은 자동 높이에서 아래로 끌면 아무것도 고정되지 않는다: 글을 쓰면 전처럼 늘어난다.</summary>
    [Fact]
    public Task Dragging_the_smallest_automatic_input_down_keeps_it_automatic() => HeadlessHost.Run(async () =>
    {
        var settings = new SettingsService(new MemorySettingsStore());
        using var rig = new Rig(settings);
        rig.Drag(40);
        await rig.View.InputResizer.LastSave;
        Assert.Null(settings.Current.Ai.ChatInputHeight);

        rig.Box.Text = LongText;
        rig.Settle();
        Assert.Equal(120, rig.Box.Bounds.Height, 1.0);
    });

    /// <summary>창이 작아지면 함께 줄고, 다시 커지면 정한 높이로 돌아온다. 보내기 단추는 늘 보인다.</summary>
    [Fact]
    public Task A_small_window_shrinks_the_input_for_the_time_being() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig(height: 700);
        rig.Drag(-250);
        var chosen = rig.Box.Bounds.Height;

        rig.Window.Height = 320;
        rig.Settle();
        rig.Settle();
        Assert.True(rig.Box.Bounds.Height < chosen);
        Assert.Equal(80, rig.Conversation.Bounds.Height, 1.0);
        var send = rig.View.FindControl<Button>("SendButton")!;
        Assert.True(send.TranslatePoint(new Point(0, send.Bounds.Height), rig.Window)!.Value.Y <= 320);

        rig.Window.Height = 700;
        rig.Settle();
        rig.Settle();
        Assert.Equal(chosen, rig.Box.Bounds.Height, 1.0);
    });

    [Fact]
    public Task The_height_is_kept_for_the_next_window_and_a_double_click_goes_back_to_automatic() => HeadlessHost.Run(async () =>
    {
        var settings = new SettingsService(new MemorySettingsStore());
        double chosen;
        using (var rig = new Rig(settings))
        {
            rig.Drag(-100);
            chosen = rig.Box.Bounds.Height;
            await rig.View.InputResizer.LastSave;
            Assert.Equal(chosen, settings.Current.Ai.ChatInputHeight!.Value, 1.0);
        }

        using (var rig = new Rig(settings))
        {
            Assert.Equal(chosen, rig.Box.Bounds.Height, 1.0);
            rig.DoubleClick();
            await rig.View.InputResizer.LastSave;
            Assert.Null(settings.Current.Ai.ChatInputHeight);
            Assert.Equal(48, rig.Box.Bounds.Height, 1.0);
        }

        using (var rig = new Rig(settings))
        {
            Assert.Equal(48, rig.Box.Bounds.Height, 1.0);
        }
    });

    /// <summary>그냥 누르기만 하면 자동 높이가 고정되지 않는다. 손으로 고친 이상한 값은 범위 안으로 읽는다.</summary>
    [Fact]
    public Task A_plain_click_changes_nothing_and_odd_saved_values_are_put_in_range() => HeadlessHost.Run(async () =>
    {
        var settings = new SettingsService(new MemorySettingsStore());
        using (var rig = new Rig(settings))
        {
            rig.Drag(0);
            await rig.View.InputResizer.LastSave;
            Assert.Null(settings.Current.Ai.ChatInputHeight);
        }

        foreach (var (saved, shown) in new[] { (-5d, 48d), (double.NaN, 48d), (99_999d, double.NaN) })
        {
            await settings.UpdateAsync(s => s with { Ai = s.Ai with { ChatInputHeight = saved } });
            using var rig = new Rig(settings);
            rig.Settle();
            if (double.IsNaN(shown))
            {
                Assert.Equal(80, rig.Conversation.Bounds.Height, 1.0);
            }
            else
            {
                Assert.Equal(shown, rig.Box.Bounds.Height, 1.0);
            }
        }
    });

    /// <summary>맨 아래를 보고 있었으면 입력칸을 키워도 마지막 줄이 보인다.</summary>
    [Fact]
    public Task The_last_lines_stay_in_view_when_the_input_grows() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        var vm = (AiChatViewModel)rig.View.DataContext!;
        for (var i = 0; i < 30; i++)
        {
            vm.BeginTurn("질문 " + i);
        }

        rig.Settle();
        rig.Conversation.ScrollToEnd();
        rig.Settle();
        rig.Drag(-150);
        rig.Settle();

        var scroll = rig.Conversation;
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
        Assert.Equal(scroll.Extent.Height, scroll.Offset.Y + scroll.Viewport.Height, 2.0);
    });
}
