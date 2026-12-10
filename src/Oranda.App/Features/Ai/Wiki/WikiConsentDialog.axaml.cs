using Avalonia.Controls;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>위키 확인 창. 「붙이기」 면 true, 취소·닫기면 false.</summary>
public partial class WikiConsentDialog : Window
{
    public WikiConsentDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is WikiConsentViewModel model)
            {
                model.CloseRequested += (_, confirmed) => Close(confirmed);
            }
        };
    }

    /// <summary><paramref name="owner"/> 위에 모달로 띄운다. 창을 그냥 닫으면(결과 없음) 취소로 본다.</summary>
    public static async Task<bool> ShowAsync(Window owner, WikiConsentRequest request)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return await new WikiConsentDialog { DataContext = new WikiConsentViewModel(request) }.ShowDialog<bool?>(owner).ConfigureAwait(true) == true;
    }
}
