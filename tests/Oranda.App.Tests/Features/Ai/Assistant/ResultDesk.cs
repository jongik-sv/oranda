using Avalonia.Controls;
using Avalonia.VisualTree;
using Oranda.App.Features.Ai.Assistant;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.Execution;
using Oranda.App.Features.GridEdit;
using Oranda.App.Features.MyBatisWorkspace.Hooks;
using Oranda.App.Features.MyBatisWorkspace.Workspace;
using Oranda.App.Features.PlsqlEditor;
using Oranda.App.Features.PlsqlWorkspace;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;
using Oranda.App.Shell.Docking;
using Oranda.App.Tests.Features.ConnectionManager;
using Oranda.App.Tests.Features.GridEdit;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Composition;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Core.Grid;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Shell;
using Oranda.Core.Storage;
using Oranda.Core.Text;
using Oranda.Language.Editing;
using Oranda.Testing.MyBatis;
using static Oranda.App.Tests.Features.Ai.Assistant.AssistantCommandTests;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// SQL 탭마다 결과를 가진 실제 셸. 앱 전체가 같이 쓰는 값(활성 그리드·편집 세션·활성 PL/SQL 탭)을 바꾸고 끝나면 되돌린다:
/// 쓰는 시험은 <c>GridEditStatics</c> 처럼 다른 시험과 함께 돌지 않는 묶음에 둔다.
/// </summary>
internal sealed class ResultDesk : IDisposable
{
    private const string Run = "run-menu";
    private readonly (ResultGridModel? Grid, GridEditSession? Edit, PlsqlEditorViewModel? Plsql) _before = (ResultGridCommands.Active, GridEditCommands.Active, PlsqlEditorViewModel.Active);
    private readonly IDisposable _chat;

    private ResultDesk(ShellHarness shell)
    {
        Shell = shell;
        _chat = shell.Get<AssistantCardHost>().Attach(Run, Cards.Add);
        (ResultGridCommands.Active, GridEditCommands.Active) = (null, null);
    }

    public ShellHarness Shell { get; }

    public List<object> Cards { get; } = [];

    public DockWorkspace Docking => Shell.Get<IShellUi>().Docking;

    public ContextKeyService Keys => Shell.Get<ContextKeyService>();

    public static SqlEditorHost Host => SqlEditorHost.Current;

    public static async Task<ResultDesk> OpenAsync()
    {
        var shell = new ShellHarness();
        await shell.Get<IEnumerable<IStartupTask>>().OfType<SqlEditorDockWiring>().Single().RunAsync(default);
        HeadlessHost.Pump(4);
        var desk = new ResultDesk(shell);
        desk.Keys.Set("hasSession", true);
        return desk;
    }

    /// <summary>새 SQL 탭을 열어 앞에 둔다.</summary>
    public SqlEditorViewModel OpenTab(string title)
    {
        var tab = Host.OpenTextTab("SELECT * FROM EMP", title, null);
        HeadlessHost.Pump(6);
        Assert.Same(tab, Host.Active);
        Assert.Same(Host.ActiveWorkspace, Docking.ActiveDocument?.Panel);
        return tab;
    }

    /// <summary>탭에 조회 결과를 하나 더한다(실행한 것과 같이 그 결과 탭이 골라진다).</summary>
    public static async Task<ResultTabItem> AddResultAsync(SqlEditorViewModel tab, string title = "결과 1", IResultSet? rows = null)
    {
        var results = tab.ResultPane as ResultTabsViewModel ?? new ResultTabsViewModel();
        tab.ResultPane = results;
        var item = results.AddQuery(rows ?? new ThreeColumns(), title, new SqlStatement("SELECT * FROM EMP", new TextRange(0, 17), StatementKind.Query));
        await item.Pane!.Model!.LoadFirstPageAsync();
        HeadlessHost.Pump(6);
        Assert.Same(item, results.Selected);
        return item;
    }

    /// <summary>사용자가 결과 그리드의 칸을 누른다: 앱은 이 그리드를 그리드 명령의 대상으로 기억한다.</summary>
    public void ClickCell(ResultTabItem item, int column = 0)
    {
        Docking.ShowTool(ExecutionController.ResultsPanelId);
        HeadlessHost.Settle(Shell.Window);
        var model = item.Pane!.Model!;
        model.SelectCell(new GridCell(0, column));
        var grid = Assert.Single(Shell.Window.GetVisualDescendants().OfType<ResultGridControl>(), g => ReferenceEquals(g.Model, model));
        Assert.True(grid.Focus());
        HeadlessHost.Pump(4);
        Assert.Same(model, ResultGridCommands.Active);
        Assert.True(Keys.Get("gridHasSelection"));
    }

