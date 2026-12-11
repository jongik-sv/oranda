using Oranda.Language.Editing;

namespace Oranda.Language.Tests.Editing;

/// <summary>INSERT 내보내기의 결과 출처 판정(2026-12-11): 표 하나의 열 그대로 / 집계·조인·DISTINCT·집합 연산·WITH·계산식·읽지 못함.</summary>
public class ResultOriginAnalyzerTests
{
    [Theory]
    [InlineData("SELECT * FROM emp")]
    [InlineData("select empno, ename, sal from scott.emp e where e.deptno = :d order by 1")]
    [InlineData("SELECT e.empno, e.sal AS salary FROM emp e;")]
    [InlineData("SELECT empno FROM emp WHERE deptno IN (SELECT deptno FROM dept WHERE loc = 'X')")] // WHERE 의 하위 질의는 결과 모양을 바꾸지 않는다
    [InlineData("SELECT /*+ FULL(e) */ e.* FROM emp e -- 주석")]
    public void Plain_columns_of_one_table_are_single_table(string sql)
    {
        var o = ResultOriginAnalyzer.Analyze(sql);

        Assert.False(o.IsDerived, o.Reasons.ToString());
        Assert.Equal("EMP", o.Table!.Name);
    }

    [Fact]
    public void Sum_with_group_by_reports_both_and_the_function()
    {
        var o = ResultOriginAnalyzer.Analyze("SELECT d.deptno, SUM(d.sal) AS total_sal, count(*) cnt FROM emp d GROUP BY d.deptno");

        Assert.True(o.IsDerived);
        Assert.True(o.Has(ResultOriginReasons.Aggregate));
        Assert.True(o.Has(ResultOriginReasons.GroupBy));
        Assert.False(o.Has(ResultOriginReasons.Join));
        Assert.Equal(["SUM", "COUNT"], o.Aggregates);
        Assert.Null(o.Table);
        Assert.Equal(["DEPTNO", "TOTAL_SAL", "CNT"], o.Items.Select(i => i.Label ?? i.Source));
        Assert.Equal("SUM(d.sal)", o.Items[1].Source);
    }

    [Fact]
    public void Join_of_two_tables_is_derived()
    {
        var ansi = ResultOriginAnalyzer.Analyze("SELECT e.empno, d.dname FROM emp e JOIN dept d ON d.deptno = e.deptno");
        var comma = ResultOriginAnalyzer.Analyze("SELECT e.empno, d.dname FROM emp e, dept d WHERE d.deptno = e.deptno");

        Assert.Equal(ResultOriginReasons.Join, ansi.Reasons);
        Assert.Equal(ResultOriginReasons.Join, comma.Reasons);
    }

    [Fact]
    public void Distinct_is_derived()
    {
        Assert.Equal(ResultOriginReasons.Distinct, ResultOriginAnalyzer.Analyze("SELECT DISTINCT deptno FROM emp").Reasons);
        Assert.Equal(ResultOriginReasons.Distinct, ResultOriginAnalyzer.Analyze("select unique deptno from emp").Reasons);
    }

    [Fact]
    public void Union_is_a_set_operation()
    {
        var o = ResultOriginAnalyzer.Analyze("SELECT empno FROM emp UNION ALL SELECT deptno FROM dept");

        Assert.True(o.Has(ResultOriginReasons.SetOperation));
        Assert.Equal("UNION", o.SetOperator);
        Assert.Equal(["EMPNO"], o.Items.Select(i => i.Label));
    }

    [Fact]
    public void Cte_and_inline_view_are_derived()
    {
        var cte = ResultOriginAnalyzer.Analyze("WITH t (n) AS (SELECT empno FROM emp), u AS MATERIALIZED (SELECT 1 FROM dual) SELECT n FROM t");
        var view = ResultOriginAnalyzer.Analyze("SELECT x.empno FROM (SELECT empno FROM emp) x");

        Assert.Equal(ResultOriginReasons.With, cte.Reasons);
        Assert.Equal(["N"], cte.Items.Select(i => i.Label));
        Assert.Equal(ResultOriginReasons.Subquery, view.Reasons);
    }

    [Theory]
    [InlineData("SELECT empno, sal * 12 AS annual FROM emp")]
    [InlineData("SELECT empno, NVL(comm, 0) FROM emp")]
    [InlineData("SELECT empno, 'A' kind FROM emp")]
    [InlineData("SELECT empno, SYSDATE FROM emp")]
    [InlineData("SELECT 1 n FROM dual")]
    [InlineData("SELECT empno, ROW_NUMBER() OVER (ORDER BY sal) rn FROM emp")] // 분석 함수는 집계가 아니라 계산식
    public void Computed_columns_are_derived(string sql)
    {
        Assert.Equal(ResultOriginReasons.Computed, ResultOriginAnalyzer.Analyze(sql).Reasons);
    }

    [Fact]
    public void Scalar_subquery_in_the_select_list_is_derived()
    {
        var o = ResultOriginAnalyzer.Analyze("SELECT e.empno, (SELECT d.dname FROM dept d WHERE d.deptno = e.deptno) dname FROM emp e");

        Assert.Equal(ResultOriginReasons.Subquery, o.Reasons);
        Assert.Equal("DNAME", o.Items[1].Label);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("BEGIN OPEN :c FOR SELECT * FROM emp; END;")]
    [InlineData("SELECT empno")]
    [InlineData("SELECT (empno FROM emp")]
    [InlineData("UPDATE emp SET sal = 0")]
    public void Unparseable_or_not_a_query_is_derived_unknown(string? sql)
    {
        var o = ResultOriginAnalyzer.Analyze(sql);

        Assert.True(o.IsDerived);
        Assert.True(o.Has(ResultOriginReasons.Unknown));
    }

    [Fact]
    public void Several_reasons_are_collected_together()
    {
        var o = ResultOriginAnalyzer.Analyze("SELECT d.dname, SUM(e.sal) total_sal FROM emp e JOIN dept d ON d.deptno = e.deptno GROUP BY d.dname");

        Assert.Equal(ResultOriginReasons.Aggregate | ResultOriginReasons.GroupBy | ResultOriginReasons.Join, o.Reasons);
    }
}
