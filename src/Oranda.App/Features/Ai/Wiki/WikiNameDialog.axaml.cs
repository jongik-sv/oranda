using Avalonia.Controls;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>위키 이름 바꾸기 창. 새 이름, 취소·닫기면 null.</summary>
public partial class WikiNameDialog : Window
{
    public WikiNameDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is WikiNameDialogViewModel model)
            {
                model.CloseRequested += (_, name) => Close(name);
            }
        };
        Opened += (_, _) =>
        {
            var box = this.FindControl<TextBox>("NameBox");
            box?.Focus();
            box?.SelectAll();
        };
    }

    /// <summary><paramref name="owner"/> 위에 모달로 띄운다.</summary>
    public static async Task<string?> ShowAsync(Window owner, WikiRenameRequest request)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return await new WikiNameDialog { DataContext = new WikiNameDialogViewModel(request) }.ShowDialog<string?>(owner).ConfigureAwait(true);
    }
}
