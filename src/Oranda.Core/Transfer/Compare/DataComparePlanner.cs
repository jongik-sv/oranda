using Oranda.Core.Metadata;
using Oranda.Core.Rollback;

namespace Oranda.Core.Transfer.Compare;

/// <summary>계획 결과. <see cref="Error"/> 가 있으면 <see cref="Plan"/> 은 null.</summary>
public sealed record DataComparePlanResult(DataComparePlan? Plan, CompareMessage? Error);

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
        var notes = new List<CompareMessage>();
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
        Note(notes, DataCompareText.SourceOnlyColumns, sourceOnly);
        Note(notes, DataCompareText.TargetOnlyColumns, targetOnly);
        Note(notes, DataCompareText.DifferentTypeColumns, differentType);
        Note(notes, DataCompareText.UnsupportedColumns, unsupported);
        Note(notes, DataCompareText.VirtualColumns, virtualColumns);
        Note(notes, DataCompareText.LobColumns, lobs);
        if (columns.Count == 0)
        {
            return new DataComparePlanResult(null, new CompareMessage(DataCompareText.NoCommonColumns));
        }

        var (keys, error) = Keys(source, target, columns, keyColumns);
        if (error is not null)
        {
            return new DataComparePlanResult(null, error);
        }

        // 키 열이 NULL 이면 그 행은 조회 조건(IS NOT NULL)에서 빠진다 — 말없이 사라지지 않게 알린다(기본 키 열은 NOT NULL 이라 해당 없음).
        var nullableKeys = keys.Select(k => columns[k].Name)
            .Where(n => IsNullable(source, n) || IsNullable(target, n)).ToList();
        Note(notes, DataCompareText.NullableKeyColumns, nullableKeys);
        Note(notes, DataCompareText.IdentityColumns, [.. columns.Where(c => c.Target.IsIdentity).Select(c => c.Name)]);
        return new DataComparePlanResult(new DataComparePlan(source.Table, target.Table, columns, keys) { Notes = notes }, null);
    }

    private static void Note(List<CompareMessage> notes, string template, List<string> names)
    {
        if (names.Count > 0)
        {
            notes.Add(new CompareMessage(template, string.Join(", ", names)));
        }
    }

    private static bool IsNullable(TableInfo table, string column) =>
        table.Columns.FirstOrDefault(c => string.Equals(c.Name, column, StringComparison.Ordinal)) is { IsNullable: true };

    private static RollbackColumn ToRollback(ColumnInfo c, RollbackValueKind kind) =>
        new(c.Name, c.DataType, kind) { Scale = c.Scale, IsVirtual = c.IsVirtual, IsIdentity = c.IsIdentity, IsInvisible = c.IsInvisible };

    private static (IReadOnlyList<int> Keys, CompareMessage? Error) Keys(TableInfo source, TableInfo target, List<CompareColumn> columns, IReadOnlyList<string>? chosen)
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
            return ([], new CompareMessage(DataCompareText.NoPrimaryKey));
        }

        var keys = new List<int>();
        foreach (var raw in names)
        {
            var name = Normalize(raw);
            var index = columns.FindIndex(c => string.Equals(c.Name, name, StringComparison.Ordinal));
            if (index < 0)
            {
                return ([], new CompareMessage(DataCompareText.KeyNotCommon, name));
            }

            var family = DataCompareValues.FamilyOf(columns[index].Source);
            if (family is CompareFamily.Lob or CompareFamily.Binary)
            {
                return ([], new CompareMessage(DataCompareText.KeyNotUsable, name));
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
