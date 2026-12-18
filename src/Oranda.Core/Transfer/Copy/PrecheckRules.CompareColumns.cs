using System.Globalization;
using Oranda.Core.Connection;
using Oranda.Core.Metadata;
using Oranda.Core.Transfer.Copy.CrossDbms;

namespace Oranda.Core.Transfer.Copy;

/// <summary>
/// 사전 점검의 열 비교(설계 7장): 원본과 대상의 열 차이(지원하지 않는 형식, 교차 복사에서 빠지거나 바뀌는 열, 대상이 더 좁은 형식).
/// </summary>
public static partial class PrecheckRules
{
    // ---- 열 비교(설계 7장) ----

    /// <summary>원본과 대상의 열 차이. 항목의 <see cref="CheckItem.Table"/> 은 <paramref name="key"/>(규칙 키, 없으면 <c>rule.Table</c>)다. 코덱 하나로 양쪽 형식을 본다(같은 DBMS).</summary>
    public static IReadOnlyList<CheckItem> CompareColumns(IBulkValueCodec codec, TableInfo source, TableInfo target, TableRule rule, string? key = null)
        => CompareColumns(codec, codec, source, target, rule, key);

    /// <summary>
    /// <see cref="CompareColumns(IBulkValueCodec, TableInfo, TableInfo, TableRule, string?)"/> 와 같되 원본 열 형식은 <paramref name="sourceCodec"/>,
    /// 대상 열 형식은 <paramref name="targetCodec"/> 으로 본다(xdb-copy XC2).
    /// </summary>
    public static IReadOnlyList<CheckItem> CompareColumns(IBulkValueCodec sourceCodec, IBulkValueCodec targetCodec, TableInfo source, TableInfo target, TableRule rule,
                                                          string? key = null)
        => CompareColumnsCore(sourceCodec, targetCodec, source, target, rule, key, null, false);

    /// <summary>
    /// 교차 복사(<paramref name="sourceDbms"/> ≠ <paramref name="targetDbms"/>)의 열 차이. 같은 DBMS 면 위 함수와 같다.
    /// 교차에서는 대상으로 옮길 형식이 없거나 읽을 수 없는 열이 오류(<c>UnsupportedType</c>)가 아니라 <see cref="CopyCheckCodes.ColumnDropped"/> 확인 항목이고(그 열은 복사 열에서 빠진다,
    /// <see cref="SelectColumns(IBulkValueCodec, IBulkValueCodec, TableInfo, TableInfo, TableRule, Dbms, Dbms, bool)"/>),
    /// 형식을 바꿔 옮기는 열은 표마다 <see cref="CopyCheckCodes.TypeConverted"/> 한 항목으로 알린다.
    /// 빠지는 열이 대상에서 NOT NULL 이고 기본값이 없으면 <c>TargetRequiredColumnMissing</c> 오류는 그대로다(대상 구조가 원본에서 만들어지면(<paramref name="targetFromSource"/>) 그 열도 만들지 않으므로 아니다).
    /// </summary>
    public static IReadOnlyList<CheckItem> CompareColumns(IBulkValueCodec sourceCodec, IBulkValueCodec targetCodec, TableInfo source, TableInfo target, TableRule rule,
                                                          string? key, Dbms sourceDbms, Dbms targetDbms, bool targetFromSource = false)
        => CompareColumnsCore(sourceCodec, targetCodec, source, target, rule, key, sourceDbms == targetDbms ? null : (sourceDbms, targetDbms), targetFromSource);

