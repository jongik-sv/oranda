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
            throw new DataCompareException(new CompareMessage(DataCompareText.NoKey));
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

/// <summary>
/// 엔진·계획·스크립트의 안내 틀(한국어, <c>{0}</c>… 자리). 화면은 틀과 값(<see cref="CompareMessage"/>)을 받아 틀을 번역한 뒤 채운다 —
/// 영어는 literals-en.json 에 같은 틀로 있다. 쪽 이름(<see cref="SourceSide"/>·<see cref="TargetSide"/>)도 값으로 넘겨 번역한다.
/// </summary>
public static class DataCompareText
{
    public const string SourceSide = "원본";

    public const string TargetSide = "대상";

    public const string NoKey = "비교 키 열이 없습니다.";

    public const string CapTemplate = "{0} 행이 비교 한도 {1}행을 넘어 멈췄습니다. WHERE 조건으로 범위를 좁히거나 행 한도를 늘리세요.";

    public const string ShortRowTemplate = "{0} 조회가 열 수보다 적은 값을 돌려줬습니다.";

    public const string DuplicateKeyTemplate = "{0}에서 키가 겹칩니다({1}). 비교 키는 행마다 달라야 합니다. 기본 키나 유일 키 열을 고르세요.";

    public const string OrderMismatchTemplate =
        "{0} 행이 키 정렬 순서대로 오지 않았습니다({1} 앞의 행이 더 큼). 언어 정렬(NLS_SORT)이나 문자셋 차이로 서버 정렬 순서가 다를 때 납니다. 숫자 키를 쓰거나 키 값이 ASCII 인 열을 고르세요.";

    public const string SourceOnlyColumns = "원본에만 있는 열(비교하지 않음): {0}";

    public const string TargetOnlyColumns = "대상에만 있는 열(비교하지 않음, 스크립트의 INSERT 에서 빠지므로 기본값이 들어감): {0}";

    public const string DifferentTypeColumns = "두 쪽 형식이 달라 비교하지 않는 열: {0}";

    public const string UnsupportedColumns = "비교할 수 없는 형식이라 뺀 열: {0}";

    public const string VirtualColumns = "가상 열(비교하지 않음): {0}";

    public const string LobColumns = "LOB 열은 길이와 SHA-256 으로 비교하고 동기화 스크립트에는 넣지 않습니다: {0}";

    public const string IdentityColumns = "대상의 ID(IDENTITY) 열: {0} — GENERATED ALWAYS 면 스크립트의 INSERT 가 실패합니다(ORA-32795).";

    public const string NullableKeyColumns = "키 열 {0} 에 NULL 이 들어갈 수 있습니다. 키 값이 NULL 인 행은 비교하지 않고 건수에도 넣지 않습니다.";

    public const string NoCommonColumns = "두 테이블에 이름과 형식이 같은 열이 없습니다.";

    public const string NoPrimaryKey = "두 테이블 모두 기본 키가 없습니다. 「비교 키 열」에 행마다 값이 다른 열(유일 키)을 쉼표로 적으세요.";

    public const string KeyNotCommon = "키 열 {0} 이(가) 두 테이블에 같은 형식으로 함께 있지 않습니다.";

    public const string KeyNotUsable = "키 열 {0} 은(는) LOB·이진 부동소수라 키로 쓸 수 없습니다.";

    public const string ScriptTooLarge = "스크립트 문장이 {0}개로 한도 {1}개를 넘습니다. WHERE 조건으로 범위를 나눠 비교하거나, 많은 행은 데이터 복사로 옮기세요.";

    /// <summary>표 칸의 LOB 값({0} = 길이, {1} = SHA-256 앞 12자).</summary>
    public const string LobDisplay = "길이 {0} · SHA-256 {1}…";

    public static CompareMessage Cap(string side, long cap) => new(CapTemplate, side, cap.ToString("N0", CultureInfo.InvariantCulture));

    public static CompareMessage ShortRow(string side) => new(ShortRowTemplate, side);

    public static CompareMessage DuplicateKey(string side, string key) => new(DuplicateKeyTemplate, side, key);

    public static CompareMessage OrderMismatch(string side, string key) => new(OrderMismatchTemplate, side, key);
}
