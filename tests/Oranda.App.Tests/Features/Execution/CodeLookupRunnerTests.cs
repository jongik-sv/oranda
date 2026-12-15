using System.Runtime.CompilerServices;
using Oranda.App.Features.Execution;
using Oranda.App.Features.ResultGrid;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Core.Grid;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;

namespace Oranda.App.Tests.Features.Execution;

/// <summary>
/// 코드 값 풀이(idea §2.4)의 서버 쪽: 풀이할 열 정하기(단일 열 외래키·별칭 조인·식 제외·이름 열 없음), 조회 질의 모양(바인드만, 이력 없음),
/// 접속·부모 테이블별 기억, 세션이 바쁘면 보내지 않음, 사용자 실행 뒤에 줄 서지 않음, 시간 초과.
/// </summary>
public sealed class CodeLookupRunnerTests
{
    private static readonly DbObjectRef Emp = new("SCOTT", "EMP", "TABLE");
    private static readonly DbObjectRef Dept = new("SCOTT", "DEPT", "TABLE");
    private static readonly DbObjectRef Lines = new("SALES", "LINES", "TABLE");
    private static readonly DbObjectRef Orders = new("SALES", "ORDERS", "TABLE");

    private static readonly ResultColumn[] EmpCols =
    [
        new(0, "EMPNO", "NUMBER", ColumnDataKind.Number),
        new(1, "ENAME", "VARCHAR2", ColumnDataKind.Text),
        new(2, "MGR", "NUMBER", ColumnDataKind.Number),
        new(3, "DEPTNO", "NUMBER", ColumnDataKind.Number),
    ];

    private static readonly TableInfo EmpTable = new(Emp, [Col("EMPNO", 1), Col("ENAME", 2, "VARCHAR2"), Col("MGR", 3), Col("DEPTNO", 4)])
    {
        Constraints =
        [
            new ConstraintInfo("PK_EMP", ConstraintKind.PrimaryKey, ["EMPNO"]),
            new ConstraintInfo("FK_EMP_DEPT", ConstraintKind.ForeignKey, ["DEPTNO"]) { ReferencedTable = Dept, ReferencedConstraint = "PK_DEPT" },
            new ConstraintInfo("FK_EMP_MGR", ConstraintKind.ForeignKey, ["MGR"]) { ReferencedTable = Emp, ReferencedConstraint = "PK_EMP" },
        ],
    };

    private static readonly TableInfo DeptTable = new(Dept, [Col("DEPTNO", 1), Col("DNAME", 2, "VARCHAR2"), Col("LOC", 3, "VARCHAR2")])
    {
        Constraints = [new ConstraintInfo("PK_DEPT", ConstraintKind.PrimaryKey, ["DEPTNO"])],
    };

    private static readonly TableInfo OrdersTable = new(Orders, [Col("ID", 1), Col("REV", 2), Col("ORDER_NM", 3, "VARCHAR2")])
    {
        Constraints = [new ConstraintInfo("PK_ORDERS", ConstraintKind.PrimaryKey, ["ID", "REV"])],
    };

    /// <summary>두 열짜리 외래키만 가진 자식: 풀이하지 않는다.</summary>
    private static readonly TableInfo LinesTable = new(Lines, [Col("LINE_ID", 1), Col("ORD_ID", 2), Col("ORD_REV", 3)])
    {
        Constraints =
        [
            new ConstraintInfo("FK_LINE_ORDER", ConstraintKind.ForeignKey, ["ORD_ID", "ORD_REV"]) { ReferencedTable = Orders, ReferencedConstraint = "PK_ORDERS" },
        ],
    };

    private static ColumnInfo Col(string name, int position, string type = "NUMBER") => new(name, position, type);

    private static SqlStatement Q(string text) => new(text, default, StatementKind.Query) { Verb = "SELECT" };

    private sealed class Engine : IExecutionService
    {
        public List<(SqlStatement Stmt, IReadOnlyDictionary<string, BindValue> Binds, ExecutionOptions? Options)> Calls { get; } = [];

        /// <summary>부모 행(키 → 이름). 받은 바인드의 키만 돌려준다.</summary>
        public Dictionary<decimal, string?> Rows { get; } = new() { [10m] = "영업부", [20m] = "연구소", [30m] = null };

        public Action? During { get; set; }

        public Func<SqlStatement, ExecutionResult>? Fail { get; set; }

        public Func<CancellationToken, Task>? Wait { get; set; }

        public async Task<ExecutionResult> ExecuteAsync(ISession s, SqlStatement stmt, IReadOnlyDictionary<string, BindValue> binds,
                                                        ExecutionOptions? options, CancellationToken ct)
        {
            Calls.Add((stmt, binds, options));
            During?.Invoke();
            if (Wait is { } wait)
            {
                await wait(ct);
            }

            if (Fail is { } fail)
            {
                return fail(stmt);
            }

            var keys = binds.Values.Select(b => (decimal)b.Value!).Where(Rows.ContainsKey).ToList();
            var rs = new Oranda.Testing.FakeResultSet(
                [new ResultColumn(0, "DEPTNO", "NUMBER", ColumnDataKind.Number), new ResultColumn(1, "DNAME", "VARCHAR2", ColumnDataKind.Text)],
                [.. keys.Select(k => (IReadOnlyList<object?>)[k, Rows[k]])]);
            return new ExecutionResult(stmt, ExecutionStatus.Succeeded) { ResultSet = rs };
        }

