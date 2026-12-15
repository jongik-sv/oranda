using System.Diagnostics;
using System.Globalization;
using System.Text;
using Oranda.Core.Language;
using Oranda.Core.Metadata;
using Oranda.Language.Completion;
using Oranda.Testing;

namespace Oranda.Language.Tests.Completion;

// FK 기반 조인 완성(EDIT-04 확장, docs/idea.md §3): JOIN 뒤 FK 로 이어진 테이블 + ON 조건, ON 뒤 FK 조건.
public class JoinCompletionTests
{
    private static readonly LanguageService Language = new();

    private static CompletionContext Ctx(string withCaret)
    {
        int offset = withCaret.IndexOf('|', StringComparison.Ordinal);
        Assert.True(offset >= 0);
        return Language.GetCompletionContext(withCaret.Remove(offset, 1), offset);
    }

    // ---- 문맥 ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("SELECT * FROM emp e JOIN |")]
    [InlineData("SELECT * FROM emp e INNER JOIN |")]
    [InlineData("SELECT * FROM emp e LEFT OUTER JOIN d|")]
    [InlineData("SELECT * FROM emp e RIGHT JOIN |")]
    [InlineData("SELECT * FROM emp e FULL OUTER JOIN |")]
    public void After_join_keyword_is_a_join_slot_with_tables_in_scope(string sql)
    {
        var c = Ctx(sql);
        Assert.Equal(CompletionContextKind.TableOrView, c.Kind);
        Assert.NotNull(c.Join);
        Assert.Equal(CompletionJoinKind.Join, c.Join!.Kind);
        Assert.Equal([new TableReference("EMP", "E")], c.Join.Tables);
    }

    [Theory]
    [InlineData("SELECT * FROM emp e, |")]
    [InlineData("SELECT * FROM emp e CROSS JOIN |")]
    [InlineData("SELECT * FROM emp e NATURAL JOIN |")]
    [InlineData("SELECT * FROM emp e NATURAL LEFT JOIN |")]
    [InlineData("SELECT * FROM emp e JOIN | ON e.deptno = d.deptno")]
    public void Comma_cross_natural_or_existing_on_is_a_list_slot(string sql)
    {
        var c = Ctx(sql);
        Assert.Equal(CompletionJoinKind.List, c.Join!.Kind);
        Assert.Equal([new TableReference("EMP", "E")], c.Join.Tables);
    }

    [Fact]
    public void After_on_gives_the_joined_table_and_earlier_tables()
    {
        var c = Ctx("SELECT * FROM emp e JOIN dept d ON |");
        Assert.Equal(CompletionContextKind.Column, c.Kind);
        Assert.Equal(CompletionJoinKind.On, c.Join!.Kind);
        Assert.Equal(new TableReference("DEPT", "D"), c.Join.Joined);
        Assert.Equal([new TableReference("EMP", "E")], c.Join.Tables);
    }

    [Theory]
    [InlineData("SELECT * FROM |")]
    [InlineData("SELECT * FROM emp WHERE |")]
    [InlineData("SELECT * FROM emp e JOIN dept d ON e.|")]
    [InlineData("SELECT * FROM emp e JOIN dept d ON e.deptno = |")]
    [InlineData("SELECT * FROM hr.|")]
    [InlineData("UPDATE |")]
    [InlineData("SELECT * FROM emp e JOIN dept d ON e.deptno = d.deptno JOIN (SELECT * FROM salgrade) s ON |")]
    public void Other_positions_have_no_join_context(string sql) => Assert.Null(Ctx(sql).Join);

    [Fact]
    public void Scope_is_the_query_level_of_the_cursor()
    {
        var sub = Ctx("SELECT * FROM dept d WHERE EXISTS (SELECT 1 FROM emp e JOIN |)");
        Assert.Equal([new TableReference("EMP", "E")], sub.Join!.Tables);

        var union = Ctx("SELECT * FROM salgrade s UNION ALL SELECT * FROM emp e JOIN |");
        Assert.Equal([new TableReference("EMP", "E")], union.Join!.Tables);

        var outer = Ctx("SELECT * FROM (SELECT * FROM salgrade) s, emp e JOIN |");
        Assert.Equal([new TableReference("EMP", "E")], outer.Join!.Tables); // 부분 질의는 열을 모른다
    }

