using Avalonia.Threading;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.DedicatedSession;
using Oranda.App.Features.MyBatisWorkspace.Hooks;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Docking;
using Oranda.App.Tests.Features.DedicatedSession;
using Oranda.App.Tests.Features.MyBatisWorkspace.Fakes;
using Oranda.App.Tests.Shell.Headless;

namespace Oranda.App.Tests.Features.SqlEditor;

/// <summary>문서 탭 × 로 SQL 작업 공간을 닫을 때의 저장 확인: 고친 탭이 있으면 묻고, 취소하면 남는다. 고친 것이 없으면 바로 닫힌다.</summary>
public sealed class WorkspaceDocumentCloseTests
{
    private static async Task<(DockWorkspace Dock, SqlEditorHost Host)> WiredAsync(ShellHarness h)
    {
        var wiring = h.Services.GetService<IEnumerable<Oranda.Core.Composition.IStartupTask>>()!.OfType<SqlEditorDockWiring>().Single();
        await wiring.RunAsync(default);
        Dispatcher.UIThread.RunJobs();
        return (h.Get<DockWorkspace>(), SqlEditorHost.Current);
    }

    private static SqlEditorViewModel EditedTabInNewWorkspace(SqlEditorHost host, string text)
    {
        host.NewWorkspace();
        var tab = host.NewDocument();
        tab.Document.Insert(0, text);
        return tab;
    }

    [Fact]
    public Task Close_all_asks_each_edited_workspace_in_turn_and_cancel_stops_there() => HeadlessHost.Run(async () =>
    {
        using var h = new ShellHarness(); // 세션 라우터·전용 세션을 아직 만들지 않은 시작 직후 상태
        var (dock, host) = await WiredAsync(h);
        var a = EditedTabInNewWorkspace(host, "select 1 from dual");
        var b = EditedTabInNewWorkspace(host, "select 2 from dual");
        Dispatcher.UIThread.RunJobs();
        var answers = new Queue<SaveChoice>([SaveChoice.DontSave, SaveChoice.Cancel]);
        var asked = new List<string>();
        host.Dialogs = new SequencedSaveDialogs(answers, asked);

        dock.CloseAllDocuments();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal([a.Title, b.Title], asked); // 차례로 묻는다(둘째가 말없이 취소되지 않는다)
        Assert.Null(host.WorkspaceOf(a));
        Assert.NotNull(host.WorkspaceOf(b)); // 취소한 작업 공간은 남는다
        Assert.Contains(dock.Documents, d => ReferenceEquals(d.Panel, host.WorkspaceOf(b)));
    });

