using Oranda.Core.Metadata;
using Oranda.Core.Rollback;

namespace Oranda.Core.Transfer.Compare;

/// <summary>열 하나를 견주는 방법. <see cref="Value"/> = 고정 형식 글자로 읽은 값, <see cref="Lob"/> = CLOB·NCLOB·BLOB 값을 받아 길이와 SHA-256 만 남긴다.</summary>
public enum CompareMode
{
    Value,
    Lob,
}

/// <summary>
/// 견주는 열 하나. <paramref name="Source"/>·<paramref name="Target"/> 은 양쪽 사전의 형식(각 DBMS 방언의 <see cref="IRollbackDialect.KindOf"/>)이다:
/// 읽는 식은 그쪽 방언으로, 스크립트 리터럴은 대상 방언과 <paramref name="Target"/> 으로 만든다.
/// </summary>
public sealed record CompareColumn(string Name, RollbackColumn Source, RollbackColumn Target, CompareMode Mode);

/// <summary>
/// 비교 계획: 두 표, 견줄 열(원본 표의 열 순서), 키 열의 자리(<see cref="Columns"/> 안 0부터, 정렬 순서). <see cref="Notes"/> = 빼거나 주의할 열 안내.
/// </summary>
public sealed record DataComparePlan(DbObjectRef SourceTable, DbObjectRef TargetTable, IReadOnlyList<CompareColumn> Columns, IReadOnlyList<int> KeyIndexes)
{
    public IReadOnlyList<CompareMessage> Notes { get; init; } = [];

    /// <summary>키 열 이름(정렬 순서).</summary>
    public IReadOnlyList<string> KeyNames => [.. KeyIndexes.Select(i => Columns[i].Name)];

    /// <summary>LOB 열이 있는가(스크립트에 넣지 않는다).</summary>
    public bool HasLobColumns => Columns.Any(c => c.Mode == CompareMode.Lob);
}

/// <summary>비교 결과 행 갈래.</summary>
public enum DiffKind
{
    OnlyInSource,
    OnlyInTarget,
    Changed,
}

/// <summary>
/// 다른 행 하나. 값 배열은 <see cref="DataComparePlan.Columns"/> 순서의 견줄 값(<see cref="DataCompareValues.Prepare"/>: 대개 고정 형식 글자, 이진 부동소수는 double,
/// LOB 은 <see cref="LobDigest"/>). 한쪽에만 있으면 다른 쪽은 null. <paramref name="ChangedColumns"/> = 값이 다른 열 자리(바뀐 행만).
/// </summary>
public sealed record DiffRow(DiffKind Kind, object?[]? Source, object?[]? Target, IReadOnlyList<int> ChangedColumns);

/// <summary>LOB 값 대신 남기는 길이(CLOB·NCLOB 은 글자, BLOB 은 바이트)와 SHA-256(CLOB 은 UTF-8 바이트) 16진.</summary>
public sealed record LobDigest(long Length, string Sha256);

/// <summary>비교 결과. 같은 행은 세기만 하고 남기지 않는다.</summary>
public sealed record DataCompareResult(long SourceRows, long TargetRows, long Same, IReadOnlyList<DiffRow> OnlyInSource, IReadOnlyList<DiffRow> OnlyInTarget,
                                       IReadOnlyList<DiffRow> Changed);

/// <summary>비교 중 진행(읽은 행 수).</summary>
public sealed record DataCompareProgress(long SourceRows, long TargetRows);

/// <summary>비교 옵션. <see cref="RowCap"/> 은 한쪽에서 읽을 최대 행(넘으면 멈춘다).</summary>
public sealed record DataCompareOptions
{
    public const long DefaultRowCap = 1_000_000;

    public long RowCap { get; init; } = DefaultRowCap;

    /// <summary>원본 값 중 글자·double·byte[] 가 아닌 드라이버 값을 글자로 바꾼다(그 DBMS 의 <c>IBulkValueCodec.ToText</c>). null 이면 불변 문화권 글자.</summary>
    public Func<object?, string?>? SourceText { get; init; }

    public Func<object?, string?>? TargetText { get; init; }

    public IProgress<DataCompareProgress>? Progress { get; init; }

    /// <summary>진행을 알리는 간격(행).</summary>
    public int ProgressEvery { get; init; } = 5000;
}

/// <summary>
/// 사용자에게 보이는 안내 한 줄: 한국어 틀(<see cref="DataCompareText"/> 의 상수, <c>{0}</c>·<c>{1}</c>… 자리)과 채울 값. 화면은 틀을 번역한 뒤 채운다
/// (영어 화면: literals-en.json 에 틀이 있다). <see cref="Text"/> 는 한국어로 채운 글.
/// </summary>
public sealed record CompareMessage(string Template, IReadOnlyList<string> Args)
{
    public CompareMessage(string template, params string[] args)
        : this(template, (IReadOnlyList<string>)args)
    {
    }

    public string Text => Fill(Template, Args);

    public override string ToString() => Text;

    /// <summary>{0}·{1}… 자리를 차례로 채운다. 값 안의 중괄호는 다시 바꾸지 않는다(뒤 자리부터 채우지 않고 한 번에 훑는다).</summary>
    public static string Fill(string template, IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(args);
        var sb = new System.Text.StringBuilder(template.Length);
        for (var i = 0; i < template.Length; i++)
        {
            if (template[i] == '{')
            {
                var close = template.IndexOf('}', i + 1);
                if (close > i + 1 && int.TryParse(template.AsSpan(i + 1, close - i - 1), System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var n) && n < args.Count)
                {
                    sb.Append(args[n]);
                    i = close;
                    continue;
                }
            }

            sb.Append(template[i]);
        }

        return sb.ToString();
    }
}

/// <summary>비교를 계속할 수 없을 때(정렬 순서·키 겹침·행 한도·계획 오류). <see cref="Info"/> 는 화면이 번역해 보일 틀과 값.</summary>
public sealed class DataCompareException : Exception
{
    public DataCompareException()
    {
    }

    public DataCompareException(string message)
        : base(message)
    {
    }

    public DataCompareException(CompareMessage info)
        : base(info?.Text)
    {
        Info = info;
    }

    /// <summary>번역할 틀과 값. 글만으로 만든 예외면 null.</summary>
    public CompareMessage? Info { get; }

    public DataCompareException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
