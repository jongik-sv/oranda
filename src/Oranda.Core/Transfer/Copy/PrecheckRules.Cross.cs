using Oranda.Core.Connection;
using Oranda.Core.Metadata;
using Oranda.Core.Transfer.Copy.CrossDbms;

namespace Oranda.Core.Transfer.Copy;

/// <summary>
/// 사전 점검의 교차 복사(원본·대상 DBMS 가 다름) 안내: BLOB·문자 바이트 한도·CHAR 채움·문자 집합, 뺀 열과 달라지는 것의 글.
/// </summary>
public static partial class PrecheckRules
{
    // ---- 교차 복사 안내 ----

    /// <summary>
    /// 교차 복사로 Tibero 에 넣는 표의 BLOB 안내(<see cref="CopyCheckCodes.BlobEmptyToNull"/>, 통과 항목): 길이 0 인 BLOB 값은 Tibero 에서 NULL 이 된다.
    /// 복사 열(<paramref name="columns"/>) 가운데 BLOB 으로 옮기는 열이 없거나 교차가 아니거나 대상이 Tibero 가 아니면 null.
    /// </summary>
    public static CheckItem? CrossBlobNote(Dbms sourceDbms, Dbms targetDbms, TableInfo source, IReadOnlyList<string> columns, string table)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(columns);
        if (sourceDbms == targetDbms || targetDbms != Dbms.Tibero)
        {
            return null;
        }