        public async IAsyncEnumerable<ExecutionResult> ExecuteScriptAsync(ISession s, IReadOnlyList<SqlStatement> stmts, ScriptErrorMode mode,
                                                                         ExecutionOptions? options, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    private sealed class Setup
    {
        public Setup()
        {
            var profile = new ConnectionProfile("dev", "scott", "db.example.com:1521/FREEPDB1");
            Session = new Oranda.Testing.FakeSession(profile);
            State = new ExecutionState(Bus); // 세션 열림 알림은 보내지 않는다(UI 스레드 큐에 기대지 않게): 바쁨은 세션 상태로 시험한다

            Meta.Tables[Emp] = EmpTable;
            Meta.Tables[Dept] = DeptTable;
            Meta.Tables[Orders] = OrdersTable;
            Meta.Tables[Lines] = LinesTable;
            Runner = new CodeLookupRunner(State, () => Engine, () => Meta);
        }

        public EventBus Bus { get; } = new();

        public Oranda.Testing.FakeSession Session { get; }

        public ExecutionState State { get; }

        public Engine Engine { get; } = new();

        public Oranda.Testing.FakeMetadataProvider Meta { get; } = new();

        public CodeLookupRunner Runner { get; init; }
    }

    private static CodeKey Key(decimal value) =>
        new(value.ToString(System.Globalization.CultureInfo.InvariantCulture), new BindValue(BindDataType.Number, value));

    private static readonly CodeLookupColumn DeptName = new(3, Dept, "DEPTNO", "DNAME", Numeric: true);

    // ---- 풀이할 열 ----------------------------------------------------------------------------

    [Fact]
    public async Task Single_column_foreign_keys_with_a_name_column_are_planned()
    {
        var t = new Setup();

        var plan = await t.Runner.PlanAsync(t.Session, Q("SELECT * FROM emp"), EmpCols, CancellationToken.None);

        Assert.Equal(2, plan.Count);
        Assert.Equal(new CodeLookupColumn(2, Emp, "EMPNO", "ENAME", true), plan[0]); // 자기 참조(MGR → EMP.ENAME)
        Assert.Equal(new CodeLookupColumn(3, Dept, "DEPTNO", "DNAME", true), plan[1]);
        Assert.Empty(t.Engine.Calls); // 열을 정하는 데는 메타데이터만 읽는다
    }

    [Fact]
    public async Task Aliased_joins_map_each_column_to_its_table_and_expressions_are_skipped()
    {
        var t = new Setup();
        ResultColumn[] cols =
        [
            new(0, "ENAME", "VARCHAR2", ColumnDataKind.Text),
            new(1, "DEPTNO", "NUMBER", ColumnDataKind.Number),
            new(2, "X", "NUMBER", ColumnDataKind.Number),
            new(3, "LOC", "VARCHAR2", ColumnDataKind.Text),
        ];

        var plan = await t.Runner.PlanAsync(t.Session,
            Q("SELECT e.ename, e.deptno, e.deptno + 1 x, d.loc FROM scott.emp e JOIN scott.dept d ON d.deptno = e.deptno"), cols, CancellationToken.None);

        var only = Assert.Single(plan);
        Assert.Equal(1, only.Ordinal);
        Assert.Equal("DEPT.DNAME", only.SourceLabel);
    }

    [Fact]
    public async Task Composite_foreign_keys_and_non_queries_are_not_planned()
    {
        var t = new Setup();
        ResultColumn[] cols = [new(0, "LINE_ID", "NUMBER", ColumnDataKind.Number), new(1, "ORD_ID", "NUMBER", ColumnDataKind.Number)];

        Assert.Empty(await t.Runner.PlanAsync(t.Session, Q("SELECT line_id, ord_id FROM sales.lines"), cols, CancellationToken.None));
        Assert.Empty(await t.Runner.PlanAsync(t.Session, new SqlStatement("BEGIN NULL; END;", default, StatementKind.PlSql), EmpCols, CancellationToken.None));
    }

    [Fact]
    public async Task Unreadable_tables_are_skipped_quietly()
    {
        var t = new Setup();
        ResultColumn[] cols = [new(0, "DEPTNO", "NUMBER", ColumnDataKind.Number)];

        // 메타데이터에 없는 테이블(권한·시노님): 예외 없이 빈 계획.
        Assert.Empty(await t.Runner.PlanAsync(t.Session, Q("SELECT deptno FROM other.unknown_table"), cols, CancellationToken.None));
    }

    [Fact]
    public void Driver_source_columns_are_used_when_the_query_cannot_be_analyzed()
    {
        ResultColumn[] cols =
        [
            new(0, "DEPTNO", "NUMBER", ColumnDataKind.Number) { BaseTable = "EMP", BaseColumn = "DEPTNO" },
            new(1, "CNT", "NUMBER", ColumnDataKind.Number),
        ];

        var sources = CodeLookupRunner.ResolveColumns("SELECT deptno, COUNT(*) cnt FROM emp GROUP BY deptno", cols, "SCOTT");

        Assert.Equal(new CodeColumnSource(Emp, "DEPTNO"), sources[0]);
        Assert.Null(sources[1]);
    }

    // ---- 이름 읽기 ----------------------------------------------------------------------------

    [Fact]
    public async Task Lookup_sends_one_bound_query_without_history_or_busy_state_and_without_queueing()
    {
        var t = new Setup();
        var busyDuring = true;
        TimeSpan? waitLimit = null;
        t.Engine.During = () =>
        {
            busyDuring = t.State.Busy;
            waitLimit = SessionWait.CurrentLimit;
        };

        var names = await t.Runner.LookupAsync(t.Session, DeptName, [Key(10), Key(20), Key(30), Key(40)], CancellationToken.None);

        var call = Assert.Single(t.Engine.Calls);
        Assert.Equal("SELECT \"DEPTNO\", \"DNAME\" FROM \"SCOTT\".\"DEPT\" WHERE \"DEPTNO\" IN (:k1, :k2, :k3, :k4)", call.Stmt.Text);
        Assert.Equal(4, call.Binds.Count);
        Assert.True(call.Options!.SkipHistory);
        Assert.False(busyDuring); // 실행 단추·명령을 끄지 않는다
        Assert.Equal(TimeSpan.Zero, waitLimit); // 사용자의 실행 뒤에 줄을 서지 않는다
        Assert.Equal("영업부", names["10"]);
        Assert.Equal("연구소", names["20"]);
        Assert.Null(names["30"]); // 이름이 NULL
        Assert.Null(names["40"]); // 부모 행 없음
    }

    [Fact]
    public async Task Names_are_remembered_per_connection_and_parent_table()
    {
        var t = new Setup();
        await t.Runner.LookupAsync(t.Session, DeptName, [Key(10), Key(40)], CancellationToken.None);

        var again = await t.Runner.LookupAsync(t.Session, DeptName, [Key(10), Key(40), Key(20)], CancellationToken.None);

        Assert.Equal(2, t.Engine.Calls.Count);
        Assert.Equal(["k1"], t.Engine.Calls[1].Stmt.BindNames); // 아는 키(10·없는 40)는 다시 묻지 않는다
        Assert.Equal(20m, t.Engine.Calls[1].Binds["k1"].Value);
        Assert.Equal("영업부", again["10"]);
        Assert.Equal("연구소", again["20"]);

        var other = new Oranda.Testing.FakeSession(t.Session.Profile) { DbKey = "OTHER/PDB/SCOTT" };
        await t.Runner.LookupAsync(other, DeptName, [Key(10)], CancellationToken.None);
        Assert.Equal(3, t.Engine.Calls.Count); // 다른 DB 는 따로 읽는다
    }

    [Fact]
    public async Task A_busy_session_is_not_sent_anything()
    {
        var t = new Setup();
        t.Session.State = SessionState.Busy; // 사용자 문장이 실행 중

        await Assert.ThrowsAsync<SessionBusyException>(() => t.Runner.LookupAsync(t.Session, DeptName, [Key(10)], CancellationToken.None));
        await Assert.ThrowsAsync<SessionBusyException>(() => t.Runner.PlanAsync(t.Session, Q("SELECT * FROM emp"), EmpCols, CancellationToken.None));

        Assert.Empty(t.Engine.Calls);
    }

    [Fact]
    public async Task Server_errors_surface_as_a_reason_and_closed_sessions_are_refused()
    {
        var t = new Setup();
        t.Engine.Fail = s => new ExecutionResult(s, ExecutionStatus.Failed) { Error = new DbError("ORA-00942", "table or view does not exist") { Number = 942 } };

        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => t.Runner.LookupAsync(t.Session, DeptName, [Key(10)], CancellationToken.None));
        Assert.Contains("942", e.Message, StringComparison.Ordinal);

        t.Session.State = SessionState.Closed;
        await Assert.ThrowsAsync<InvalidOperationException>(() => t.Runner.LookupAsync(t.Session, DeptName, [Key(20)], CancellationToken.None));
    }

    [Fact]
    public async Task A_slow_lookup_is_cut_off_as_a_timeout()
    {
        var t = new Setup();
        var runner = new CodeLookupRunner(t.State, () => t.Engine, () => t.Meta) { Timeout = TimeSpan.FromMilliseconds(50) };
        t.Engine.Wait = ct => Task.Delay(Timeout.Infinite, ct);

        await Assert.ThrowsAsync<TimeoutException>(() => runner.LookupAsync(t.Session, DeptName, [Key(10)], CancellationToken.None));
    }
}