    /// <summary>저장 확인에 차례로 답하고 물은 탭 이름을 남긴다.</summary>
    private sealed class SequencedSaveDialogs(Queue<SaveChoice> answers, List<string> asked) : IEditorDialogs
    {
        public Task<string?> PickOpenFileAsync(CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<string?> PickSaveFileAsync(string suggestedName, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<string?> PromptAsync(string title, string initial, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<string?> ChooseAsync(string title, IReadOnlyList<string> items, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<bool> ConfirmAsync(string message, CancellationToken ct) => Task.FromResult(false);

        public Task<bool> PreviewEditAsync(string title, string before, string after, CancellationToken ct) => Task.FromResult(false);

        public Task<SaveChoice> AskSaveChangesAsync(string tabName, CancellationToken ct)
        {
            asked.Add(tabName);
            return Task.FromResult(answers.Dequeue());
        }
    }

    [Fact]
    public Task Document_close_button_asks_to_save_edited_tabs_and_cancel_keeps_the_workspace() => HeadlessHost.Run(async () =>
    {
        using var h = new ShellHarness(); // 세션 라우터 없이도(접속 전) 묻는다
        var (dock, host) = await WiredAsync(h);
        var dialogs = new EditorDialogs(SaveChoice.Cancel);
        host.Dialogs = dialogs;
        var clean = host.NewDocument("select 1");
        host.NewWorkspace();
        var edited = host.NewDocument();
        edited.Document.Insert(0, "select 2 from dual");
        Dispatcher.UIThread.RunJobs();
        var cleanDoc = dock.Documents.Single(d => ReferenceEquals(d.Panel, host.WorkspaceOf(clean)));
        var editedWs = host.WorkspaceOf(edited)!;
        var editedDoc = dock.Documents.Single(d => ReferenceEquals(d.Panel, editedWs));

        Assert.NotNull(dock.CloseConfirm?.Invoke(editedDoc));
        Assert.Null(dock.CloseConfirm!.Invoke(cleanDoc)); // 고친 것이 없으면 묻지 않고 바로 닫는다

        dock.CloseDocument(editedDoc); // 취소
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([edited.Title], dialogs.SaveAsked);
        Assert.Contains(editedDoc, dock.Documents);
        Assert.Contains(editedWs, host.Workspaces);

        var dontSave = new EditorDialogs(SaveChoice.DontSave);
        host.Dialogs = dontSave;
        dock.CloseDocument(editedDoc);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([edited.Title], dontSave.SaveAsked);
        Assert.DoesNotContain(editedDoc, dock.Documents);
        Assert.DoesNotContain(editedWs, host.Workspaces);
    });

    [Fact]
    public Task Close_workspace_command_with_docking_asks_once_and_closes_the_document() => HeadlessHost.Run(async () =>
    {
        using var h = new ShellHarness();
        var (dock, host) = await WiredAsync(h);
        var edited = EditedTabInNewWorkspace(host, "select 3 from dual");
        Dispatcher.UIThread.RunJobs();
        var ws = host.WorkspaceOf(edited)!;
        var dialogs = new EditorDialogs(SaveChoice.DontSave);
        host.Dialogs = dialogs;

        Assert.True(await host.TryCloseWorkspaceAsync(ws, default));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal([edited.Title], dialogs.SaveAsked); // 문서가 따라 닫힐 때 다시 묻지 않는다
        Assert.DoesNotContain(dock.Documents, d => ReferenceEquals(d.Panel, ws));
    });

    /// <summary>저장하지 않은 매퍼 편집이 있는 작업 공간(문장 탭은 탭 단위로 묻지 않는다). <paramref name="connected"/> 면 세션 라우터·전용 세션이 닫기 확인을 덧걸어 둔 상태다.</summary>
    private static async Task<(DockWorkspace Dock, SqlEditorHost Host, SqlWorkspaceViewModel Ws, FakeSaveHandler Saver)> DirtyMapperAsync(ShellHarness h, bool connected)
    {
        var (dock, host) = await WiredAsync(h);
        if (connected)
        {
            SessionRouter.Resolve(h.Services);
            DedicatedSessionCommands.Resolve(h.Services);
        }

        var saver = new FakeSaveHandler { ConfirmClose = false };
        host.MyBatisHooks = new MyBatisHooks(saveHandler: saver);
        var ws = host.NewWorkspace();
        ws.MyBatis = new FakeMyBatisWorkspaceSession { IsDirty = true };
        host.AddMyBatisTab(ws, new SqlEditorViewModel(Guid.NewGuid(), "select 1 from dual") { Title = "selectUser", IsDirty = false });
        Dispatcher.UIThread.RunJobs();
        return (dock, host, ws, saver);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public Task Closing_documents_asks_about_unsaved_mapper_edits_and_cancel_keeps_them(bool all, bool connected) => HeadlessHost.Run(async () =>
    {
        using var h = new ShellHarness();
        var (dock, host, ws, saver) = await DirtyMapperAsync(h, connected);
        void Close()
        {
            if (all)
            {
                dock.CloseAllDocuments();
            }
            else
            {
                dock.CloseDocument(dock.Documents.Single(d => ReferenceEquals(d.Panel, ws)));
            }

            Dispatcher.UIThread.RunJobs();
        }

        Close();
        Assert.Equal([ws], saver.ConfirmClosed);
        Assert.Contains(ws, host.Workspaces); // 취소: 편집이 남는다
        Assert.NotNull(ws.MyBatis);

        saver.ConfirmClose = true;
        Close();
        Assert.DoesNotContain(ws, host.Workspaces);
    });

    [Fact]
    public Task A_mapper_workspace_held_by_a_dedicated_session_asks_about_its_edits_first() => HeadlessHost.Run(async () =>
    {
        using var h = new ShellHarness();
        var (dock, _, ws, saver) = await DirtyMapperAsync(h, connected: true);
        var registry = DedicatedSessionCommands.Resolve(h.Services);
        registry.Attach(ws.Tabs[0], new DedicatedFakeSession(new Oranda.Core.Connection.ConnectionProfile("dev", "scott", "h/s")));
        var document = dock.Documents.Single(d => ReferenceEquals(d.Panel, ws));

        var confirm = dock.CloseConfirm!.Invoke(document);

        Assert.NotNull(confirm);
        Assert.False(await confirm(CancellationToken.None));
        Assert.Equal([ws], saver.ConfirmClosed);
    });
}
