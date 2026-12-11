using Avalonia.Controls;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>위키 방식 고르기 창. 고른 방식, 취소·닫기면 null.</summary>
public partial class WikiMethodDialog : Window
{
    public WikiMethodDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is WikiMethodDialogViewModel model)
            {
                model.CloseRequested += (_, choice) => Close(choice);
            }
        };
    }

    /// <summary><paramref name="owner"/> 위에 모달로 띄운다.</summary>
    public static async Task<WikiMethodChoice?> ShowAsync(Window owner, WikiMethodRequest request)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return await new WikiMethodDialog { DataContext = new WikiMethodDialogViewModel(request) }.ShowDialog<WikiMethodChoice?>(owner).ConfigureAwait(true);
    }
}
