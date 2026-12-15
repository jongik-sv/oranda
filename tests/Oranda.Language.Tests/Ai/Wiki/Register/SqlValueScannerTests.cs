using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.Language.Tests.Ai.Wiki.Register;

public class SqlValueScannerTests
{
    const string Sql = "SELECT * FROM TB_RTN_HDR R WHERE R.STS = 'C' AND R.PLANT_CD = 'P100' AND R.QTY > 1000 AND R.RTN_DT >= DATE '2026-11-01'";

    [Fact]
    public void Finds_string_number_and_date()
    {
        var v = SqlValueScanner.Scan(Sql, false).Values;
        Assert.Equal(4, v.Count);
        Assert.Equal(("'C'", SqlValueKind.Text, "STS", false), (v[0].Literal, v[0].Kind, v[0].SuggestedName, v[0].CheckedByDefault));
        Assert.Equal(("'P100'", SqlValueKind.Text, "PLANT_CD", true), (v[1].Literal, v[1].Kind, v[1].SuggestedName, v[1].CheckedByDefault));
        Assert.Equal(("1000", SqlValueKind.Number, "QTY", true), (v[2].Literal, v[2].Kind, v[2].SuggestedName, v[2].CheckedByDefault));
        Assert.Equal(("DATE '2026-11-01'", SqlValueKind.Date, "RTN_DT", true), (v[3].Literal, v[3].Kind, v[3].SuggestedName, v[3].CheckedByDefault));
        Assert.Equal(Sql.IndexOf("DATE '", StringComparison.Ordinal), v[3].Start);
        Assert.Equal(v[3].Literal.Length, v[3].Length);
    }

    [Theory]
    [InlineData("N'abc'", true)]
    [InlineData("N'Y'", false)]
    [InlineData("nq'[abc]'", true)]
    [InlineData("q'[Y]'", false)]
    [InlineData("'abc'", true)]
    public void Default_check_uses_content_length_for_prefixed_literals(string literal, bool expected)
    {
        var v = Assert.Single(SqlValueScanner.Scan("SELECT * FROM EMP WHERE NM = " + literal, false).Values);
        Assert.Equal(literal, v.Literal);
        Assert.Equal(expected, v.CheckedByDefault);
    }

    [Fact]
    public void Production_checks_everything() =>
        Assert.All(SqlValueScanner.Scan(Sql, true).Values, x => Assert.True(x.CheckedByDefault));

    [Fact]
    public void Finds_q_quote_literal()
    {
        var v = SqlValueScanner.Scan("SELECT 1 FROM EMP WHERE NM = q'[O'Brien]'", false).Values;
        var f = Assert.Single(v.Where(x => x.Kind == SqlValueKind.Text));
        Assert.Equal("q'[O'Brien]'", f.Literal);
        Assert.Equal("NM", f.SuggestedName);
    }

    [Fact]
    public void Between_names_from_and_to()
    {
        var v = SqlValueScanner.Scan("SELECT * FROM EMP WHERE D BETWEEN '20261101' AND '20261130'", false).Values;
        Assert.Equal(new List<string> { "D_FROM", "D_TO" }.AsEnumerable(), v.Select(x => x.SuggestedName));
    }

    [Fact]
    public void Skips_rownum_and_fetch_first()
    {
        Assert.Empty(SqlValueScanner.Scan("SELECT * FROM EMP WHERE ROWNUM <= 100", false).Values);
        Assert.Empty(SqlValueScanner.Scan("SELECT * FROM EMP FETCH FIRST 50 ROWS ONLY", false).Values);
        Assert.Empty(SqlValueScanner.Scan("SELECT * FROM EMP OFFSET 10 ROWS", false).Values);
    }

    [Fact]
    public void Reports_comment_and_hint_values_without_changing()
    {
        var sql = "SELECT /*+ INDEX(T IX_1) */ * FROM EMP T -- plant 'P100'";
        var scan = SqlValueScanner.Scan(sql, false);
        Assert.Empty(scan.Values);
        var c = Assert.Single(scan.Comments);
        Assert.Equal("-- plant 'P100'", c.Text);
        Assert.Equal(sql.IndexOf("--", StringComparison.Ordinal), c.Start);
    }

    [Fact]
    public void Reports_standalone_number_comment()
    {
        var c = Assert.Single(SqlValueScanner.Scan("SELECT * FROM EMP -- top 100 rows", false).Comments);
        Assert.Equal("-- top 100 rows", c.Text);
    }

    [Fact]
    public void Keeps_existing_binds()
    {
        var scan = SqlValueScanner.Scan("SELECT * FROM EMP WHERE A = :A AND B = 'xyz'", false);
        Assert.Equal(new List<string> { "A" }.AsEnumerable(), scan.ExistingBinds);
        Assert.Equal("B", Assert.Single(scan.Values).SuggestedName);
    }

    [Fact]
    public void Name_collision_gets_suffix()
    {
        var v = SqlValueScanner.Scan("SELECT * FROM EMP WHERE A = 'abc' AND A = 'def'", false).Values;
        Assert.Equal(new List<string> { "A", "A_2" }.AsEnumerable(), v.Select(x => x.SuggestedName));
    }

    [Fact]
    public void Unknown_context_gets_numbered_names()
    {
        var v = SqlValueScanner.Scan("SELECT * FROM EMP WHERE A IN ('abc', 'def')", false).Values;
        Assert.Equal(new List<string> { "V1", "V2" }.AsEnumerable(), v.Select(x => x.SuggestedName));
    }

    [Fact]
    public void Timestamp_literal_is_one_value_with_its_keyword()
    {
        const string sql = "SELECT * FROM EMP WHERE HIRE_TS >= TIMESTAMP '2026-11-01 00:00:00'";
        var v = Assert.Single(SqlValueScanner.Scan(sql, false).Values);
        Assert.Equal("TIMESTAMP '2026-11-01 00:00:00'", v.Literal);
        Assert.Equal(SqlValueKind.Timestamp, v.Kind);
        Assert.Equal(sql.IndexOf("TIMESTAMP", StringComparison.Ordinal), v.Start);
        Assert.Equal("HIRE_TS", v.SuggestedName);
        Assert.True(v.CheckedByDefault);
        Assert.True(v.Bindable);
    }

    [Theory]
    [InlineData("SELECT * FROM EMP WHERE HIRE_DT > SYSDATE - INTERVAL '5' DAY", "INTERVAL '5' DAY")]
    [InlineData("SELECT * FROM EMP WHERE HIRE_DT > SYSDATE - INTERVAL '1-2' YEAR TO MONTH", "INTERVAL '1-2' YEAR TO MONTH")]
    [InlineData("SELECT * FROM EMP WHERE HIRE_DT > SYSDATE - INTERVAL '100' DAY(3)", "INTERVAL '100' DAY(3)")]
    public void Interval_literal_is_reported_but_never_offered_for_binding(string sql, string literal)
    {
        foreach (var production in new[] { false, true })
        {
            var v = Assert.Single(SqlValueScanner.Scan(sql, production).Values); // 단위의 자릿수(3)는 따로 값이 아니다
            Assert.Equal(literal, v.Literal);
            Assert.Equal(SqlValueKind.Interval, v.Kind);
            Assert.False(v.CheckedByDefault);
            Assert.False(v.Bindable);
        }
    }
}
