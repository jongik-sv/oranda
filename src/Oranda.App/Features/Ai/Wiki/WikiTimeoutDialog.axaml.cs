using Avalonia.Controls;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>위키 시간 제한 창. 고른 제한(초), 취소·닫기면 null.</summary>
public partial class WikiTimeoutDialog : Window
{
    public WikiTimeoutDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is WikiTimeoutDialogViewModel model)
            {
                model.CloseRequested += (_, seconds) => Close(seconds);
            }
        };
        Opened += (_, _) => this.FindControl<NumericUpDown>("MinutesBox")?.Focus();
    }

    /// <summary><paramref name="owner"/> 위에 모달로 띄운다. <paramref name="currentSeconds"/> 는 지금 제한(초).</summary>
    public static async Task<int?> ShowAsync(Window owner, int currentSeconds)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return await new WikiTimeoutDialog { DataContext = new WikiTimeoutDialogViewModel(currentSeconds) }.ShowDialog<int?>(owner).ConfigureAwait(true);
    }
}