    private static List<CheckItem> CompareColumnsCore(IBulkValueCodec sourceCodec, IBulkValueCodec targetCodec, TableInfo source, TableInfo target, TableRule rule,
                                                      string? key, (Dbms Source, Dbms Target)? cross, bool targetFromSource)
    {
        ArgumentNullException.ThrowIfNull(sourceCodec);
        ArgumentNullException.ThrowIfNull(targetCodec);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(rule);
        var table = key ?? rule.Table;
        var items = new List<CheckItem>();
        var skip = rule.SkipColumns.ToHashSet(StringComparer.Ordinal);
        var targetColumns = target.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var dropped = new HashSet<string>(StringComparer.Ordinal);
        var converted = new List<(string Column, string DataType, CrossColumnMapping Map)>();

        foreach (var s in source.Columns)
        {
            // 가상 열은 넣지 않고 조용히 건너뛴다. 사용자가 건너뛰기로 한 열도 같다.
            if (s.IsVirtual || skip.Contains(s.Name))
            {
                continue;
            }

            if (!targetColumns.TryGetValue(s.Name, out var t))
            {
                items.Add(new CheckItem(table, "ColumnNotInTarget", CheckLevel.Confirm,
                    $"{table}.{s.Name}: 대상에 없는 열이라 건너뜁니다.") { Column = s.Name });
                continue;
            }

            if (t.IsVirtual)
            {
                continue;
            }

            CrossColumnMapping? map = null;
            if (cross is { } pair)
            {
                map = CrossTypeMap.Map(pair.Source, pair.Target, s);
                if (CrossTableMap.IsDropped(map, s, sourceCodec))
                {
                    dropped.Add(s.Name);
                    items.Add(new CheckItem(table, CopyCheckCodes.ColumnDropped, CheckLevel.Confirm,
                        $"{table}.{s.Name}: {s.DataType} 열은 {pair.Target} 로 옮길 수 없어 복사에서 뺍니다({DropReasonText(map.DropReason)}).") { Column = s.Name });
                    continue;
                }
            }

            // 교차: 값은 옮긴 형식(BindType, D3)으로 묶으므로 대상 코덱이 그 형식을 쓸 수 있어야 한다(대상 열 형식은 NarrowerType 비교에만 쓴다).
            var writeType = map is null ? t.DataType : map.BindType!;

            // 교차: 원본 쪽은 위에서 읽을 수 있는 형식만 남겼다(읽기 지원 = IsReadable). 같은 DBMS: 원본 형식도 지원 형식이어야 한다.
            var sourceOk = map is not null || sourceCodec.IsSupported(s.DataType);
            // 교차 쓰기 판정은 IsCrossWritable(기본 = IsSupported, Tibero 는 TIMESTAMP WITH TIME ZONE 도 — XC5 실측). 같은 DBMS 는 IsSupported 그대로.
            var targetOk = map is null ? targetCodec.IsSupported(writeType) : targetCodec.IsCrossWritable(writeType);
            if (!sourceOk || !targetOk)
            {
                var unsupported = sourceOk ? writeType : s.DataType;
                items.Add(new CheckItem(table, "UnsupportedType", CheckLevel.Error,
                    $"{table}.{s.Name}: 복사가 지원하지 않는 형식({unsupported})입니다. 이 열을 건너뛰거나 규칙에서 빼세요.")
                {
                    Column = s.Name,
                    Choices = [CheckChoice.SkipColumn],
                });
                continue;
            }

            if (t.IsIdentity)
            {
                items.Add(new CheckItem(table, "IdentityAlways", CheckLevel.Error,
                    $"{table}.{s.Name}: 대상 열이 GENERATED ALWAYS AS IDENTITY 라 값을 넣을 수 없습니다.") { Column = s.Name });
                continue;
            }

            // DDL 에만 해당하는 변환(IDENTITY → 일반 열, RAW → BLOB, 긴 문자열 → CLOB …)은 대상 표를 원본에서 만들 때만 뜻이 있다(있는 대상 표는 이미 그 구조다).
            // 값에 닿는 변환(BINARY_* → NUMBER, 시간대 지역 → 오프셋)은 늘 알린다.
            if (map is { Kind: CrossMapKind.Converted } && (map.Note is CrossNote.BinaryAsNumber or CrossNote.TimeZoneRegionToOffset || targetFromSource))
            {
                converted.Add((s.Name, s.DataType, map));
            }

            if (NarrowerReason(s, t, map is not null) is { } reason)
            {
                items.Add(new CheckItem(table, "NarrowerType", CheckLevel.Confirm, $"{table}.{s.Name}: {reason}") { Column = s.Name });
            }
        }

        if (cross is { } dropping && dropped.Count > 0)
        {
            items.AddRange(DroppedKeyAndFilterItems(table, dropping.Target, source, target, rule, dropped));
        }

        if (converted.Count > 0 && cross is { } converting)
        {
            var valueLevel = converted.Any(c => c.Map.Note is CrossNote.BinaryAsNumber or CrossNote.TimeZoneRegionToOffset);
            items.Add(new CheckItem(table, CopyCheckCodes.TypeConverted, valueLevel ? CheckLevel.Confirm : CheckLevel.Pass,
                $"{table}: {converting.Target} 로 옮기며 형식을 바꾸는 열 — "
                + string.Join(", ", converted.Select(c => $"{c.Column}({c.DataType}: {NoteText(c.Map.Note)})")) + "."));
        }

        // 대상에만 있는 열 중 값이 꼭 필요한 열. 원본에서 읽지 못하는 열(가상·건너뜀)도 같다.
        foreach (var t in target.Columns)
        {
            if (t.IsVirtual || t.IsIdentity || t.IsNullable || !string.IsNullOrWhiteSpace(t.DefaultValue))
            {
                continue;
            }

            // 교차: 옮길 수 없어 뺀 열은 값을 가져올 수 없다. 단 대상 구조를 원본에서 만들면 그 열은 만들지 않으므로 필요한 열이 아니다.
            if (targetFromSource && dropped.Contains(t.Name))
            {
                continue;
            }

            var read = !dropped.Contains(t.Name)
                       && source.Columns.Any(s => string.Equals(s.Name, t.Name, StringComparison.Ordinal) && !s.IsVirtual && !skip.Contains(s.Name));
            if (!read)
            {
                items.Add(new CheckItem(table, "TargetRequiredColumnMissing", CheckLevel.Error,
                    $"{table}.{t.Name}: 대상에서 NOT NULL 이고 기본값이 없는데 원본에서 값을 가져올 수 없습니다.") { Column = t.Name });
            }
        }

        return items;
    }

