using Oranda.Core.Metadata;
using Oranda.Core.Rollback;
using Oranda.Core.Transfer.Compare;

namespace Oranda.Core.Tests.Transfer.Compare;

/// <summary>데이터 비교 엔진: 키 순서로 정렬된 두 흐름을 맞물려 같음·원본에만·대상에만·바뀜으로 나눈다(idea §2.2).</summary>
public class DataCompareEngineTests
{
    internal static CompareColumn Col(string name, RollbackValueKind kind, CompareMode mode = CompareMode.Value, string type = "X")
        => new(name, new RollbackColumn(name, type, kind), new RollbackColumn(name, type, kind), mode);

    internal static DataComparePlan Plan(params CompareColumn[] columns)
        => new(new DbObjectRef("SCOTT", "EMP", "TABLE"), new DbObjectRef("SCOTT", "EMP", "TABLE"), columns, [0]);

    internal static async IAsyncEnumerable<object?[]> Rows(params object?[][] rows)
    {
        foreach (var row in rows)
        {
            await Task.Yield();
            yield return row;
        }
    }

    private static readonly DataComparePlan EmpPlan = Plan(Col("EMPNO", RollbackValueKind.Number), Col("ENAME", RollbackValueKind.Text),
        Col("SAL", RollbackValueKind.Number));

    [Fact]
    public async Task Classifies_rows_by_key()
    {
        var result = await DataCompareEngine.CompareAsync(EmpPlan,
            Rows(["1", "KING", "5000"], ["2", "BLAKE", "2850"], ["4", "FORD", "3000"]),
            Rows(["2", "BLAKE", "2900"], ["3", "SCOTT", "3000"], ["4", "FORD", "3000"]),
            new DataCompareOptions(), CancellationToken.None);

        Assert.Equal(1, result.Same);
        Assert.Equal(3, result.SourceRows);
        Assert.Equal(3, result.TargetRows);
        var onlySource = Assert.Single(result.OnlyInSource);
        Assert.Equal("KING", onlySource.Source![1]);
        Assert.Null(onlySource.Target);
        var onlyTarget = Assert.Single(result.OnlyInTarget);
        Assert.Equal("SCOTT", onlyTarget.Target![1]);
        var changed = Assert.Single(result.Changed);
        Assert.Equal([2], changed.ChangedColumns);
        Assert.Equal("2850", changed.Source![2]);
        Assert.Equal("2900", changed.Target![2]);
    }

    [Fact]
    public async Task Numbers_compare_by_value_not_text()
    {
        // Oracle TM9 는 0.5 를 ".5" 로, 다른 DBMS 는 "0.5" 로 낼 수 있다. 끝 0 도 값이 같다.
        var result = await DataCompareEngine.CompareAsync(EmpPlan,
            Rows(["1", "A", ".5"], ["10", "B", "-.25"]),
            Rows(["1.0", "A", "0.50"], ["1E+1", "B", "-0.25"]),
            new DataCompareOptions(), CancellationToken.None);

        Assert.Equal(2, result.Same);
        Assert.Empty(result.Changed);
    }

    [Fact]
    public async Task Number_keys_order_numerically()
    {
        var result = await DataCompareEngine.CompareAsync(EmpPlan,
            Rows(["2", "A", "1"], ["10", "B", "1"], ["100", "C", "1"]),
            Rows(["2", "A", "1"], ["10", "B", "1"], ["100", "C", "1"]),
            new DataCompareOptions(), CancellationToken.None);

        Assert.Equal(3, result.Same);
    }

