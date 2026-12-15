using Oranda.Core.Metadata;
using Oranda.Core.Rollback;

namespace Oranda.Core.Transfer.Compare;

/// <summary>계획 결과. <see cref="Error"/> 가 있으면 <see cref="Plan"/> 은 null.</summary>
public sealed record DataComparePlanResult(DataComparePlan? Plan, string? Error);

/// <summary>
/// 두 표 정의로 비교 계획을 세운다: 이름이 같은 열(원본 열 순서), 무리가 다르거나 견줄 수 없는 열은 빼고 안내, 키는 고른 열 → 원본 PK → 대상 PK 순.
/// </summary>
public static class DataComparePlanner
{
    public static DataComparePlanResult Plan(TableInfo source, Func<ColumnInfo, RollbackValueKind> sourceKind, TableInfo target,
                                             Func<ColumnInfo, RollbackValueKind> targetKind, IReadOnlyList<string>? keyColumns)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sourceKind);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(targetKind);

        var targetByName = target.Columns.GroupBy(c => c.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var sourceNames = source.Columns.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var columns = new List<CompareColumn>();
        var notes = new List<string>();
        var differentType = new List<string>();
        var unsupported = new List<string>();
        var virtualColumns = new List<string>();
        var lobs = new List<string>();
        foreach (var sc in source.Columns.OrderBy(c => c.Position))
        {
            if (!targetByName.TryGetValue(sc.Name, out var tc))
            {
                continue;
            }

            if (sc.IsVirtual || tc.IsVirtual)
            {
                virtualColumns.Add(sc.Name);
                continue;
            }

            var s = ToRollback(sc, sourceKind(sc));
            var t = ToRollback(tc, targetKind(tc));
            var sf = DataCompareValues.FamilyOf(s);
            var tf = DataCompareValues.FamilyOf(t);
            if (sf == CompareFamily.Unsupported || tf == CompareFamily.Unsupported)
            {
                unsupported.Add($"{sc.Name}({sc.DataType})");
                continue;
            }

            if (sf != tf)
            {
                differentType.Add($"{sc.Name}({sc.DataType} ↔ {tc.DataType})");
                continue;
            }

            var mode = sf == CompareFamily.Lob ? CompareMode.Lob : CompareMode.Value;
            if (mode == CompareMode.Lob)
            {
                lobs.Add(sc.Name);
            }

            columns.Add(new CompareColumn(sc.Name, s, t, mode));
        }

        var sourceOnly = source.Columns.Where(c => !targetByName.ContainsKey(c.Name)).Select(c => c.Name).ToList();
        var targetOnly = target.Columns.Where(c => !sourceNames.Contains(c.Name)).Select(c => c.Name).ToList();
        if (sourceOnly.Count > 0)
        {
            notes.Add("원본에만 있는 열(비교하지 않음): " + string.Join(", ", sourceOnly));
        }

        if (targetOnly.Count > 0)
        {
            notes.Add("대상에만 있는 열(비교하지 않음, 스크립트의 INSERT 에서 빠지므로 기본값이 들어감): " + string.Join(", ", targetOnly));
        }

        if (differentType.Count > 0)
        {
            notes.Add("두 쪽 형식이 달라 비교하지 않는 열: " + string.Join(", ", differentType));
        }

        if (unsupported.Count > 0)
        {
            notes.Add("비교할 수 없는 형식이라 뺀 열: " + string.Join(", ", unsupported));
        }

        if (virtualColumns.Count > 0)
        {
            notes.Add("가상 열(비교하지 않음): " + string.Join(", ", virtualColumns));
        }

        if (lobs.Count > 0)
        {
            notes.Add("LOB 열은 길이와 SHA-256 으로 비교하고 동기화 스크립트에는 넣지 않습니다: " + string.Join(", ", lobs));
        }

        if (columns.Count == 0)
        {
            return new DataComparePlanResult(null, "두 테이블에 이름과 형식이 같은 열이 없습니다.");
        }

        var (keys, error) = Keys(source, target, columns, keyColumns);
        if (error is not null)
        {
            return new DataComparePlanResult(null, error);
        }

        var identity = columns.Where(c => c.Target.IsIdentity).Select(c => c.Name).ToList();
        if (identity.Count > 0)
        {
            notes.Add("대상의 ID(IDENTITY) 열: " + string.Join(", ", identity) + " — GENERATED ALWAYS 면 스크립트의 INSERT 가 실패합니다(ORA-32795).");
        }

        return new DataComparePlanResult(new DataComparePlan(source.Table, target.Table, columns, keys) { Notes = notes }, null);
    }

    private static RollbackColumn ToRollback(ColumnInfo c, RollbackValueKind kind) =>
        new(c.Name, c.DataType, kind) { Scale = c.Scale, IsVirtual = c.IsVirtual, IsIdentity = c.IsIdentity, IsInvisible = c.IsInvisible };

    private static (IReadOnlyList<int> Keys, string? Error) Keys(TableInfo source, TableInfo target, List<CompareColumn> columns, IReadOnlyList<string>? chosen)
    {
        IReadOnlyList<string> names;
        if (chosen is { Count: > 0 })
        {
            names = chosen;
        }
        else if ((PrimaryKey(source) ?? PrimaryKey(target)) is { } pk)
        {
            names = pk;
        }
        else
        {
            return ([], "두 테이블 모두 기본 키가 없습니다. 「비교 키 열」에 행마다 값이 다른 열(유일 키)을 쉼표로 적으세요.");
        }

        var keys = new List<int>();
        foreach (var raw in names)
        {
            var name = Normalize(raw);
            var index = columns.FindIndex(c => string.Equals(c.Name, name, StringComparison.Ordinal));
            if (index < 0)
            {
                return ([], $"키 열 {name} 이(가) 두 테이블에 같은 형식으로 함께 있지 않습니다.");
            }

            var family = DataCompareValues.FamilyOf(columns[index].Source);
            if (family is CompareFamily.Lob or CompareFamily.Binary)
            {
                return ([], $"키 열 {name} 은(는) LOB·이진 부동소수라 키로 쓸 수 없습니다.");
            }

            if (!keys.Contains(index))
            {
                keys.Add(index);
            }
        }

        return (keys, null);
    }

    /// <summary>사용자가 적은 열 이름: 큰따옴표로 감싸면 그대로, 아니면 대문자.</summary>
    public static string Normalize(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var t = name.Trim();
        return t.Length >= 2 && t[0] == '"' && t[^1] == '"' ? t[1..^1] : t.ToUpperInvariant();
    }

    private static IReadOnlyList<string>? PrimaryKey(TableInfo table)
        => table.Constraints.FirstOrDefault(c => c.Kind == ConstraintKind.PrimaryKey) is { Columns.Count: > 0 } pk ? pk.Columns : null;
}