        var blobs = source.Columns
            .Where(c => columns.Contains(c.Name, StringComparer.Ordinal) && CrossTypeMap.Map(sourceDbms, targetDbms, c).BindType == "BLOB")
            .Select(c => c.Name)
            .ToList();
        return blobs.Count == 0
            ? null
            : new CheckItem(table, CopyCheckCodes.BlobEmptyToNull, CheckLevel.Pass,
                $"{table}: BLOB 열 {string.Join(", ", blobs)} — 길이가 0 인 BLOB 값은 Tibero 에서 NULL 이 됩니다.");
    }

    /// <summary>글자당 최대 바이트(UTF-8 기준). 서버 문자셋을 읽지 않으므로 늘 이 값으로 어림한다(보수적으로 큰 쪽).</summary>
    internal const int MaxBytesPerChar = 4;

    /// <summary>Oracle CHAR 의 바이트 한도(CHAR 단위로 만들어도 넘지 못한다).</summary>
    internal const int OracleCharMaxBytes = 2000;

    /// <summary>
    /// 교차 복사로 Oracle 에 넣을 때, 문자 단위(CHAR) 길이 열이 대상의 바이트 한도를 넘을 수 있다는 확인 항목(<see cref="CopyCheckCodes.CrossStringBytes"/>, 표마다 하나).
    /// 대상 VARCHAR2 는 CHAR 단위로 만들어도 4000바이트를 넘지 못한다(MAX_STRING_SIZE 를 읽지 않고 STANDARD 로 본다): 복사 열(<paramref name="columns"/>) 가운데
    /// 원본·대상이 모두 VARCHAR2(한도 4000)·CHAR(한도 <see cref="OracleCharMaxBytes"/>) 이고 (둘 중 짧은 길이 × <see cref="MaxBytesPerChar"/>) &gt; 한도인 열이 있으면 낸다. 넘는 값은 그 행이 실패한다(ORA-12899).
    /// 표를 새로 만드는 경우(대상 열 = 원본 열)와 기존 대상 표 둘 다 본다. 교차가 아니거나 대상이 Oracle 이 아니면 null.
    /// </summary>
    public static CheckItem? CrossStringByteLimitNote(Dbms sourceDbms, Dbms targetDbms, TableInfo source, TableInfo target, IReadOnlyList<string> columns, string table)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(columns);
        if (sourceDbms == targetDbms || targetDbms != Dbms.Oracle)
        {
            return null;
        }

        var targetColumns = target.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var over = source.Columns
            .Where(c => !c.IsVirtual
                        && columns.Contains(c.Name, StringComparer.Ordinal)
                        && ByteLimit(CrossTypeMap.Normalize(c.DataType)) is { } limit
                        && CrossTypeMap.Map(sourceDbms, targetDbms, c).BindType == CrossTypeMap.Normalize(c.DataType)
                        && c.Length is { } length
                        && targetColumns.TryGetValue(c.Name, out var t)
                        && CrossTypeMap.Normalize(t.DataType) == CrossTypeMap.Normalize(c.DataType)
                        && (long)Math.Min(length, t.Length ?? length) * MaxBytesPerChar > limit)
            .Select(c => c.Name)
            .ToList();
        return over.Count == 0
            ? null
            : new CheckItem(table, CopyCheckCodes.CrossStringBytes, CheckLevel.Confirm,
                $"{table}: 원본 문자 단위 열 {string.Join(", ", over)} 이(가) 대상 Oracle 바이트 한도(VARCHAR2 {CrossTypeMap.OracleVarcharMaxLength}바이트·CHAR {OracleCharMaxBytes}바이트)를 넘을 수 있습니다"
                + $"(글자당 최대 {MaxBytesPerChar}바이트로 계산, 대상 MAX_STRING_SIZE 는 STANDARD 로 봄). 넘는 값은 그 행이 실패합니다(ORA-12899).");

        // Oracle 의 바이트 한도: VARCHAR2 4000(STANDARD), CHAR 2000. 그 밖의 형식은 보지 않는다.
        static int? ByteLimit(string type) => type switch
        {
            "VARCHAR2" => CrossTypeMap.OracleVarcharMaxLength,
            "CHAR" => OracleCharMaxBytes,
            _ => null,
        };
    }

    /// <summary>
    /// 교차 복사로 Oracle CHAR 열을 Tibero 에 넣을 때의 안내(<see cref="CopyCheckCodes.CharPadDiffers"/>, 통과 항목, 표마다 하나).
    /// Oracle 은 CHAR 를 바이트로 채우고 Tibero CHAR(n CHAR) 는 글자 수로 채워, 여러 바이트 글자가 든 값은 뒤 공백 수가 달라진다.
    /// 복사 열(<paramref name="columns"/>) 가운데 원본·대상이 모두 CHAR 인 열이 있을 때만 낸다. 교차가 아니거나 방향이 Oracle → Tibero 가 아니면 null.
    /// 대상 열이 바이트 단위로 남는 큰 CHAR(<see cref="CrossTableMap.TiberoByteKeptColumns"/>, TR1 위험 2: 예 Oracle <c>CHAR(2000 CHAR)</c> → Tibero <c>CHAR(2000 BYTE)</c>)는
    /// Tibero 도 바이트로 채워 공백 수가 같으므로 뺀다(TR1b, win144 W2 에서 값 같음 확인).
    /// </summary>
    public static CheckItem? CrossCharPadNote(Dbms sourceDbms, Dbms targetDbms, TableInfo source, TableInfo target, IReadOnlyList<string> columns, string table)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(columns);
        if (sourceDbms != Dbms.Oracle || targetDbms != Dbms.Tibero)
        {
            return null;
        }

        var targetColumns = target.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var byteKept = CrossTableMap.TiberoByteKeptColumns(targetDbms, target).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var chars = source.Columns
            .Where(c => !c.IsVirtual
                        && columns.Contains(c.Name, StringComparer.Ordinal)
                        && CrossTypeMap.Normalize(c.DataType) == "CHAR"
                        && targetColumns.TryGetValue(c.Name, out var t)
                        && CrossTypeMap.Normalize(t.DataType) == "CHAR"
                        && !byteKept.Contains(c.Name))
            .Select(c => c.Name)
            .ToList();
        return chars.Count == 0
            ? null
            : new CheckItem(table, CopyCheckCodes.CharPadDiffers, CheckLevel.Pass,
                $"{table}: CHAR(n CHAR) 열 {string.Join(", ", chars)} 은(는) Tibero 에서 글자 수로 공백을 채워 뒤 공백 수가 달라질 수 있습니다.");
    }

    /// <summary>
    /// 교차 복사로 Tibero 에 넣을 때의 문자셋 안내(<see cref="CopyCheckCodes.CrossCharset"/>, 확인 항목, 작업 전체에 하나).
    /// 문자 열(CHAR·VARCHAR2·CLOB·LONG)을 하나라도 복사할 때만 낸다. 대상 문자셋을 조회하지 않고 늘 같은 글을 낸다.
    /// </summary>
    public static CheckItem? CrossCharsetNote(Dbms sourceDbms, Dbms targetDbms, IEnumerable<CopyTablePlan> plans)
    {
        ArgumentNullException.ThrowIfNull(plans);
        if (sourceDbms == targetDbms || targetDbms != Dbms.Tibero)
        {
            return null;
        }

        var hasText = plans.Any(p => p.Source.Columns.Any(c => p.Columns.Contains(c.Name, StringComparer.Ordinal)
                                                              && CrossTypeMap.Normalize(c.DataType) is "VARCHAR2" or "CHAR" or "CLOB" or "LONG"));
        return hasText
            ? new CheckItem(null, CopyCheckCodes.CrossCharset, CheckLevel.Confirm,
                "문자 열을 Tibero 로 옮깁니다. 대상 문자셋 밖 글자는 실패하거나 바뀔 수 있습니다. 대상 DB 의 문자셋이 원본보다 좁은지 확인하세요.")
            : null;
    }

    internal static string DropReasonText(CrossDropReason reason) => reason switch
    {
        CrossDropReason.LongSource => "LONG·LONG RAW 는 대량 읽기를 지원하지 않음",
        CrossDropReason.RowId => "ROWID 는 다른 DB 에서 뜻이 없음",
        CrossDropReason.LocalTimeZone => "TIMESTAMP WITH LOCAL TIME ZONE 은 옮기지 않음",
        _ => "대량 읽기를 지원하지 않는 형식",
    };

    internal static string NoteText(CrossNote note) => note switch
    {
        CrossNote.BinaryAsNumber => "NUMBER 로 옮김, NaN·무한대 값은 그 행이 실패함",
        CrossNote.TimeZoneRegionToOffset => "시간대 지역 이름은 그 시각의 UTC 오프셋으로 바뀜",
        CrossNote.RawToBlob => "2000바이트가 넘는 RAW 는 BLOB 으로 옮김",
        CrossNote.LongStringToClob => "4000바이트가 넘는 VARCHAR2 는 CLOB 으로 옮김",
        CrossNote.LongNationalStringToNClob => "대상 한도를 넘는 NVARCHAR2·NCHAR 는 NCLOB 으로 옮김",
        CrossNote.LongToClob => "CLOB 으로 옮김",
        CrossNote.LongRawToBlob => "BLOB 으로 옮김",
        CrossNote.IdentityToPlain => "IDENTITY 가 일반 열이 됨",
        _ => "형식을 바꿔 옮김",
    };
}
