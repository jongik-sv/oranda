using System.Globalization;

namespace Oranda.Core.Transfer.Compare;

/// <summary>
/// 두 표의 행 흐름을 키 순서로 맞물려 견준다(merge join, idea §2.2 「데이터 비교·동기화」). 두 흐름은 서버가 키로 정렬해 보내야 한다
/// (<see cref="DataCompareQueries.Select"/>). 표 전체를 메모리에 올리지 않는다: 같은 행은 세기만 하고 다른 행만 남긴다.
/// <para>
/// 맞물림은 「서버 정렬 = 이 엔진의 키 순서(<see cref="DataCompareValues.CompareKey"/>)」일 때만 맞다. 그래서 각 흐름의 키가 앞 행보다 늘 커지는지 본다:
/// 작아지면 정렬 순서가 다른 것(언어 정렬·문자셋 차이)이고, 같으면 키가 겹친 것이다 — 둘 다 틀린 결과를 내는 대신 멈춘다.
/// </para>
/// </summary>
public static class DataCompareEngine
{
    public static async Task<DataCompareResult> CompareAsync(DataComparePlan plan, IAsyncEnumerable<object?[]> source, IAsyncEnumerable<object?[]> target,
                                                             DataCompareOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        if (plan.KeyIndexes.Count == 0)
        {
            throw new DataCompareException(DataCompareText.NoKey);
        }

        var onlySource = new List<DiffRow>();
        var onlyTarget = new List<DiffRow>();
        var changed = new List<DiffRow>();
        long same = 0;
        var src = new Side(plan, options.SourceText, options.RowCap, DataCompareText.SourceSide);
        var dst = new Side(plan, options.TargetText, options.RowCap, DataCompareText.TargetSide);
        var every = Math.Max(1, options.ProgressEvery);
        long nextReport = every;

        await using var se = source.GetAsyncEnumerator(ct);
        await using var te = target.GetAsyncEnumerator(ct);
        var s = await src.NextAsync(se, ct).ConfigureAwait(false);
        var t = await dst.NextAsync(te, ct).ConfigureAwait(false);
        while (s is not null || t is not null)
        {
            ct.ThrowIfCancellationRequested();
            var order = s is null ? 1 : t is null ? -1 : CompareKeys(plan, s, t);
            if (order < 0)
            {
                onlySource.Add(new DiffRow(DiffKind.OnlyInSource, s, null, []));
                s = await src.NextAsync(se, ct).ConfigureAwait(false);
            }
            else if (order > 0)
            {
                onlyTarget.Add(new DiffRow(DiffKind.OnlyInTarget, null, t, []));
                t = await dst.NextAsync(te, ct).ConfigureAwait(false);
            }
            else
            {
                var diff = new List<int>();
                for (var i = 0; i < plan.Columns.Count; i++)
                {
                    if (!DataCompareValues.AreEqual(plan.Columns[i], s![i], t![i]))
                    {
                        diff.Add(i);
                    }
                }

                if (diff.Count == 0)
                {
                    same++;
                }
                else
                {
                    changed.Add(new DiffRow(DiffKind.Changed, s, t, diff));
                }

                s = await src.NextAsync(se, ct).ConfigureAwait(false);
                t = await dst.NextAsync(te, ct).ConfigureAwait(false);
            }

            if (src.Count + dst.Count >= nextReport)
            {
                nextReport = src.Count + dst.Count + every;
                options.Progress?.Report(new DataCompareProgress(src.Count, dst.Count));
            }
        }

        options.Progress?.Report(new DataCompareProgress(src.Count, dst.Count));
        return new DataCompareResult(src.Count, dst.Count, same, onlySource, onlyTarget, changed);
    }

    private static int CompareKeys(DataComparePlan plan, object?[] a, object?[] b)
    {
        foreach (var k in plan.KeyIndexes)
        {
            var c = DataCompareValues.CompareKey(plan.Columns[k], a[k], b[k]);
            if (c != 0)
            {
                return c;
            }
        }

        return 0;
    }

    /// <summary>한쪽 흐름: 값 다듬기·행 수·한도·순서 검사.</summary>
    private sealed class Side(DataComparePlan plan, Func<object?, string?>? toText, long cap, string name)
    {
        private object?[]? _previous;

        public long Count { get; private set; }

        public async ValueTask<object?[]?> NextAsync(IAsyncEnumerator<object?[]> e, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!await e.MoveNextAsync().ConfigureAwait(false))
            {
                return null;
            }

            Count++;
            if (Count > cap)
            {
                throw new DataCompareException(DataCompareText.Cap(name, cap));
            }

            var raw = e.Current;
            if (raw.Length < plan.Columns.Count)
            {
                throw new DataCompareException(DataCompareText.ShortRow(name));
            }

            var row = new object?[plan.Columns.Count];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = DataCompareValues.Prepare(plan.Columns[i], raw[i], toText);
            }

            if (_previous is { } prev)
            {
                var c = CompareKeys(plan, prev, row);
                if (c >= 0)
                {
                    var key = string.Join(", ", plan.KeyIndexes.Select(k => plan.Columns[k].Name + "=" + DataCompareValues.Display(plan.Columns[k], row[k])));
                    throw new DataCompareException(c == 0 ? DataCompareText.DuplicateKey(name, key) : DataCompareText.OrderMismatch(name, key));
                }
            }

            _previous = row;
            return row;
        }
    }
}

/// <summary>엔진·계획·스크립트의 안내 글(화면이 그대로 보인다).</summary>
public static class DataCompareText
{
    public const string SourceSide = "원본";

    public const string TargetSide = "대상";

    public const string NoKey = "비교 키 열이 없습니다.";

    public static string Cap(string side, long cap) =>
        $"{side} 행이 비교 한도 {cap.ToString("N0", CultureInfo.InvariantCulture)}행을 넘어 멈췄습니다. WHERE 조건으로 범위를 좁히거나 행 한도를 늘리세요.";

    public static string ShortRow(string side) => $"{side} 조회가 열 수보다 적은 값을 돌려줬습니다.";

    public static string DuplicateKey(string side, string key) =>
        $"{side}에서 키가 겹칩니다({key}). 비교 키는 행마다 달라야 합니다. 기본 키나 유일 키 열을 고르세요.";

    public static string OrderMismatch(string side, string key) =>
        $"{side} 행이 키 정렬 순서대로 오지 않았습니다({key} 앞의 행이 더 큼). 언어 정렬(NLS_SORT)이나 문자셋 차이로 서버 정렬 순서가 다를 때 납니다. "
        + "숫자 키를 쓰거나 키 값이 ASCII 인 열을 고르세요.";
}
