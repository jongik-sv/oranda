using Avalonia.Threading;
using Oranda.App.Features.PlsqlEditor;
using Oranda.App.Features.PlsqlWorkspace;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Docking;
using Oranda.App.Tests.Features.PlsqlEditor;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Shell;

namespace Oranda.App.Tests.Features.PlsqlWorkspace;

/// <summary>
/// PL/SQL 편집기가 앞에 있으면 포맷·코드 조각은 쓸 수 없다(매뉴얼과 같다). 전에는 켜져 있어서 뒤에 가려진 SQL 탭의 글을 말없이 고쳤다.
/// </summary>
[Collection(PlsqlStatics.Name)]
public sealed class PlsqlHidesSqlTabCommandsTests
{
    [Theory]
    [InlineData("oranda.format.document")]
    [InlineData("oranda.format.statement")]
    [InlineData("oranda.edit.insertSnippet")]
    public Task Commands_that_only_know_sql_tabs_are_off_while_a_plsql_tab_is_in_front(string id) => HeadlessHost.Run(async () =>
    {
        using var h = new ShellHarness();
        foreach (var wiring in h.Services.GetStartupTasks().OfType<SqlEditorDockWiring>())
        {
            await wiring.RunAsync(CancellationToken.None);
        }

        Dispatcher.UIThread.RunJobs();
        var registry = h.Get<ICommandRegistry>();
        var keys = h.Get<IContextKeys>();
        await registry.ExecuteAsync("oranda.file.newSqlEditor", keys);
        Dispatcher.UIThread.RunJobs();
        var sql = SqlEditorHost.Current.Active!;
        sql.Document.Text = "select a,b from t";
        Assert.True(registry.CanExecute(id, keys));

        var tab = new PlsqlEditorViewModel();
        tab.StartNew(PlsqlEditorCommandHandler.NewTemplate, null);
        try
        {
            PlsqlWorkspaceRouter.For(h.Get<DockWorkspace>(), h.Services).Place(tab);
            Dispatcher.UIThread.RunJobs();

            Assert.False(registry.CanExecute(id, keys));
            await registry.ExecuteAsync(id, keys);
            Assert.Equal("select a,b from t", sql.Document.Text);

            // SQL 탭이 다시 앞에 오면 켜진다.
            var dock = h.Get<DockWorkspace>();
            dock.Activate(dock.Documents.Single(d => d.Panel is SqlWorkspaceViewModel));
            Dispatcher.UIThread.RunJobs();
            Assert.True(registry.CanExecute(id, keys));
        }
        finally
        {
            PlsqlEditorViewModel.Active = null;
        }
    });
}