    [Fact]
    public void Several_joins_and_schema_names_without_alias_are_collected_in_order()
    {
        var c = Ctx("SELECT * FROM scott.emp JOIN dept d ON emp.deptno = d.deptno LEFT JOIN |");
        Assert.Equal([new TableReference("SCOTT.EMP", null), new TableReference("DEPT", "D")], c.Join!.Tables);
        Assert.Equal("EMP", c.Join.Tables[0].Qualifier);
    }

    /// <summary>조인 자리 판정은 문장 토큰을 한 번만 훑는다: 조인 5천 개짜리 한 문장 끝에서도 1만 줄 문맥 한도(Debug 100 ms) 안.</summary>
    [Trait("Category", "Perf")]
    [Fact]
    public void Join_context_on_a_huge_statement_is_fast()
    {
        var sb = new StringBuilder("SELECT *\n  FROM t0 a0\n");
        for (int i = 1; i <= 5_000; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"  JOIN t{i} a{i} ON a{i - 1}.id = a{i}.id\n");
        }

        sb.Append("  JOIN ");
        var text = sb.ToString();
        for (int i = 0; i < 3; i++)
        {
            Language.GetCompletionContext(text, text.Length);
        }

        long best = long.MaxValue;
        CompletionContext c = CompletionContext.None;
        for (int i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            c = Language.GetCompletionContext(text, text.Length);
            sw.Stop();
            best = Math.Min(best, sw.ElapsedMilliseconds);
        }

