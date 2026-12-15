using Oranda.App.Features.ResultGrid;
using Oranda.Core.Execution;
using Oranda.Core.Metadata;

namespace Oranda.App.Tests.Features.ResultGrid;

/// <summary>코드 값 풀이(idea §2.4)의 규칙: 이름 열 고르기, 키 값 맞추기, 조회 문장(바인드만).</summary>
public sealed class CodeNameRuleTests
{
    private static readonly DbObjectRef Dept = new("SCOTT", "DEPT", "TABLE");

    private static ColumnInfo Col(string name, int position, string type = "VARCHAR2", string? comment = null) =>
        new(name, position, type) { Comment = comment };

    private static TableInfo Table(params ColumnInfo[] columns) => new(Dept, columns);

    [Theory]
    [InlineData("DEPT_NM")]
    [InlineData("DEPT_NAME")]
    [InlineData("DNAME")]
    [InlineData("deptnm")]
    public void Name_suffix_columns_are_picked(string name)
    {
        var picked = CodeNameRule.PickNameColumn(Table(Col("DEPTNO", 1, "NUMBER"), Col("LOC", 2), Col(name, 3)), ["DEPTNO"]);

        Assert.Equal(name, picked?.Name);
    }

    [Fact]
    public void The_first_name_column_by_position_wins()
    {
        var picked = CodeNameRule.PickNameColumn(Table(Col("DEPTNO", 1, "NUMBER"), Col("DEPT_NM", 3), Col("ENG_NAME", 2)), ["DEPTNO"]);

        Assert.Equal("ENG_NAME", picked?.Name);
    }

    [Fact]
    public void A_varchar2_column_whose_comment_says_name_is_the_fallback()
    {
        var picked = CodeNameRule.PickNameColumn(
            Table(Col("CODE", 1), Col("REMARK", 2, comment: "비고"), Col("LABEL", 3, comment: "부서명"), Col("TITLE", 4, comment: "표시 이름")),
            ["CODE"]);

        Assert.Equal("LABEL", picked?.Name);
    }

    [Fact]
    public void Key_columns_non_text_columns_and_sensitive_columns_are_never_picked()
    {
        // 키 자체·숫자 열·고객명(민감 컬럼 규칙)은 고르지 않는다.
        Assert.Null(CodeNameRule.PickNameColumn(Table(Col("CUST_NM", 1), Col("ITEM_NM", 2, "NUMBER")), ["CUST_ID"]));
        Assert.Null(CodeNameRule.PickNameColumn(Table(Col("CODE_NM", 1)), ["CODE_NM"]));
        Assert.Equal("ITEM_NM", CodeNameRule.PickNameColumn(Table(Col("CUST_NM", 1), Col("ITEM_NM", 2)), ["ID"])?.Name);
    }

    [Fact]
    public void No_name_column_gives_null()
    {
        Assert.Null(CodeNameRule.PickNameColumn(Table(Col("DEPTNO", 1, "NUMBER"), Col("LOC", 2, comment: "위치")), ["DEPTNO"]));
    }

    [Fact]
    public void Numeric_keys_compare_equal_across_scale_and_raw_text()
    {
        Assert.Equal("10", CodeNameRule.NormalizeKey(10m, numeric: true));
        Assert.Equal("10", CodeNameRule.NormalizeKey(10.00m, numeric: true));
        Assert.Equal("10", CodeNameRule.NormalizeKey("10.0", numeric: true));
        Assert.Equal("10", CodeNameRule.NormalizeKey(10, numeric: true));
        Assert.Equal("10.5", CodeNameRule.NormalizeKey(10.50m, numeric: true));
        Assert.Equal("10", CodeNameRule.NormalizeKey(10L, numeric: false));
    }

    [Fact]
    public void Text_keys_are_kept_as_is_and_null_or_unusable_values_are_skipped()
    {
        Assert.Equal("A01 ", CodeNameRule.NormalizeKey("A01 ", numeric: false));
        Assert.Null(CodeNameRule.NormalizeKey(null, numeric: false));
        Assert.Null(CodeNameRule.NormalizeKey(DBNull.Value, numeric: true));
        Assert.Null(CodeNameRule.NormalizeKey(string.Empty, numeric: false));
        Assert.Null(CodeNameRule.NormalizeKey(DateTime.Today, numeric: false));
        Assert.Null(CodeNameRule.NormalizeKey(new byte[] { 1 }, numeric: false));
    }

    [Fact]
    public void Lookup_query_quotes_names_and_passes_every_key_as_a_bind()
    {
        var column = new CodeLookupColumn(3, Dept, "DEPTNO", "DNAME", Numeric: true);
        var keys = new[]
        {
            new CodeKey("10", new BindValue(BindDataType.Number, 10m)),
            new CodeKey("20", new BindValue(BindDataType.Number, 20m)),
        };

        var (stmt, binds) = CodeNameRule.BuildQuery(column, keys);

        Assert.Equal("SELECT \"DEPTNO\", \"DNAME\" FROM \"SCOTT\".\"DEPT\" WHERE \"DEPTNO\" IN (:k1, :k2)", stmt.Text);
        Assert.Equal(StatementKind.Query, stmt.Kind);
        Assert.Equal(["k1", "k2"], stmt.BindNames);
        Assert.Equal(10m, binds["k1"].Value);
        Assert.Equal(20m, binds["k2"].Value);
        Assert.Equal("DEPT.DNAME", column.SourceLabel);
    }

    [Fact]
    public void Lookup_query_refuses_empty_or_oversized_key_lists()
    {
        var column = new CodeLookupColumn(0, Dept, "DEPTNO", "DNAME", Numeric: true);
        var many = Enumerable.Range(0, CodeNameRule.MaxKeysPerQuery + 1)
            .Select(i => new CodeKey(i.ToString(System.Globalization.CultureInfo.InvariantCulture), new BindValue(BindDataType.Number, (decimal)i)))
            .ToList();

        Assert.Throws<ArgumentOutOfRangeException>(() => CodeNameRule.BuildQuery(column, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => CodeNameRule.BuildQuery(column, many));
    }
}
