using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Oranda.App.Features.Execution;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.Grid;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.ResultGrid;

/// <summary>
/// 결과 영역의 코드 값 풀이(idea §2.4): 받은 행의 키를 모아 묻고, 그리기만 이름을 덧붙인다(셀 글자·복사에는 없다).
/// 끄면 지우고, 운영 접속은 기본 꺼짐, 실패는 그 열만 표시, 세션이 바쁘면 잠시 뒤 다시, 페이지·열마다 키 상한.
/// </summary>
[Collection("CodeLookupStatics")]
public sealed class CodeLookupPaneTests : IDisposable
{
    private static readonly DbObjectRef Dept = new("SCOTT", "DEPT", "TABLE");

    private readonly Func<bool, bool>? _oldProvider = SqlResultPaneViewModel.CodeLookupDefaultProvider;
    private readonly Func<bool, bool, Task>? _oldSaver = SqlResultPaneViewModel.CodeLookupDefaultSaver;
    private readonly Func<TimeSpan, CancellationToken, Task> _oldDelay = CodeLookupRun.Delay;

    public CodeLookupPaneTests()
    {
        SqlResultPaneViewModel.CodeLookupDefaultProvider = null;
        SqlResultPaneViewModel.CodeLookupDefaultSaver = null;
        CodeLookupRun.Delay = (_, _) => Task.CompletedTask;
    }

    public void Dispose()
    {
        SqlResultPaneViewModel.CodeLookupDefaultProvider = _oldProvider;
        SqlResultPaneViewModel.CodeLookupDefaultSaver = _oldSaver;
        CodeLookupRun.Delay = _oldDelay;
    }

    private static readonly ResultColumn[] Cols =
    [
        new(0, "EMPNO", "NUMBER", ColumnDataKind.Number),
        new(1, "DEPTNO", "NUMBER", ColumnDataKind.Number),
    ];

    private static readonly SqlStatement Query = new("SELECT empno, deptno FROM emp", default, StatementKind.Query) { Verb = "SELECT" };

    /// <summary>DEPTNO(열 1)만 풀이하고 10 → 영업부, 20 → 연구소로 답하는 서버 쪽.</summary>
    private sealed class Source : ICodeNameSource
    {
        public List<IReadOnlyList<CodeKey>> Asked { get; } = [];

        public int PlanCalls { get; private set; }

        public int BusyTimes { get; set; }

        public Exception? Fail { get; set; }

        public Task<IReadOnlyList<CodeLookupColumn>> PlanAsync(ISession session, SqlStatement query, IReadOnlyList<ResultColumn> columns, CancellationToken ct)
        {
            PlanCalls++;
            return Task.FromResult<IReadOnlyList<CodeLookupColumn>>([new CodeLookupColumn(1, Dept, "DEPTNO", "DNAME", Numeric: true)]);
        }

        public Task<IReadOnlyDictionary<string, string?>> LookupAsync(ISession session, CodeLookupColumn column, IReadOnlyList<CodeKey> keys, CancellationToken ct)
        {
            if (BusyTimes > 0)
            {
                BusyTimes--;
                throw new SessionBusyException();
            }

            Asked.Add(keys);
            if (Fail is { } fail)
            {
                throw fail;
            }

            var names = new Dictionary<string, string?>();
            foreach (var k in keys)
            {
                names[k.Normalized] = k.Normalized switch { "10" => "영업부", "20" => "연구소", _ => null };
            }

            return Task.FromResult<IReadOnlyDictionary<string, string?>>(names);
        }
    }

    private static FakeResultSet Rows(params decimal?[] deptnos) =>
        new(Cols, [.. deptnos.Select((d, i) => (IReadOnlyList<object?>)[(decimal)(7000 + i), d])]);

    private static FakeSession Session(ConnectionEnvironment env = ConnectionEnvironment.Development) =>
        new(new ConnectionProfile("dev", "scott", "db.example.com:1521/FREEPDB1", Environment: env));

    private static async Task<SqlResultPaneViewModel> OpenAsync(Source source, IResultSet rows, ISession? session = null, SqlStatement? statement = null)
    {
        var pane = new SqlResultPaneViewModel { Statement = statement ?? Query };
        pane.UseCodeLookup(session ?? Session(), source);
        pane.SetResult(rows);
        await pane.Model!.LoadFirstPageAsync();
        await pane.CodeLookupWork;
        await pane.CodeLookupWork; // 첫 페이지가 계획보다 늦게 왔으면 그 페이지 일
        return pane;
    }

