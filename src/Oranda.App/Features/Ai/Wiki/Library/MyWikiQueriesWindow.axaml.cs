using Avalonia.Controls;
using Avalonia.Input;

namespace Oranda.App.Features.Ai.Wiki.Library;

/// <summary>「내 위키 쿼리」 창(비모달, 하나만 — <see cref="MyWikiQueriesCommands.ShowAsync"/>). 일은 모두 <see cref="MyWikiQueriesViewModel"/> 이 한다.</summary>
public sealed partial class MyWikiQueriesWindow : Window
{
    public MyWikiQueriesWindow()
    {
        InitializeComponent();
        MoveButton.Click += (_, _) => OpenMoveMenu();
        QueriesList.DoubleTapped += OnQueryDoubleTapped;
    }

    private MyWikiQueriesViewModel? Vm => DataContext as MyWikiQueriesViewModel;

    /// <summary>「다른 업무로 옮기기…」: SQL 위키가 준비된 다른 업무를 메뉴로 보이고, 고른 업무로 옮긴다.</summary>
    internal MenuFlyout? OpenMoveMenu()
    {
        if (Vm is not { } vm || vm.MoveTargets.Count == 0)
        {
            return null;
        }

        var menu = new MenuFlyout();
        foreach (var target in vm.MoveTargets)
        {
            menu.Items.Add(new MenuItem
            {
                Header = target.Label,
                Command = vm.MoveCommand,
                CommandParameter = target,
            });
        }

        menu.ShowAt(MoveButton);
        return menu;
    }

    private void OnQueryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Vm is { } vm && vm.OpenInEditorCommand.CanExecute(null))
        {
            vm.OpenInEditorCommand.Execute(null);
        }
    }
}