    // 키(원본·대상 PK)·기간 조건·부모 키 연결 열이 복사에서 빠지면 오류(KeyColumnDropped): 키가 없어져 행을 구별할 수 없고,
    // 조건 열은 SELECT·DELETE 가 걸러내는데 넣는 행에는 NULL 이 들어가 다시 실행할 때 행이 겹친다. 열마다 한 항목.
    private static List<CheckItem> DroppedKeyAndFilterItems(string table, Dbms targetDbms, TableInfo source, TableInfo target, TableRule rule, HashSet<string> dropped)
    {
        var keyColumns = new HashSet<string>(StringComparer.Ordinal);
        foreach (var info in new[] { source, target })
        {
            if (info.Constraints.FirstOrDefault(c => c.Kind == ConstraintKind.PrimaryKey) is { } pk)
            {
                keyColumns.UnionWith(pk.Columns);
            }
        }

        var items = new List<CheckItem>();
        foreach (var column in dropped.Order(StringComparer.Ordinal))
        {
            var roles = new List<string>();
            var reasons = new List<string>();
            if (keyColumns.Contains(column))
            {
                roles.Add("키");
                reasons.Add("행을 구별할 키가 없어집니다.");
            }

            if (rule.PeriodColumns.Any(p => string.Equals(p.Column, column, StringComparison.Ordinal)))
            {
                roles.Add("기간 조건");
                reasons.Add("기간 조건에 쓰는 열인데 넣는 행에서는 NULL 이 되어 다시 실행하면 행이 겹칩니다.");
            }

            if (rule.Parent is { } parent && parent.ChildColumns.Contains(column, StringComparer.Ordinal))
            {
                roles.Add("부모 키 연결");
                reasons.Add("부모 키 연결 조건에 쓰는 열인데 넣는 행에서는 NULL 이 되어 다시 실행하면 행이 겹칩니다.");
            }

            if (roles.Count == 0)
            {
                continue;
            }

            items.Add(new CheckItem(table, CopyCheckCodes.KeyColumnDropped, CheckLevel.Error,
                $"{table}.{column}: {string.Join("·", roles)} 열을 {targetDbms} 로 옮길 형식이 없어 복사할 수 없습니다. {string.Join(" ", reasons)} 이 테이블을 규칙에서 빼세요.") { Column = column });
        }

        return items;
    }

