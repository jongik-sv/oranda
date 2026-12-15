using Avalonia.Controls;

namespace Oranda.App.Features.Ai.Wiki.Areas;

/// <summary>「업무 관리」 창(비모달, 하나만 — <see cref="WikiAreasCommands.ShowAsync"/>). 일은 모두 <see cref="WikiAreasViewModel"/> 이 한다.</summary>
public sealed partial class WikiAreasWindow : Window
{
    public WikiAreasWindow()
    {
        InitializeComponent();
        CloseButton.Click += (_, _) => Close();
        Activated += (_, _) => _ = (DataContext as WikiAreasViewModel)?.Refresh(); // 칩 메뉴에서 바꾼 것을 따라간다
    }
}