    [Fact]
    public async Task Fetched_keys_are_looked_up_once_and_drawn_beside_the_value_only()
    {
        var source = new Source();
        var pane = await OpenAsync(source, Rows(10, 20, 10, null, 99));
        var m = pane.Model!;

        var asked = Assert.Single(source.Asked);
        Assert.Equal(["10", "20", "99"], asked.Select(k => k.Normalized)); // 같은 키는 한 번, NULL 은 묻지 않는다
        Assert.True(m.TryGetCodeName(0, 1, out var name));
        Assert.Equal("영업부", name);
        Assert.True(m.TryGetCodeName(1, 1, out name));
        Assert.Equal("연구소", name);
        Assert.False(m.TryGetCodeName(3, 1, out _)); // NULL
        Assert.False(m.TryGetCodeName(4, 1, out _)); // 부모 행 없음
        Assert.False(m.TryGetCodeName(0, 0, out _)); // 풀이하지 않는 열
        Assert.Equal("코드 값 풀이: DEPT.DNAME", m.CodeNameTip(1));
        Assert.Null(m.CodeNameTip(0));

        // 셀 글자와 복사는 원래 값만.
        Assert.Equal("10", m.GetCellText(0, 1));
        string? copied = null;
        m.ClipboardWriter = text =>
        {
            copied = text;
            return Task.CompletedTask;
        };
        m.SelectCell(new GridCell(0, 0));
        m.ExtendTo(new GridCell(1, 1));
        await m.CopyAsync(CopyFormat.Tsv, false, CancellationToken.None);
        Assert.DoesNotContain("영업부", copied, StringComparison.Ordinal);
        Assert.Contains("10", copied, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Turning_it_off_clears_the_names_and_turning_it_on_again_reuses_fetched_rows()
    {
        var source = new Source();
        var saved = new List<(bool Production, bool On)>();
        SqlResultPaneViewModel.CodeLookupDefaultSaver = (production, on) =>
        {
            saved.Add((production, on));
            return Task.CompletedTask;
        };
        var pane = await OpenAsync(source, Rows(10, 20));
        Assert.True(pane.CodeLookupEnabled);

        await pane.SetCodeLookupEnabledAsync(false);
        Assert.Null(pane.Model!.CodeNames);
        Assert.False(pane.Model.TryGetCodeName(0, 1, out _));

        await pane.SetCodeLookupEnabledAsync(true);
        await pane.CodeLookupWork;
        Assert.True(pane.Model.TryGetCodeName(0, 1, out var name));
        Assert.Equal("영업부", name);
        Assert.Equal([(false, false), (false, true)], saved);
    }

    [Fact]
    public async Task Production_connections_start_off_and_remember_their_own_choice()
    {
        var source = new Source();
        var pane = await OpenAsync(source, Rows(10), Session(ConnectionEnvironment.Production));

        Assert.True(pane.CodeLookupAvailable);
        Assert.False(pane.CodeLookupEnabled);
        Assert.Equal(0, source.PlanCalls);
        Assert.Null(pane.Model!.CodeNames);

        SqlResultPaneViewModel.CodeLookupDefaultProvider = production => production;
        var dev = await OpenAsync(new Source(), Rows(10));
        Assert.False(dev.CodeLookupEnabled); // 운영이 아닌 접속은 그 접속의 기본값(여기서는 끔)
        var prod = await OpenAsync(new Source(), Rows(10), Session(ConnectionEnvironment.Production));
        Assert.True(prod.CodeLookupEnabled);
    }

    [Fact]
    public async Task Panes_without_a_session_or_a_query_never_look_anything_up()
    {
        var noSession = new SqlResultPaneViewModel { Statement = Query };
        noSession.UseCodeLookup(null, new Source());
        Assert.False(noSession.CodeLookupAvailable);
        Assert.False(noSession.CodeLookupEnabled);

        var plsql = new Source();
        var pane = await OpenAsync(plsql, Rows(10), statement: new SqlStatement("BEGIN :c := f; END;", default, StatementKind.PlSql));
        Assert.Equal(0, plsql.PlanCalls);
        Assert.Null(pane.Model!.CodeNames);
    }

    [Fact]
    public async Task A_failing_column_shows_a_reason_and_is_not_asked_again()
    {
        var source = new Source { Fail = new InvalidOperationException("ORA-00942: table or view does not exist") };
        var pane = await OpenAsync(source, Rows(10, 20));
        var m = pane.Model!;

        Assert.True(m.HasCodeNameFailure(1));
        Assert.Contains("ORA-00942", m.CodeNameTip(1), StringComparison.Ordinal);
        Assert.False(m.TryGetCodeName(0, 1, out _));
        Assert.Single(source.Asked);
    }

    [Fact]
    public async Task A_busy_session_is_retried_a_moment_later()
    {
        var source = new Source { BusyTimes = 2 };
        var pane = await OpenAsync(source, Rows(10));

        Assert.True(pane.Model!.TryGetCodeName(0, 1, out var name));
        Assert.Equal("영업부", name);
        Assert.False(pane.Model.HasCodeNameFailure(1));
    }

    [Fact]
    public async Task At_most_500_distinct_keys_are_asked_per_page_and_column()
    {
        var source = new Source();
        var many = Enumerable.Range(1, 600).Select(i => (decimal?)i).ToArray();
        await OpenAsync(source, new FakeResultSet(Cols, [.. many.Select((d, i) => (IReadOnlyList<object?>)[(decimal)i, d])], pageSize: 1000));

        var asked = Assert.Single(source.Asked);
        Assert.Equal(CodeNameRule.MaxKeysPerQuery, asked.Count);
    }

    [Fact]
    public async Task Later_pages_ask_only_for_new_keys()
    {
        var source = new Source();
        var rows = new FakeResultSet(Cols, [.. new decimal[] { 10, 20, 10, 30 }.Select((d, i) => (IReadOnlyList<object?>)[(decimal)i, d])], pageSize: 2);
        var pane = new SqlResultPaneViewModel { Statement = Query };
        pane.UseCodeLookup(Session(), source);
        pane.SetResult(rows);
        await pane.Model!.LoadFirstPageAsync();
        await pane.CodeLookupWork;
        await pane.CodeLookupWork;
        await pane.Model.FetchAllAsync();
        await pane.CodeLookupWork;

        Assert.Equal(2, source.Asked.Count);
        Assert.Equal(["10", "20"], source.Asked[0].Select(k => k.Normalized));
        Assert.Equal(["30"], source.Asked[1].Select(k => k.Normalized));
    }

    [Fact]
    public void Editor_result_tabs_keep_the_session_that_made_the_result()
    {
        var session = Session();
        var editor = new ResultTabsViewModel();
        var other = new ResultTabsViewModel { IsEditorResults = false };

        var tab = editor.AddQuery(Rows(10), "결과 1", Query, session: session);
        var detail = other.AddQuery(Rows(10), "데이터", Query, session: session);

        Assert.Same(session, tab.Pane!.CodeLookupSession);
        Assert.Null(detail.Pane!.CodeLookupSession); // 객체 상세 등 편집기 결과가 아닌 영역은 풀이하지 않는다
        Assert.False(detail.Pane.CodeLookupAvailable);
    }

    [Fact]
    public Task The_tab_strip_button_follows_and_toggles_the_selected_result() => HeadlessHost.Run(async () =>
    {
        var vm = new ResultTabsViewModel();
        vm.AddQuery(Rows(10, 20), "결과 1", Query);
        vm.AddMessage("메시지", "끝", isError: false);
        var source = new Source();
        var pane = vm.Tabs[0].Pane!;
        pane.UseCodeLookup(Session(), source);
        vm.Selected = vm.Tabs[0];
        var view = new ResultTabsView { DataContext = vm };
        var window = new Window { Width = 700, Height = 300, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var button = view.FindControl<ToggleButton>("CodeLookupButton")!;
            Assert.True(button.IsEnabled);
            Assert.True(button.IsChecked);

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await HeadlessHost.WaitUntil(() => !pane.CodeLookupEnabled);
            Assert.False(button.IsChecked);

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await HeadlessHost.WaitUntil(() => pane.CodeLookupEnabled);
            await pane.CodeLookupWork;
            await HeadlessHost.WaitUntil(() => pane.Model!.TryGetCodeName(0, 1, out _));
            Assert.True(button.IsChecked);

            vm.Selected = vm.Tabs[1]; // 메시지 탭
            Dispatcher.UIThread.RunJobs();
            Assert.False(button.IsEnabled);
        }
        finally
        {
            window.Close();
        }
    });
}