    // ---- 내부 ----

    private enum Family { Text, Clob, Number, DateTime, IntervalDs, IntervalYm, Raw, Blob, Other }

    private static string? NarrowerReason(ColumnInfo s, ColumnInfo t, bool crossDbms = false)
    {
        var sf = FamilyOf(crossDbms ? CrossTypeMap.Normalize(s.DataType) : s.DataType);
        var tf = FamilyOf(crossDbms ? CrossTypeMap.Normalize(t.DataType) : t.DataType);
        var from = s.DataType;
        var to = t.DataType;

        if (sf == Family.Clob && tf == Family.Text)
        {
            return $"LOB({from})를 문자열({to}) 열에 넣어 값이 잘리거나 실패할 수 있습니다.";
        }

        if (sf != tf && !(sf == Family.Text && tf == Family.Clob))
        {
            return $"형식이 달라({from} → {to}) 변환에 실패하는 행이 생길 수 있습니다.";
        }

        switch (sf)
        {
            case Family.Text or Family.Raw when s.Length is { } sl && t.Length is { } tl && tl < sl:
                return $"대상 길이({tl.ToString(CultureInfo.InvariantCulture)})가 원본({sl.ToString(CultureInfo.InvariantCulture)})보다 짧아 값이 잘리거나 실패할 수 있습니다.";
            case Family.Number when BaseName(from) == "NUMBER" && BaseName(to) == "NUMBER" && NumberNarrower(s, t):
                return $"대상 숫자 정밀도({Precision(t)})가 원본({Precision(s)})보다 작아 실패하는 행이 생길 수 있습니다.";
            default:
                return null;
        }
    }

    // 정밀도가 없으면 제한 없음이다. 정수 자릿수(정밀도 - 소수 자릿수)와 소수 자릿수 어느 쪽이든 줄면 좁아진 것이다.
    private static bool NumberNarrower(ColumnInfo s, ColumnInfo t)
    {
        var scaleNarrower = t.Scale is { } ts && ts < (s.Scale ?? 0);
        if (t.Precision is not { } tp)
        {
            return scaleNarrower;
        }

        if (s.Precision is not { } sp)
        {
            return true;
        }

        return tp - (t.Scale ?? 0) < sp - (s.Scale ?? 0) || scaleNarrower;
    }

    private static string Precision(ColumnInfo c)
        => c.Precision is null
            ? "NUMBER"
            : $"NUMBER({c.Precision.Value.ToString(CultureInfo.InvariantCulture)},{(c.Scale ?? 0).ToString(CultureInfo.InvariantCulture)})";

    private static Family FamilyOf(string dataType)
    {
        var name = BaseName(dataType);
        return name switch
        {
            "VARCHAR2" or "VARCHAR" or "CHAR" or "NVARCHAR2" or "NCHAR" => Family.Text,
            "CLOB" or "NCLOB" => Family.Clob,
            "NUMBER" or "FLOAT" or "BINARY_FLOAT" or "BINARY_DOUBLE" => Family.Number,
            "RAW" => Family.Raw,
            "BLOB" => Family.Blob,
            "DATE" => Family.DateTime,
            _ when name.StartsWith("TIMESTAMP", StringComparison.Ordinal) => Family.DateTime,
            _ when name.StartsWith("INTERVAL DAY", StringComparison.Ordinal) => Family.IntervalDs,
            _ when name.StartsWith("INTERVAL YEAR", StringComparison.Ordinal) => Family.IntervalYm,
            _ => Family.Other,
        };
    }

    // 괄호 안(정밀도·길이)을 지우고 공백을 하나로 줄인 대문자 형식 이름.
    private static string BaseName(string dataType)
    {
        var sb = new System.Text.StringBuilder(dataType.Length);
        var depth = 0;
        foreach (var ch in dataType)
        {
            switch (ch)
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    depth = Math.Max(0, depth - 1);
                    break;
                default:
                    if (depth == 0)
                    {
                        sb.Append(char.ToUpperInvariant(ch));
                    }

                    break;
            }
        }

        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
