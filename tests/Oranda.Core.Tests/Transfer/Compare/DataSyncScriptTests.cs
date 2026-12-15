using Oranda.Core.Metadata;
using Oranda.Core.Rollback;
using Oranda.Core.Transfer.Compare;
using Oranda.Testing.Rollback;
using static Oranda.Core.Tests.Transfer.Compare.DataCompareEngineTests;

namespace Oranda.Core.Tests.Transfer.Compare;

/// <summary>대상을 원본과 같게 만드는 스크립트(실행하지 않고 편집기에 연다).</summary>
public class DataSyncScriptTests
{
    private static readonly DataComparePlan EmpPlan = new(new DbObjectRef("SCOTT", "EMP", "TABLE"), new DbObjectRef("DEV", "EMP_COPY", "TABLE"),
        [Col("EMPNO", RollbackValueKind.Number), Col("ENAME", RollbackValueKind.Text), Col("SAL", RollbackValueKind.Number)], [0]);

    private static DataCompareResult Result() => new(3, 3, 1,
        [new DiffRow(DiffKind.OnlyInSource, ["1", "O'BRIEN", "5000"], null, [])],
        [new DiffRow(DiffKind.OnlyInTarget, null, ["3", "SCOTT", null], [])],
        [new DiffRow(DiffKind.Changed, ["2", "BLAKE", "2850"], ["2", "BLAKE", "2900"], [2])]);

    private static readonly FakeRollbackDialect Dialect = new();

    [Fact]
    public void Merge_script_upserts_then_deletes_when_chosen()
    {
        var script = DataSyncScriptBuilder.Build(EmpPlan, Result(), Dialect, new DataSyncScriptOptions { Delete = true });

        Assert.Equal(3, script.Statements);
        var lines = script.Text.Split('\n');
        var delete = Array.FindIndex(lines, l => l.StartsWith("DELETE", StringComparison.Ordinal));
        var merge = Array.FindIndex(lines, l => l.StartsWith("MERGE", StringComparison.Ordinal));
        Assert.True(delete >= 0 && merge > delete, "DELETE 다음에 MERGE");
        Assert.Contains("DELETE FROM \"DEV\".\"EMP_COPY\" WHERE \"EMPNO\" = 3;", script.Text, StringComparison.Ordinal);
        Assert.Contains(
            "MERGE INTO \"DEV\".\"EMP_COPY\" t USING (SELECT 1 AS \"EMPNO\", 'O''BRIEN' AS \"ENAME\", 5000 AS \"SAL\" FROM DUAL) s ON (t.\"EMPNO\" = s.\"EMPNO\") "
            + "WHEN MATCHED THEN UPDATE SET t.\"ENAME\" = s.\"ENAME\", t.\"SAL\" = s.\"SAL\" "
            + "WHEN NOT MATCHED THEN INSERT (\"EMPNO\", \"ENAME\", \"SAL\") VALUES (s.\"EMPNO\", s.\"ENAME\", s.\"SAL\");",
            script.Text, StringComparison.Ordinal);
        Assert.Contains("SELECT 2 AS \"EMPNO\", 'BLAKE' AS \"ENAME\", 2850 AS \"SAL\"", script.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("COMMIT;", script.Text, StringComparison.Ordinal);
        Assert.StartsWith("--", script.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Plain_script_inserts_and_updates_only_changed_columns()
    {
        var script = DataSyncScriptBuilder.Build(EmpPlan, Result(), Dialect, new DataSyncScriptOptions { UseMerge = false });

        Assert.Equal(2, script.Statements);
        Assert.Contains("INSERT INTO \"DEV\".\"EMP_COPY\" (\"EMPNO\", \"ENAME\", \"SAL\") VALUES (1, 'O''BRIEN', 5000);", script.Text, StringComparison.Ordinal);
        Assert.Contains("UPDATE \"DEV\".\"EMP_COPY\" SET \"SAL\" = 2850 WHERE \"EMPNO\" = 2;", script.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("DELETE FROM", script.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Categories_can_be_left_out()
    {
        var script = DataSyncScriptBuilder.Build(EmpPlan, Result(), Dialect, new DataSyncScriptOptions { Insert = false, Update = false, Delete = true });
        Assert.Equal(1, script.Statements);
        Assert.DoesNotContain("MERGE", script.Text.Split('\n').Where(l => !l.StartsWith("--", StringComparison.Ordinal)), StringComparer.Ordinal);
    }

    [Fact]
    public void Rows_that_cannot_become_literals_are_written_as_comments_not_dropped()
    {
        var plan = EmpPlan with { Columns = [Col("EMPNO", RollbackValueKind.Number), Col("ENAME", RollbackValueKind.Text), Col("SAL", RollbackValueKind.Number)] };
        var tooLong = new string('x', 5000);
        var result = new DataCompareResult(1, 0, 0, [new DiffRow(DiffKind.OnlyInSource, ["7", tooLong, "1"], null, [])], [], []);

        var script = DataSyncScriptBuilder.Build(plan, result, Dialect, new DataSyncScriptOptions());

        Assert.Equal(0, script.Statements);
        Assert.Equal(1, script.Skipped);
        Assert.Contains("-- 건너뜀", script.Text, StringComparison.Ordinal);
        Assert.Contains("EMPNO=7", script.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Lob_columns_stay_out_and_lob_only_changes_are_noted()
    {
        var plan = EmpPlan with
        {
            Columns = [Col("EMPNO", RollbackValueKind.Number), Col("ENAME", RollbackValueKind.Text), Col("DOC", RollbackValueKind.Large, CompareMode.Lob, "CLOB")],
        };
        var lob = new LobDigest(3, "AB");
        var result = new DataCompareResult(2, 1, 0,
            [new DiffRow(DiffKind.OnlyInSource, ["1", "A", lob], null, [])], [],
            [new DiffRow(DiffKind.Changed, ["2", "B", lob], ["2", "B", new LobDigest(4, "CD")], [2])]);

        var script = DataSyncScriptBuilder.Build(plan, result, Dialect, new DataSyncScriptOptions { UseMerge = false });

        Assert.Contains("INSERT INTO \"DEV\".\"EMP_COPY\" (\"EMPNO\", \"ENAME\") VALUES (1, 'A');", script.Text, StringComparison.Ordinal);
        Assert.Contains("LOB", script.Text, StringComparison.Ordinal);
        Assert.Equal(1, script.Statements);
        Assert.Equal(1, script.Skipped);
    }

    [Fact]
    public void Too_many_statements_is_refused()
    {
        var e = Assert.Throws<DataCompareException>(() =>
            DataSyncScriptBuilder.Build(EmpPlan, Result(), Dialect, new DataSyncScriptOptions { Delete = true, StatementLimit = 2 }));
        Assert.Contains("2", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Binary_double_values_become_typed_literals()
    {
        var plan = EmpPlan with { Columns = [Col("EMPNO", RollbackValueKind.Number), Col("F", RollbackValueKind.BinaryDouble)] };
        var result = new DataCompareResult(1, 0, 0, [new DiffRow(DiffKind.OnlyInSource, ["1", double.PositiveInfinity], null, [])], [], []);
        var script = DataSyncScriptBuilder.Build(plan, result, Dialect, new DataSyncScriptOptions { UseMerge = false });
        Assert.Contains("VALUES (1, BINARY_DOUBLE_INFINITY);", script.Text, StringComparison.Ordinal);
    }
}