    /// <summary>사용자가 대화 입력 칸을 누른다. 이름 붙은 포커스 자리가 아니라서 앞서 쓰던 자리의 값이 남는다.</summary>
    public void ClickChat()
    {
        Docking.ShowTool("oranda.panel.aiChat");
        HeadlessHost.Settle(Shell.Window);
        var chat = Assert.Single(Shell.Window.GetVisualDescendants().OfType<AiChatView>());
        Assert.True(chat.GetVisualDescendants().OfType<TextBox>().First(b => b is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }).Focus());
        HeadlessHost.Pump(4);
    }

    /// <summary>결과를 편집 모드로 만든다. <paramref name="changed"/> 면 반영하지 않은 변경이 하나 있다.</summary>
    public static async Task<GridEditSession> EditAsync(ResultTabItem item, bool changed = false)
    {
        var model = item.Pane!.Model!;
        var table = new TableInfo(new DbObjectRef("SCOTT", "EMP", "TABLE"), [new ColumnInfo("EMPNO", 1, "NUMBER") { IsNullable = false }, new ColumnInfo("SAL", 2, "NUMBER")])
        {
            Constraints = [new ConstraintInfo("PK_EMP", ConstraintKind.PrimaryKey, ["EMPNO"])],
        };
        var session = await GridEditSession.OpenAsync(new RowEditor(new GridEditTests.RecordingExecution()), new GridEditTests.OneTableMetadata(table), new GridEditTests.TestSession(false),
            new SqlStatement("SELECT empno, deptno, sal FROM emp", default, StatementKind.Query) { Verb = "SELECT" }, model.Columns,
            GridEditBinding.OriginalValues(model), () => model.LoadedRowCount, target: null, default);
        GridEditBinding.Attach(model, session);
        item.Pane.SetEditSession(session);
        Assert.True(session.CanEdit);
        if (changed)
        {
            session.AddRow();
            Assert.True(session.IsDirty);
        }

        return session;
    }

    public void Show(PanelDocument document)
    {
        Docking.Activate(document);
        HeadlessHost.Pump(4);
        Assert.Same(document, Docking.ActiveDocument);
    }

    public PanelDocument DocumentOf(SqlEditorViewModel tab) => Docking.Documents.Single(d => ReferenceEquals(d.Panel, Host.WorkspaceOf(tab)));

    /// <summary>MyBatis 매퍼 파일을 열어 앞에 둔다.</summary>
    public async Task<PanelDocument> OpenMapperAsync(string folder)
    {
        var path = Path.Combine(folder, "EmpMapper.xml");
        await File.WriteAllTextAsync(path, MapperSamples.EmpMapper);
        Host.MyBatisHooks = new MyBatisHooks(Shell.Services);
        await Host.OpenWorkspaceFileAsync(path, default);
        await HeadlessHost.WaitUntil(() => Host.ActiveWorkspace?.MyBatis is MyBatisWorkspaceSession);
        Host.Active = ((MyBatisWorkspaceSession)Host.ActiveWorkspace!.MyBatis!).OpenStatement("selectEmpList");
        HeadlessHost.Pump(6);
        Assert.Same(Host.ActiveWorkspace, Docking.ActiveDocument?.Panel);
        return Docking.ActiveDocument!;
    }

    /// <summary>대화가 탭을 부르는 이름: 저장하지 않은 표시(「* 」)를 뺀 제목.</summary>
    public static string NameOf(PanelDocument document) => document.Title.TrimStart('*', ' ');

    public PanelDocument OpenPlsql()
    {
        var document = PlsqlWorkspaceRouter.Of(Shell.Services)!.Place(new PlsqlEditorViewModel())!;
        Show(document);
        return document;
    }

    /// <summary>가짜 세션 관리자로 접속을 연다(라우터·도킹 연결은 앱과 같다). 처음 부를 때 접속 서비스를 넣는다.</summary>
    public async Task<ISession> ConnectAsync(string name)
    {
        if (_connections is null)
        {
            var events = Shell.Get<IEventBus>();
            var sessions = new StubSessionManager(events) { PublishOpened = true };
            _connections = new ConnectionService(Shell.Get<IConnectionStore>(), new MemoryCredentials(), sessions, Shell.Get<IAppDataPaths>(), events);
            Shell.Services.AddInstance<IConnectionService>(_connections);
            SessionRouter.Resolve(Shell.Services);
        }

        var profile = await _connections.SaveProfileAsync(new ConnectionProfile(name, "scott", "example.com:1521/FREEPDB1"), null, false, default);
        var outcome = await _connections.ConnectAsync(profile, "pw", default);
        Assert.True(outcome.IsConnected, outcome.Message);
        HeadlessHost.Pump(6);
        return outcome.Session!;
    }

    public SessionRouter Router => SessionRouter.Resolve(Shell.Services);

    public ConnectionService Connections => _connections!;

    private ConnectionService? _connections;

    public Task<AgentToolOutput> Call(string id, string? state = null) => CallOn(Shell.Services, id, state);

    /// <summary>확인 카드를 남기는 명령을 부르고 카드를 돌려준다.</summary>
    public async Task<AssistantCommandCard> AskAsync(string id, string? state = null)
    {
        var count = Cards.Count;
        var output = await Call(id, state);
        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Equal("needs_user", Text(output, "status"));
        Assert.Equal(count + 1, Cards.Count);
        return Assert.IsType<AssistantCommandCard>(Cards[^1]);
    }

    public void Dispose()
    {
        _chat.Dispose();
        Shell.Dispose();
        (ResultGridCommands.Active, GridEditCommands.Active, PlsqlEditorViewModel.Active) = _before;
    }

    internal sealed class ThreeColumns : IResultSet
    {
        public IReadOnlyList<ResultColumn> Columns { get; } =
            [new(0, "EMPNO", "NUMBER", ColumnDataKind.Number), new(1, "DEPTNO", "NUMBER", ColumnDataKind.Number), new(2, "SAL", "NUMBER", ColumnDataKind.Number)];

        public bool IsComplete => true;

        public long? KnownRowCount => 2;

        public Task<ResultPage> GetPageAsync(int pageIndex, CancellationToken ct) =>
            Task.FromResult(new ResultPage(pageIndex, 0, 2, [[1m, 2m], [10m, 20m], [100m, 50m]]) { IsLast = true });

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
