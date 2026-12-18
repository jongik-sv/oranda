using System.Globalization;
using Oranda.Core.Metadata;

namespace Oranda.Core.Transfer.Copy;

/// <summary>
/// 사전 점검의 마스킹 판정(설계 8.5): 규칙과 열 형식이 맞는지, 부모 연결 열의 마스킹.
/// </summary>
public static partial class PrecheckRules
{
    // ---- 마스킹(설계 8.5) ----

    /// <summary>
    /// 마스킹 규칙 점검. PK·UK 열과 부모 키 규칙의 연결 열에는 마스킹을 걸 수 없다(<c>MaskOnKey</c>).
    /// 가리는 열이 있으면 목록을 <c>MaskedColumns</c> 통과 항목으로 보여 준다. 규칙이 원본에 없는 열이나 열 형식에 못 쓰는 종류면 오류다.
    /// </summary>
    public static IReadOnlyList<CheckItem> CheckMasks(TableRule rule, TableInfo source, IReadOnlyList<string> keyColumns, string? key = null,
                                                      IReadOnlySet<string>? dropped = null)
    {
        if (rule.Masks.Count == 0)
        {
            return [];
        }

        var table = key ?? rule.Table;
        var keys = new HashSet<string>(keyColumns, StringComparer.Ordinal);
        foreach (var c in source.Constraints.Where(c => c.Kind is ConstraintKind.PrimaryKey or ConstraintKind.Unique))
        {
            keys.UnionWith(c.Columns);
        }

        if (rule.Parent is { } parent)
        {
            keys.UnionWith(parent.ChildColumns);
        }

        var columns = source.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var skip = rule.SkipColumns.ToHashSet(StringComparer.Ordinal);
        var items = new List<CheckItem>();
        var applied = new List<string>();
        foreach (var mask in rule.Masks)
        {
            if (!columns.TryGetValue(mask.Column, out var column))
            {
                items.Add(new CheckItem(table, "MaskedColumns", CheckLevel.Error,
                    $"{table}.{mask.Column}: 마스킹 규칙의 열이 원본에 없습니다.") { Column = mask.Column });
                continue;
            }

            // 복사하지 않는 열(가상·건너뜀·교차 복사에서 빠지는 열)은 가릴 값도 없다.
            if (column.IsVirtual || skip.Contains(mask.Column) || dropped?.Contains(mask.Column) == true)
            {
                continue;
            }

            if (keys.Contains(mask.Column))
            {
                items.Add(new CheckItem(table, "MaskOnKey", CheckLevel.Error,
                    $"{table}.{mask.Column}: 기본키·유일키 열이나 부모 키 연결 열은 가릴 수 없습니다.") { Column = mask.Column });
                continue;
            }

            if (!MaskFunctions.AllowedKinds(column.DataType).Contains(mask.Kind))
            {
                items.Add(new CheckItem(table, "MaskedColumns", CheckLevel.Error,
                    $"{table}.{mask.Column}: {column.DataType} 열에는 {KindName(mask)} 규칙을 쓸 수 없습니다.") { Column = mask.Column });
                continue;
            }

            applied.Add($"{mask.Column}({KindName(mask)})");
        }

        if (applied.Count > 0)
        {
            items.Add(new CheckItem(table, "MaskedColumns", CheckLevel.Pass, $"{table}: 가리는 열 {string.Join(", ", applied)}"));
        }

        return items;
    }

    /// <summary>
    /// 부모 키 규칙이 기대는 부모 쪽 연결 열에 마스킹이 걸렸는지. 자식 조건은 부모의 연결 열 값으로 만들어지므로 가리면 대상 쪽 범위가 어긋난다.
    /// </summary>
    public static IReadOnlyList<CheckItem> CheckParentLinkMasks(CopyJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var items = new List<CheckItem>();
        foreach (var child in job.Tables.Where(r => r.Kind == RuleKind.ParentKey && r.Parent is not null))
        {
            var link = child.Parent!;
            var parent = CopyOwners.Parent(job, child);
            if (parent is null)
            {
                continue;
            }

            var parentKey = CopyOwners.Key(job, parent);
            foreach (var mask in parent.Masks.Where(m => link.ParentColumns.Contains(m.Column, StringComparer.Ordinal)))
            {
                items.Add(new CheckItem(parentKey, "MaskOnKey", CheckLevel.Error,
                    $"{parentKey}.{mask.Column}: {CopyOwners.Key(job, child)} 의 부모 키 연결 열이라 가릴 수 없습니다.") { Column = mask.Column });
            }
        }

        return items;
    }

    private static string KindName(MaskRule mask) => mask.Kind switch
    {
        MaskKind.Fixed => "고정값",
        MaskKind.KeepFirst => $"앞 {mask.Count.ToString(CultureInfo.InvariantCulture)}글자",
        MaskKind.KeepLast => $"뒤 {mask.Count.ToString(CultureInfo.InvariantCulture)}글자",
        MaskKind.Hash => "해시",
        _ => "NULL",
    };
}
