using Avalonia.Controls;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>「SQL 파일로 자동 등록」 창(비모달, 하나만 — <see cref="WikiAutoRegisterCommands.ShowAsync"/>). 일은 모두 <see cref="WikiAutoRegisterViewModel"/> 이 한다.</summary>
public sealed partial class WikiAutoRegisterWindow : Window
{
    public WikiAutoRegisterWindow()
    {
        InitializeComponent();
        CloseButton.Click += (_, _) => Close();
    }
}
