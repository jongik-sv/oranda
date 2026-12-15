using Oranda.Core.Ai.Wiki.Register;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.Language.Tests.Ai.Wiki.Register;

public class SqlBindRewriterTests
{
    const string Sql = "SELECT * FROM TB_RTN_HDR R WHERE R.STS = 'C' AND R.PLANT_CD = 'P100' AND R.QTY > 1000 AND R.RTN_DT >= DATE '2026-11-01'";

    static (string Sql, IReadOnlyList<QueryBind> Binds) Run(params int[] idx)
    {
        var all = SqlValueScanner.Scan(Sql, false).Values;
        var chosen = idx.Select(i => all[i]).ToList();
        return SqlBindRewriter.Apply(Sql, chosen, chosen.Select(c => c.SuggestedName).ToList());
    }

    [Fact]
    public void Apply_replaces_ranges_back_to_front()
    {
        var r = Run(1, 2);
        Assert.Equal("SELECT * FROM TB_RTN_HDR R WHERE R.STS = 'C' AND R.PLANT_CD = :PLANT_CD AND R.QTY > :QTY AND R.RTN_DT >= DATE '2026-11-01'", r.Sql);
    }

    [Fact]
    public void Apply_lists_binds_without_values()
    {
        var r = Run(1, 2);
        Assert.Equal(new[] { new QueryBind("PLANT_CD", "VARCHAR2"), new QueryBind("QTY", "NUMBER") }, r.Binds);
        Assert.DoesNotContain("P100", r.Sql);
        Assert.DoesNotContain("1000", r.Sql);
    }

    [Fact]
    public void Apply_date_replaces_keyword_too()
    {
        var r = Run(3);
        Assert.EndsWith("R.RTN_DT >= :RTN_DT", r.Sql);
        Assert.Equal(new QueryBind("RTN_DT", "DATE"), Assert.Single(r.Binds));
    }

    [Fact]
    public void Apply_keeps_existing_binds_without_duplicates()
    {
        var sql = "SELECT * FROM EMP WHERE A = :A AND B = 'xyz'";
        var f = SqlValueScanner.Scan(sql, false).Values;
        var r = SqlBindRewriter.Apply(sql, f, ["B"]);
        Assert.Equal(new[] { new QueryBind("A", "VARCHAR2"), new QueryBind("B", "VARCHAR2") }, r.Binds);
    }

    [Fact]
    public void Timestamp_is_replaced_whole_and_typed()
    {
        const string sql = "SELECT * FROM EMP WHERE HIRE_TS >= TIMESTAMP '2026-11-01 00:00:00'";
        var all = SqlValueScanner.Scan(sql, false).Values;
        var r = SqlBindRewriter.Apply(sql, all, [.. all.Select(v => v.SuggestedName)]);
        Assert.Equal("SELECT * FROM EMP WHERE HIRE_TS >= :HIRE_TS", r.Sql);
        Assert.Equal([new QueryBind("HIRE_TS", "TIMESTAMP")], r.Binds);
    }

    [Fact]
    public void Interval_is_never_rewritten_even_when_passed()
    {
        const string sql = "SELECT * FROM EMP WHERE HIRE_DT > SYSDATE - INTERVAL '5' DAY AND ENAME = 'SCOTT'";
        var all = SqlValueScanner.Scan(sql, true).Values;
        var r = SqlBindRewriter.Apply(sql, all, [.. all.Select(v => v.SuggestedName)]);
        Assert.Equal("SELECT * FROM EMP WHERE HIRE_DT > SYSDATE - INTERVAL '5' DAY AND ENAME = :ENAME", r.Sql);
        Assert.Equal([new QueryBind("ENAME", "VARCHAR2")], r.Binds);
    }
}
