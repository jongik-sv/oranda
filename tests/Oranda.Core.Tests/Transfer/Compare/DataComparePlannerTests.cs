using Oranda.Core.Metadata;
using Oranda.Core.Rollback;
using Oranda.Core.Rollback.Literals;
using Oranda.Core.Transfer.Compare;
using Oranda.Testing.Rollback;

namespace Oranda.Core.Tests.Transfer.Compare;

/// <summary>비교 계획(공통 열·키·뺀 열 안내)과 양쪽 SELECT 글.</summary>
public class DataComparePlannerTests
{
    private static readonly Func<ColumnInfo, RollbackValueKind> Kind = OracleFamilyLiterals.KindOf;

    private static TableInfo Table(string name, IReadOnlyList<ColumnInfo> columns, params string[] pk) =>
        new(new DbObjectRef("SCOTT", name, "TABLE"), columns)
        {
            Constraints = pk.Length == 0 ? [] : [new ConstraintInfo("PK_" + name, ConstraintKind.PrimaryKey, pk)],
        };

    private static ColumnInfo C(string name, int pos, string type) => new(name, pos, type);

    private static readonly TableInfo Emp = Table("EMP",
        [C("EMPNO", 1, "NUMBER"), C("ENAME", 2, "VARCHAR2"), C("HIREDATE", 3, "DATE"), C("RESUME", 4, "CLOB"), C("SAL", 5, "NUMBER"), C("BONUS", 6, "NUMBER")],
        "EMPNO");

    [Fact]
    public void Plans_common_columns_with_the_primary_key()
    {
        var target = Table("EMP2", [C("EMPNO", 1, "NUMBER"), C("SAL", 2, "NUMBER"), C("ENAME", 3, "VARCHAR"), C("HIREDATE", 4, "DATE"), C("RESUME", 5, "CLOB"), C("DEPTNO", 6, "NUMBER")]);
        var r = DataComparePlanner.Plan(Emp, Kind, target, Kind, null);

        Assert.Null(r.Error);
        var plan = r.Plan!;
        Assert.Equal(["EMPNO", "ENAME", "HIREDATE", "RESUME", "SAL"], plan.Columns.Select(c => c.Name));
        Assert.Equal(["EMPNO"], plan.KeyNames);
        Assert.Equal(CompareMode.Lob, plan.Columns[3].Mode);
        Assert.Contains(plan.Notes, n => n.Text.Contains("BONUS", StringComparison.Ordinal) && n.Text.Contains("원본에만", StringComparison.Ordinal));
        Assert.Contains(plan.Notes, n => n.Text.Contains("DEPTNO", StringComparison.Ordinal) && n.Text.Contains("대상에만", StringComparison.Ordinal));
        Assert.Contains(plan.Notes, n => n.Text.Contains("RESUME", StringComparison.Ordinal) && n.Text.Contains("SHA-256", StringComparison.Ordinal));
    }

    [Fact]
    public void Uses_the_target_key_when_the_source_has_none_and_chosen_keys_override_both()
    {
        var noPk = Emp with { Constraints = [] };
        var target = Table("EMP", Emp.Columns, "ENAME");
        Assert.Equal(["ENAME"], DataComparePlanner.Plan(noPk, Kind, target, Kind, null).Plan!.KeyNames);

        var chosen = DataComparePlanner.Plan(Emp, Kind, Emp, Kind, ["ename", "HIREDATE"]).Plan!;
        Assert.Equal(["ENAME", "HIREDATE"], chosen.KeyNames);
    }

