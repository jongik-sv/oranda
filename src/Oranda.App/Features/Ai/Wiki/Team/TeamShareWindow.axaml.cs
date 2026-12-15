using Avalonia.Controls;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>「팀에 올리기」 창(비모달, 하나만 — <see cref="TeamShareCommands.ShowAsync"/>). 일은 모두 <see cref="TeamShareViewModel"/> 이 한다.</summary>
public sealed partial class TeamShareWindow : Window
{
    public TeamShareWindow()
    {
        InitializeComponent();
        Closed += (_, _) => (DataContext as TeamShareViewModel)?.OnClosed(); // 미리 보고 올리지 않았으면 준비를 지운다
    }
}
