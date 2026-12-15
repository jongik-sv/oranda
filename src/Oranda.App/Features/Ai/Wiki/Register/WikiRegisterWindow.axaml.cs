using Avalonia.Controls;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>「위키에 등록」 창(모달). [등록] 이면 결과, 취소·닫기면 null.</summary>
public partial class WikiRegisterWindow : Window
{
    public WikiRegisterWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is WikiRegisterViewModel model)
            {
                model.CloseRequested += (_, result) => Close(result);
            }
        };
        Opened += (_, _) => this.FindControl<TextBox>("QuestionBox")?.Focus();
    }

    /// <summary><paramref name="owner"/> 위에 모달로 띄운다.</summary>
    public static async Task<WikiRegisterResult?> ShowAsync(Window owner, WikiRegisterViewModel model)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(model);
        var result = await new WikiRegisterWindow { DataContext = model }.ShowDialog<WikiRegisterResult?>(owner).ConfigureAwait(true);
        return result ?? model.Result;
    }
}
