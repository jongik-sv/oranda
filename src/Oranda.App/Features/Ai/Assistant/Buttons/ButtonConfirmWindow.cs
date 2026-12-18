using Avalonia.Controls;
using Avalonia.Media;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Shell.Controls;

namespace Oranda.App.Features.Ai.Assistant.Buttons;

/// <summary>
/// 대화 패널이 대화상자에 막혀 있을 때(기본 배치: 대화가 주 창에 붙어 있다) 맨 위 대화상자가 주인인 작은 확인 창(설계 2026-12-18 wiki-app-tools-and-buttons C).
/// 「AI 가 「실행」 단추를 누르려 합니다」 · 창 이름 · 「취소」·「누르기」. 이 창 자신에 <see cref="AssistantButtons.HiddenProperty"/> 를 달아 AI 가 스스로 승인하지 못한다.
/// 「누르기」: 이 창을 없는 셈 치고 다시 본 뒤, 누를 수 없으면 까닭을 보이고 남는다. 누를 수 있으면 이 창을 먼저 닫고 누른다.
/// </summary>
internal sealed class ButtonConfirmWindow : Window
{
    private readonly TextBlock _status;
    private readonly Button _press;

    /// <param name="button">단추 이름(UI 글).</param>
    /// <param name="window">창 이름.</param>
    /// <param name="whyNot">이 창을 없는 셈 치고 지금도 누를 수 있는지 본다. 누를 수 있으면 null.</param>
    /// <param name="press">이 창을 닫은 뒤 다시 보고 누른다.</param>
    public ButtonConfirmWindow(string button, string window, Func<Window, string?> whyNot, Func<AssistantRunResult> press)
    {
        ArgumentNullException.ThrowIfNull(whyNot);
        ArgumentNullException.ThrowIfNull(press);
        ButtonName = button ?? throw new ArgumentNullException(nameof(button));
        WindowLabel = window ?? throw new ArgumentNullException(nameof(window));
        AssistantButtons.SetHidden(this, true);
        Title = AssistantButtonText.L(AssistantButtonText.ConfirmTitle);
        DialogShell.AutomationName(this, Title);
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        _press = new Button { Content = AssistantButtonText.L(AssistantButtonText.Press), MinWidth = 80, IsDefault = true, Classes = { "accent" } };
        var cancel = new Button { Content = AssistantButtonText.L(AssistantButtonText.Cancel), MinWidth = 80, IsCancel = true };
        DialogShell.AutomationName(_press, AssistantButtonText.L(AssistantButtonText.Press));
        DialogShell.AutomationName(cancel, AssistantButtonText.L(AssistantButtonText.Cancel));
        ToolTip.SetTip(_press, AssistantButtonText.L(AssistantButtonText.PressTip));
        ToolTip.SetTip(cancel, AssistantButtonText.L(AssistantButtonText.CancelTip));
        Content = DialogShell.Framed(
            new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = AssistantButtonText.F(AssistantButtonText.ConfirmAsk, button), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = AssistantButtonText.F(AssistantButtonText.InWindow, window), TextWrapping = TextWrapping.Wrap, Opacity = 0.8 },
                    _status,
                },
            },
            DialogShell.Buttons(cancel, _press));

        cancel.Click += (_, _) => Close();
        _press.Click += (_, _) =>
        {
            if (whyNot(this) is { } reason)
            {
                ShowStatus(AssistantButtonText.F(AssistantButtonText.NotPressed, reason));
                return;
            }

            Close();
            Result = press();
        };
    }

    /// <summary>누르려는 단추의 이름(UI 글).</summary>
    public string ButtonName { get; }

    /// <summary>그 단추가 있는 창의 이름.</summary>
    public string WindowLabel { get; }

    /// <summary>「누르기」 뒤의 결과(시험이 본다). 아직 누르지 않았으면 null.</summary>
    internal AssistantRunResult? Result { get; private set; }

    /// <summary>「누르기」(시험용).</summary>
    internal Button PressButton => _press;

    /// <summary>알림 줄의 글(시험용). 없으면 빈 글.</summary>
    internal string StatusText => _status.IsVisible ? _status.Text ?? string.Empty : string.Empty;

    private void ShowStatus(string text)
    {
        _status.Text = text;
        _status.IsVisible = true;
    }
}
