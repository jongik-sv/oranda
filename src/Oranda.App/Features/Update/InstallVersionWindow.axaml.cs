using Avalonia.Controls;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;

namespace Oranda.App.Features.Update;

/// <summary>다른 버전 설치 창(도움말 &gt; 다른 버전 설치…). 비모달이며 하나만 뜬다(다시 부르면 앞으로 가져온다).</summary>
public partial class InstallVersionWindow : Window
{
    private static InstallVersionWindow? _open;

    public InstallVersionWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is InstallVersionViewModel vm)
            {
                vm.CloseRequested += (_, _) => Close();
                vm.Confirm = ConfirmAsync;
            }
        };
        Closed += (_, _) =>
        {
            if (ReferenceEquals(_open, this))
            {
                _open = null;
            }
        };
    }

    /// <summary>열려 있는 창(없으면 null). 시험이 살펴본다.</summary>
    internal static InstallVersionWindow? Open => _open;

    /// <summary>창을 만들어 보인다. 이미 열려 있으면 앞으로 가져온다.</summary>
    public static InstallVersionWindow ShowFor(UpdateService service, ShellController shell)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(shell);
        if (_open is { } existing)
        {
            existing.Activate();
            return existing;
        }

        var window = new InstallVersionWindow { DataContext = new InstallVersionViewModel(service, shell.Text) };
        _open = window;
        if (shell.MainWindow is { IsVisible: true } owner)
        {
            window.Show(owner);
        }
        else
        {
            window.Show();
        }

        return window;
    }

    // 「설치」(Enter)·「취소」(Esc) 두 단추 확인. 창을 그냥 닫으면 취소.
    private async Task<bool> ConfirmAsync(string title, string message, string yes, string no)
    {
        var answer = -1;
        var dialog = AvaloniaEditorDialogs.BuildButtonsDialog(title, message, [yes, no], 0, i => answer = i);
        await dialog.ShowDialog(this).ConfigureAwait(true);
        return answer == 0;
    }
}