    [Fact]
    public async Task Text_keys_use_code_point_order_and_reject_out_of_order_rows()
    {
        var plan = Plan(Col("CODE", RollbackValueKind.Text), Col("V", RollbackValueKind.Text));
        var ok = await DataCompareEngine.CompareAsync(plan, Rows(["A", "1"], ["a", "1"], ["가", "1"]), Rows(["A", "1"], ["a", "1"], ["가", "1"]),
            new DataCompareOptions(), CancellationToken.None);
        Assert.Equal(3, ok.Same);

        // 언어 정렬(NLS_SORT=KOREAN_M 등)로 온 순서: a 가 B 앞 — 이진 순서가 아니다.
        var e = await Assert.ThrowsAsync<DataCompareException>(() => DataCompareEngine.CompareAsync(plan,
            Rows(["a", "1"], ["B", "1"]), Rows(["a", "1"], ["B", "1"]), new DataCompareOptions(), CancellationToken.None));
        Assert.Contains("정렬 순서", e.Message, StringComparison.Ordinal);
        Assert.Contains("원본", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Duplicate_keys_are_rejected()
    {
        var e = await Assert.ThrowsAsync<DataCompareException>(() => DataCompareEngine.CompareAsync(EmpPlan,
            Rows(["1", "A", "1"]), Rows(["1", "A", "1"], ["1", "B", "1"]), new DataCompareOptions(), CancellationToken.None));
        Assert.Contains("키가 겹", e.Message, StringComparison.Ordinal);
        Assert.Contains("대상", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Row_cap_stops_with_a_clear_message()
    {
        var e = await Assert.ThrowsAsync<DataCompareException>(() => DataCompareEngine.CompareAsync(EmpPlan,
            Rows(["1", "A", "1"], ["2", "B", "1"], ["3", "C", "1"]), Rows(["1", "A", "1"]),
            new DataCompareOptions { RowCap = 2 }, CancellationToken.None));
        Assert.Contains("2", e.Message, StringComparison.Ordinal);
        Assert.Contains("WHERE", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancellation_stops_the_merge()
    {
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(_ => cts.Cancel());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DataCompareEngine.CompareAsync(EmpPlan,
            Rows([.. Enumerable.Range(1, 5000).Select(i => new object?[] { i.ToString(System.Globalization.CultureInfo.InvariantCulture), "A", "1" })]),
            Rows([.. Enumerable.Range(1, 5000).Select(i => new object?[] { i.ToString(System.Globalization.CultureInfo.InvariantCulture), "A", "1" })]),
            new DataCompareOptions { Progress = progress, ProgressEvery = 100 }, cts.Token));
    }

    [Fact]
    public async Task Nulls_are_equal_only_to_nulls()
    {
        var result = await DataCompareEngine.CompareAsync(EmpPlan,
            Rows(["1", null, "1"], ["2", null, null]), Rows(["1", null, "1"], ["2", "X", null]),
            new DataCompareOptions(), CancellationToken.None);

        Assert.Equal(1, result.Same);
        Assert.Equal([1], Assert.Single(result.Changed).ChangedColumns);
    }

    [Fact]
    public async Task Dates_ignore_the_sign_space_and_binary_floats_compare_by_value()
    {
        var plan = Plan(Col("ID", RollbackValueKind.Number), Col("D", RollbackValueKind.Date), Col("F", RollbackValueKind.BinaryDouble));
        var result = await DataCompareEngine.CompareAsync(plan,
            Rows(["1", " 2026-11-12 14:05:10", 1.5d], ["2", " 2026-01-01 00:00:00", double.PositiveInfinity]),
            Rows(["1", "2026-11-12 14:05:10", "1.5E+000"], ["2", " 2026-01-01 00:00:00", "Inf"]),
            new DataCompareOptions(), CancellationToken.None);

        Assert.Equal(2, result.Same);
    }

    [Fact]
    public async Task Lobs_compare_by_length_and_hash_without_keeping_the_value()
    {
        var plan = Plan(Col("ID", RollbackValueKind.Number), Col("DOC", RollbackValueKind.Large, CompareMode.Lob, "CLOB"),
            Col("BIN", RollbackValueKind.Large, CompareMode.Lob, "BLOB"));
        var big = new string('x', 100_000);
        var result = await DataCompareEngine.CompareAsync(plan,
            Rows(["1", big, new byte[] { 1, 2, 3 }], ["2", "same", null]),
            Rows(["1", big + "y", new byte[] { 1, 2, 3 }], ["2", "same", null]),
            new DataCompareOptions(), CancellationToken.None);

        Assert.Equal(1, result.Same);
        var changed = Assert.Single(result.Changed);
        Assert.Equal([1], changed.ChangedColumns);
        var digest = Assert.IsType<LobDigest>(changed.Source![1]);
        Assert.Equal(100_000, digest.Length);
        Assert.Equal("길이 100000", DataCompareValues.Display(plan.Columns[1], digest)[..9]);
    }

    [Fact]
    public async Task Progress_reports_rows_read_on_each_side()
    {
        var seen = new List<DataCompareProgress>();
        var progress = new SyncProgress(seen.Add);
        await DataCompareEngine.CompareAsync(EmpPlan,
            Rows([.. Enumerable.Range(1, 250).Select(i => new object?[] { i.ToString(System.Globalization.CultureInfo.InvariantCulture), "A", "1" })]),
            Rows(["1", "A", "1"]), new DataCompareOptions { Progress = progress, ProgressEvery = 100 }, CancellationToken.None);

        Assert.NotEmpty(seen);
        Assert.Equal(250, seen[^1].SourceRows);
        Assert.Equal(1, seen[^1].TargetRows);
    }

    internal sealed class SyncProgress(Action<DataCompareProgress> onReport) : IProgress<DataCompareProgress>
    {
        public void Report(DataCompareProgress value) => onReport(value);
    }
}