    [Fact]
    public void Refuses_when_there_is_no_usable_key()
    {
        var noPk = Emp with { Constraints = [] };
        Assert.Contains("키", DataComparePlanner.Plan(noPk, Kind, noPk, Kind, null).Error?.Text, StringComparison.Ordinal);
        Assert.Contains("NOPE", DataComparePlanner.Plan(Emp, Kind, Emp, Kind, ["NOPE"]).Error?.Text, StringComparison.Ordinal);
        Assert.Contains("RESUME", DataComparePlanner.Plan(Emp, Kind, Emp, Kind, ["RESUME"]).Error?.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Warns_when_a_key_column_can_hold_null()
    {
        var source = Table("T", [new ColumnInfo("ID", 1, "NUMBER") { IsNullable = false }, C("CODE", 2, "VARCHAR2")], "ID");
        var target = Table("T", [new ColumnInfo("ID", 1, "NUMBER") { IsNullable = false }, new ColumnInfo("CODE", 2, "VARCHAR2") { IsNullable = false }], "ID");

        var byPk = DataComparePlanner.Plan(source, Kind, target, Kind, null).Plan!;
        Assert.DoesNotContain(byPk.Notes, n => n.Template == DataCompareText.NullableKeyColumns);

        var byCode = DataComparePlanner.Plan(source, Kind, target, Kind, ["CODE"]).Plan!;
        var note = Assert.Single(byCode.Notes, n => n.Template == DataCompareText.NullableKeyColumns);
        Assert.Equal(["CODE"], note.Args);
        Assert.Contains("NULL", note.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Messages_carry_a_template_and_args_for_translation()
    {
        var m = new CompareMessage("{0} 와 {1} — {0}", "A{1}", "B");
        Assert.Equal("A{1} 와 B — A{1}", m.Text);
        Assert.Equal("{9} 그대로", new CompareMessage("{9} 그대로").Text);
    }

    [Fact]
    public void Skips_columns_whose_types_differ_and_unsupported_types()
    {
        var source = Table("T", [C("ID", 1, "NUMBER"), C("A", 2, "NUMBER"), C("X", 3, "XMLTYPE"), C("V", 4, "NUMBER")], "ID");
        var target = Table("T", [C("ID", 1, "NUMBER"), C("A", 2, "VARCHAR2"), C("X", 3, "XMLTYPE"), new ColumnInfo("V", 4, "NUMBER") { IsVirtual = true }], "ID");
        var plan = DataComparePlanner.Plan(source, Kind, target, Kind, null).Plan!;

        Assert.Equal(["ID"], plan.Columns.Select(c => c.Name));
        Assert.Contains(plan.Notes, n => n.Text.Contains('A') && n.Text.Contains("형식", StringComparison.Ordinal));
        Assert.Contains(plan.Notes, n => n.Text.Contains('X') && n.Text.Contains("비교할 수 없는", StringComparison.Ordinal));
        Assert.Contains(plan.Notes, n => n.Text.Contains('V') && n.Text.Contains("가상", StringComparison.Ordinal));
    }

    [Fact]
    public void Text_and_national_text_compare_together()
    {
        var target = Table("EMP", [C("EMPNO", 1, "NUMBER"), C("ENAME", 2, "NVARCHAR2")], "EMPNO");
        var plan = DataComparePlanner.Plan(Emp, Kind, target, Kind, null).Plan!;
        Assert.Equal(["EMPNO", "ENAME"], plan.Columns.Select(c => c.Name));
        Assert.Equal(RollbackValueKind.NationalText, plan.Columns[1].Target.Kind);
    }

    [Fact]
    public void Select_reads_fixed_format_text_and_orders_by_the_key()
    {
        var plan = DataComparePlanner.Plan(Emp, Kind, Emp, Kind, ["ENAME"]).Plan!;
        var dialect = new FakeRollbackDialect();

        var oracle = DataCompareQueries.Select(plan, DataCompareSide.Source, dialect, "deptno = 10", binaryTextSort: true);
        Assert.Equal(
            "SELECT TO_CHAR(t.\"EMPNO\", 'TM9', 'NLS_NUMERIC_CHARACTERS=''.,'''), t.\"ENAME\", TO_CHAR(t.\"HIREDATE\", 'SYYYY-MM-DD HH24:MI:SS'), t.\"RESUME\", "
            + "TO_CHAR(t.\"SAL\", 'TM9', 'NLS_NUMERIC_CHARACTERS=''.,'''), TO_CHAR(t.\"BONUS\", 'TM9', 'NLS_NUMERIC_CHARACTERS=''.,''') FROM \"SCOTT\".\"EMP\" t WHERE (deptno = 10) AND t.\"ENAME\" IS NOT NULL "
            + "ORDER BY NLSSORT(t.\"ENAME\", 'NLS_SORT=BINARY')",
            oracle);

        var plain = DataCompareQueries.Select(plan, DataCompareSide.Target, dialect, "  ", binaryTextSort: false);
        Assert.EndsWith("FROM \"SCOTT\".\"EMP\" t WHERE t.\"ENAME\" IS NOT NULL ORDER BY t.\"ENAME\"", plain, StringComparison.Ordinal);
    }

    [Fact]
    public void Select_drops_a_trailing_semicolon_from_the_filter()
    {
        var plan = DataComparePlanner.Plan(Emp, Kind, Emp, Kind, null).Plan!;
        var sql = DataCompareQueries.Select(plan, DataCompareSide.Source, new FakeRollbackDialect(), "WHERE sal > 1000;", binaryTextSort: false);
        Assert.Contains("WHERE (sal > 1000) AND t.\"EMPNO\" IS NOT NULL ORDER BY t.\"EMPNO\"", sql, StringComparison.Ordinal);
    }
}