        Assert.Equal(5_001, c.Join!.Tables.Count);
        Assert.True(best <= 100, $"{best} ms");
    }

    // ---- 후보 ---------------------------------------------------------------------------------

    private static readonly DbObjectRef Emp = new("SCOTT", "EMP", "TABLE");
    private static readonly DbObjectRef Dept = new("SCOTT", "DEPT", "TABLE");
    private static readonly DbObjectRef Items = new("SCOTT", "ORDER_ITEMS", "TABLE");
    private static readonly DbObjectRef Ships = new("SCOTT", "SHIPMENT_LINES", "TABLE");
    private static readonly DbObjectRef Flights = new("SCOTT", "FLIGHTS", "TABLE");
    private static readonly DbObjectRef Airports = new("SCOTT", "AIRPORTS", "TABLE");
    private static readonly DbObjectRef Jobs = new("HR", "JOBS", "TABLE");
    private static readonly DbObjectRef Notes = new("SCOTT", "INVOICE_NOTES", "TABLE");

    private static ConstraintInfo Pk(string name, params string[] cols) => new(name, ConstraintKind.PrimaryKey, cols);

    private static ConstraintInfo Fk(string name, DbObjectRef parent, string key, string[] cols, string[] refCols) =>
        new(name, ConstraintKind.ForeignKey, cols) { ReferencedTable = parent, ReferencedConstraint = key, ReferencedColumns = refCols };

    private static TableInfo Table(DbObjectRef t, string[] cols, params ConstraintInfo[] cons) =>
        new(t, [.. cols.Select((c, i) => new ColumnInfo(c, i + 1, "NUMBER"))]) { Constraints = cons };

    private static FakeMetadataProvider Meta()
    {
        var m = new FakeMetadataProvider();
        m.Schemas.AddRange(["HR", "SCOTT"]);
        m.Objects.AddRange([Emp, Dept, Items, Ships, Flights, Airports, Jobs, Notes]);
        m.Tables[Emp] = Table(Emp, ["EMPNO", "ENAME", "MGR", "DEPTNO", "JOB_ID"],
            Pk("PK_EMP", "EMPNO"),
            Fk("FK_EMP_DEPT", Dept, "PK_DEPT", ["DEPTNO"], ["DEPTNO"]),
            Fk("FK_EMP_MGR", Emp, "PK_EMP", ["MGR"], ["EMPNO"]),
            Fk("FK_EMP_JOB", Jobs, "PK_JOBS", ["JOB_ID"], ["JOB_ID"]));
        m.Tables[Dept] = Table(Dept, ["DEPTNO", "DNAME"], Pk("PK_DEPT", "DEPTNO"));
        m.Tables[Jobs] = Table(Jobs, ["JOB_ID", "TITLE"], Pk("PK_JOBS", "JOB_ID"));
        m.Tables[Items] = Table(Items, ["ORDER_ID", "LINE_NO", "QTY"], Pk("PK_ORDER_ITEMS", "ORDER_ID", "LINE_NO"));
        m.Tables[Ships] = Table(Ships, ["SHIP_ID", "ORDER_ID", "LINE_NO"],
            Pk("PK_SHIP", "SHIP_ID"),
            Fk("FK_SHIP_ITEM", Items, "PK_ORDER_ITEMS", ["ORDER_ID", "LINE_NO"], ["ORDER_ID", "LINE_NO"]));
        m.Tables[Flights] = Table(Flights, ["FLIGHT_ID", "FROM_AIRPORT", "TO_AIRPORT"],
            Pk("PK_FLIGHTS", "FLIGHT_ID"),
            Fk("FK_FLIGHT_FROM", Airports, "PK_AIRPORTS", ["FROM_AIRPORT"], ["CODE"]),
            Fk("FK_FLIGHT_TO", Airports, "PK_AIRPORTS", ["TO_AIRPORT"], ["CODE"]));
        m.Tables[Airports] = Table(Airports, ["CODE", "NAME"], Pk("PK_AIRPORTS", "CODE"));
        m.Tables[Notes] = Table(Notes, ["NOTE_ID", "DEPTNO"], Pk("PK_NOTES", "NOTE_ID"),
            Fk("FK_NOTE_DEPT", Dept, "PK_DEPT", ["DEPTNO"], ["DEPTNO"]));
        m.ReferencedBy[("SCOTT", "DEPT")] =
        [
            new ReferencingForeignKey("SCOTT", "EMP", "FK_EMP_DEPT", ["DEPTNO"], "PK_DEPT"),
            new ReferencingForeignKey("SCOTT", "INVOICE_NOTES", "FK_NOTE_DEPT", ["DEPTNO"], "PK_DEPT"),
        ];
        m.ReferencedBy[("SCOTT", "EMP")] = [new ReferencingForeignKey("SCOTT", "EMP", "FK_EMP_MGR", ["MGR"], "PK_EMP")];
        m.ReferencedBy[("SCOTT", "ORDER_ITEMS")] = [new ReferencingForeignKey("SCOTT", "SHIPMENT_LINES", "FK_SHIP_ITEM", ["ORDER_ID", "LINE_NO"], "PK_ORDER_ITEMS")];
        return m;
    }

    private static Task<CompletionResult> Complete(CompletionProvider p, string withCaret)
    {
        int offset = withCaret.IndexOf('|', StringComparison.Ordinal);
        return p.GetCompletionsAsync(new FakeSession(), withCaret.Remove(offset, 1), offset, CancellationToken.None);
    }

    private static List<CompletionItem> Joins(CompletionResult r) => [.. r.Items.Where(i => i.Kind == CompletionItemKind.Join)];

    [Fact]
    public async Task Join_after_child_table_suggests_parents_with_alias_and_on_condition_first()
    {
        using var p = new CompletionProvider(Meta());
        var r = await Complete(p, "SELECT * FROM emp e JOIN |");

        var joins = Joins(r);
        Assert.Equal(
            ["DEPT D ON E.DEPTNO = D.DEPTNO", "EMP E1 ON E.MGR = E1.EMPNO", "JOBS J ON E.JOB_ID = J.JOB_ID"],
            joins.Select(i => i.Label));
        Assert.Equal(joins.Select(i => i.Label), r.Items.Take(joins.Count).Select(i => i.Label)); // FK 후보가 맨 앞
        Assert.Equal("FK: EMP.DEPTNO → DEPT", joins[0].Detail);
        Assert.Equal("DEPT D ON E.DEPTNO = D.DEPTNO", joins[0].InsertText);
        Assert.Equal("HR.JOBS J ON E.JOB_ID = J.JOB_ID", joins[2].InsertText); // 다른 스키마는 스키마를 붙여 넣는다
        Assert.Equal("FK: EMP.JOB_ID → HR.JOBS", joins[2].Detail);
        Assert.Contains(r.Items, i => i.Kind == CompletionItemKind.Table && i.Label == "DEPT"); // 보통 테이블 후보도 그대로
    }

    [Fact]
    public async Task Join_after_parent_table_suggests_children()
    {
        using var p = new CompletionProvider(Meta());
        var r = await Complete(p, "SELECT * FROM dept d JOIN |");

        var joins = Joins(r);
        Assert.Equal(["EMP E ON D.DEPTNO = E.DEPTNO", "INVOICE_NOTES IN1 ON D.DEPTNO = IN1.DEPTNO"], joins.Select(i => i.Label));
        Assert.Equal("FK: EMP.DEPTNO → DEPT", joins[0].Detail);
    }

    [Fact]
    public async Task Lower_case_typing_inserts_lower_case_join()
    {
        using var p = new CompletionProvider(Meta());
        var r = await Complete(p, "select * from emp e left join de|");

        var join = Assert.Single(Joins(r));
        Assert.Equal("dept d on e.deptno = d.deptno", join.InsertText);
        Assert.Equal(join.InsertText, join.Label);
    }

    [Fact]
    public async Task Multi_column_fk_joins_conditions_with_and()
    {
        using var p = new CompletionProvider(Meta());
        var r = await Complete(p, "SELECT * FROM order_items oi JOIN |");

        Assert.Equal(["SHIPMENT_LINES SL ON OI.ORDER_ID = SL.ORDER_ID AND OI.LINE_NO = SL.LINE_NO"], Joins(r).Select(i => i.Label));
        Assert.Equal("FK: SHIPMENT_LINES.ORDER_ID, LINE_NO → ORDER_ITEMS", Joins(r)[0].Detail);
    }

    [Fact]
    public async Task Two_fks_between_the_same_tables_give_one_item_each()
    {
        using var p = new CompletionProvider(Meta());
        var r = await Complete(p, "SELECT * FROM flights f JOIN |");

        Assert.Equal(["AIRPORTS A ON F.FROM_AIRPORT = A.CODE", "AIRPORTS A ON F.TO_AIRPORT = A.CODE"], Joins(r).Select(i => i.Label));
    }

    [Fact]
    public async Task Generated_alias_avoids_aliases_in_the_query()
    {
        using var p = new CompletionProvider(Meta());
        var r = await Complete(p, "SELECT * FROM dept e JOIN |");

        Assert.Equal("EMP E1 ON E.DEPTNO = E1.DEPTNO", Joins(r)[0].Label);
    }

    [Fact]
    public async Task Tables_already_in_the_query_are_not_suggested_again()
    {
        using var p = new CompletionProvider(Meta());
        var r = await Complete(p, "SELECT * FROM emp e JOIN dept d ON e.deptno = d.deptno JOIN |");

        // DEPT 는 이미 있다. DEPT 쪽 자식 INVOICE_NOTES 는 새 후보, EMP 자기 참조는 남는다.
        Assert.Equal(
            ["INVOICE_NOTES IN1 ON D.DEPTNO = IN1.DEPTNO", "EMP E1 ON E.MGR = E1.EMPNO", "JOBS J ON E.JOB_ID = J.JOB_ID"],
            Joins(r).Select(i => i.Label));
    }

    [Fact]
    public async Task Comma_in_from_list_inserts_table_and_alias_only()
    {
        using var p = new CompletionProvider(Meta());
        var r = await Complete(p, "SELECT * FROM EMP E, |");

        Assert.Equal(["DEPT D", "EMP E1", "JOBS J"], Joins(r).Select(i => i.Label));
        Assert.Equal("FK: EMP.DEPTNO → DEPT", Joins(r)[0].Detail);
    }

    [Fact]
    public async Task After_on_suggests_fk_conditions_before_columns()
    {
        using var p = new CompletionProvider(Meta());
        var r = await Complete(p, "SELECT * FROM emp e JOIN dept d ON |");

        Assert.Equal(CompletionItemKind.Join, r.Items[0].Kind);
        Assert.Equal("E.DEPTNO = D.DEPTNO", r.Items[0].Label);
        Assert.Equal("FK: EMP.DEPTNO → DEPT", r.Items[0].Detail);
        Assert.Single(Joins(r));
        Assert.Contains(r.Items, i => i.Kind == CompletionItemKind.Column);
    }

    [Fact]
    public async Task After_on_typing_the_joined_alias_flips_the_condition()
    {
        using var p = new CompletionProvider(Meta());
        var r = await Complete(p, "select * from emp e join dept d on d|");

        Assert.Equal(["d.deptno = e.deptno"], Joins(r).Select(i => i.Label));
    }

    [Fact]
    public async Task After_on_parent_first_and_multi_column_and_self_reference()
    {
        using var p = new CompletionProvider(Meta());

        var parentFirst = await Complete(p, "SELECT * FROM dept d JOIN emp e ON |");
        Assert.Equal(["D.DEPTNO = E.DEPTNO"], Joins(parentFirst).Select(i => i.Label));

        var multi = await Complete(p, "SELECT * FROM order_items oi JOIN shipment_lines sl ON |");
        Assert.Equal(["OI.ORDER_ID = SL.ORDER_ID AND OI.LINE_NO = SL.LINE_NO"], Joins(multi).Select(i => i.Label));

        var self = await Complete(p, "SELECT * FROM emp e JOIN emp m ON |");
        Assert.Equal(["E.MGR = M.EMPNO"], Joins(self).Select(i => i.Label)); // 외래키 하나에 후보 하나
    }

    [Fact]
    public async Task Old_cache_without_referenced_columns_uses_the_parent_key()
    {
        var m = Meta();
        m.Tables[Emp] = Table(Emp, ["EMPNO", "DEPTNO"], Pk("PK_EMP", "EMPNO"),
            new ConstraintInfo("FK_EMP_DEPT", ConstraintKind.ForeignKey, ["DEPTNO"]) { ReferencedTable = Dept });
        m.ReferencedBy.Clear();
        using var p = new CompletionProvider(m);
        var r = await Complete(p, "SELECT * FROM emp e JOIN |");

        Assert.Equal(["DEPT D ON E.DEPTNO = D.DEPTNO"], Joins(r).Select(i => i.Label));
    }

    /// <summary>실제 제공자의 테이블 정보처럼 외래키에 참조 열이 없으면(참조 키 이름만) 부모 테이블 정보의 키로 짝을 맞춘다(부모들은 함께 읽는다).</summary>
    [Fact]
    public async Task Fks_without_referenced_columns_use_the_parent_keys()
    {
        var m = Meta();
        m.Tables[Emp] = Table(Emp, ["EMPNO", "MGR", "DEPTNO", "JOB_ID"], Pk("PK_EMP", "EMPNO"),
            new ConstraintInfo("FK_EMP_DEPT", ConstraintKind.ForeignKey, ["DEPTNO"]) { ReferencedTable = Dept, ReferencedConstraint = "PK_DEPT" },
            new ConstraintInfo("FK_EMP_MGR", ConstraintKind.ForeignKey, ["MGR"]) { ReferencedTable = Emp, ReferencedConstraint = "PK_EMP" },
            new ConstraintInfo("FK_EMP_JOB", ConstraintKind.ForeignKey, ["JOB_ID"]) { ReferencedTable = Jobs, ReferencedConstraint = "PK_JOBS" });
        using var p = new CompletionProvider(m);
        var r = await Complete(p, "SELECT * FROM emp e JOIN |");

        Assert.Equal(
            ["DEPT D ON E.DEPTNO = D.DEPTNO", "EMP E1 ON E.MGR = E1.EMPNO", "JOBS J ON E.JOB_ID = J.JOB_ID"],
            Joins(r).Select(i => i.Label));
        Assert.False(r.IsPartial);
    }

    [Fact]
    public async Task Unknown_tables_give_no_join_items()
    {
        using var p = new CompletionProvider(Meta());
        var r = await Complete(p, "SELECT * FROM nowhere n JOIN |");

        Assert.Empty(Joins(r));
        Assert.Contains(r.Items, i => i.Label == "DEPT");
    }

    [Fact]
    public async Task Referenced_by_lookup_is_cached_between_calls()
    {
        var m = Meta();
        using var p = new CompletionProvider(m);
        await Complete(p, "SELECT * FROM dept d JOIN |");
        int calls = m.DetailPartCalls;
        await Complete(p, "SELECT * FROM dept d JOIN e|");

        Assert.Equal(1, calls);
        Assert.Equal(calls, m.DetailPartCalls);
    }

    [Fact]
    public async Task Slow_lookup_answers_from_cached_tables()
    {
        var m = Meta();
        m.ListObjectsGate = new TaskCompletionSource(); // 객체 목록이 끝나지 않는다
        using var p = new CompletionProvider(m, null, TimeSpan.FromMilliseconds(30));
        var r = await Complete(p, "SELECT * FROM emp e JOIN |");

        Assert.True(r.IsPartial);
        Assert.Contains(Joins(r), i => i.Label == "DEPT D ON E.DEPTNO = D.DEPTNO");
        m.ListObjectsGate.SetResult();
    }
}
