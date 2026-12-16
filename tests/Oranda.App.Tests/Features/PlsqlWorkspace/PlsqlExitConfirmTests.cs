using Avalonia.Threading;
using Oranda.App.Features.DedicatedSession;
using Oranda.App.Features.PlsqlEditor;
using Oranda.App.Features.PlsqlWorkspace;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Docking;
using Oranda.App.Tests.Features.DedicatedSession;
using Oranda.App.Tests.Features.PlsqlEditor;
using Oranda.App.Tests.Features.Roles;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Features;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.PlsqlWorkspace;

/// <summary>
/// 앱을 끝낼 때 고친 PL/SQL 탭: 「PL/SQL 작업 공간 저장·복원」 이 꺼져 있으면 글이 어디에도 남지 않으므로 저장할지 묻는다.
/// 켜져 있으면 작업 공간 파일이 글을 보존하므로 SQL 탭처럼 묻지 않는다.
/// </summary>
[Collection(PlsqlStatics.Name)]
public sealed class PlsqlExitConfirmTests
{
    private static async Task WithEditedTabAsync(bool workspaceOn, SaveChoice answer, Func<GatedShell, EditorDialogs, PlsqlEditorViewModel, Task> body)
    {
        var gate = new FakeFeatureGate();
        if (!workspaceOn)
        {
            gate.Disable(FeatureIds.PlsqlWorkspace);
        }

        using var shell = new GatedShell(gate);
        var persistence = Assert.Single(shell.Services.GetStartupTasks().OfType<PlsqlWorkspacePersistence>());
        await persistence.RunAsync(CancellationToken.None);
        await HeadlessHost.WaitUntil(() => persistence.Persisting is not null);
        var dialogs = new EditorDialogs(answer);
        SqlEditorHost.Current.Dialogs = dialogs;
        var tab = new PlsqlEditorViewModel();
        tab.StartNew(PlsqlEditorCommandHandler.NewTemplate, null);
        tab.Editor.Document.Insert(0, "-- mine\n");
        try
        {
            PlsqlWorkspaceRouter.For(shell.Services.GetRequiredService<DockWorkspace>(), shell.Services).Place(tab);
            Dispatcher.UIThread.RunJobs();
            Assert.True(tab.NeedsSaveConfirm);
            await body(shell, dialogs, tab);
        }
        finally
        {
            PlsqlEditorViewModel.Active = null;
        }
    }

    [Theory]
    [InlineData(SaveChoice.Cancel)]
    [InlineData(SaveChoice.DontSave)]
    public Task Exit_asks_about_an_edited_tab_when_workspaces_are_not_kept(SaveChoice answer) => HeadlessHost.Run(() =>
        WithEditedTabAsync(workspaceOn: false, answer, async (shell, dialogs, tab) =>
        {
            var result = await DedicatedSessionCommands.ConfirmExitAsync(shell.Services, CancellationToken.None);

            Assert.Single(dialogs.SaveAsked);
            Assert.Equal(answer == SaveChoice.Cancel ? ExitConfirmResult.Cancelled : ExitConfirmResult.Proceed, result);
            Assert.Contains("-- mine", tab.Editor.Document.Text, StringComparison.Ordinal);
        }));

    [Fact]
    public Task Exit_does_not_ask_when_the_workspace_file_keeps_the_text() => HeadlessHost.Run(() =>
        WithEditedTabAsync(workspaceOn: true, SaveChoice.Cancel, async (shell, dialogs, _) =>
        {
            Assert.Equal(ExitConfirmResult.Proceed, await DedicatedSessionCommands.ConfirmExitAsync(shell.Services, CancellationToken.None));
            Assert.Empty(dialogs.SaveAsked);
        }));
}
