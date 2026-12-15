using System.Globalization;

namespace Oranda.Core.Metadata;

/// <summary>
/// 이 테이블의 키를 참조하는 외래키 1개(객체 상세 「참조됨」 한 줄, <c>meta.detail_referenced_by</c>). <see cref="Columns"/> 는 자식 테이블의 외래키 열(위치 순),
/// <see cref="KeyName"/> 은 참조되는 키(부모 테이블의 기본키·유일 키) 이름이다. 자식 열과 부모 키 열은 위치 순서로 짝을 이룬다.
/// </summary>
public sealed record ReferencingForeignKey(string Owner, string Table, string Name, IReadOnlyList<string> Columns, string KeyName);

/// <summary>외래키 짝 맞추기(외래키 따라가기 GRID-11, FK 조인 완성 EDIT-04). Oracle·Tibero 가 같은 모양의 제약·「참조됨」 구역을 준다.</summary>
public static class ForeignKeys
{
    /// <summary>
    /// 부모 테이블에서 외래키가 참조하는 키. 참조 키 이름(<see cref="ConstraintInfo.ReferencedConstraint"/>)을 알면 그 이름으로 찾고,
    /// 모르면(옛 캐시) 열 수가 같은 기본키, 없으면 열 수가 같은 하나뿐인 유일 키. 못 찾으면 null.
    /// </summary>
    public static ConstraintInfo? ReferencedKey(TableInfo parent, ConstraintInfo fk)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(fk);
        var keys = parent.Constraints
            .Where(c => c.Kind is ConstraintKind.PrimaryKey or ConstraintKind.Unique && c.Columns.Count == fk.Columns.Count)
            .ToList();
        if (fk.ReferencedConstraint is { } name)
        {
            return keys.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));
        }

        return keys.FirstOrDefault(c => c.Kind == ConstraintKind.PrimaryKey) ?? (keys.Count == 1 ? keys[0] : null);
    }

    /// <summary>
    /// 외래키가 참조하는 부모 키 열(위치 순, <see cref="ConstraintInfo.Columns"/> 와 짝). 제약에 적혀 있으면 그것을, 없으면(옛 캐시) 부모 테이블 정보에서
    /// <see cref="ReferencedKey"/> 로 찾는다. 모르면 null.
    /// </summary>
    public static IReadOnlyList<string>? ReferencedColumns(ConstraintInfo fk, TableInfo? parent)
    {
        ArgumentNullException.ThrowIfNull(fk);
        if (fk.Columns.Count == 0)
        {
            return null;
        }

        if (fk.ReferencedColumns.Count == fk.Columns.Count)
        {
            return fk.ReferencedColumns;
        }

        return parent is not null && ReferencedKey(parent, fk) is { } key ? key.Columns : null;
    }

    /// <summary>
    /// 객체 상세의 「참조됨」 구역(소유자·테이블·외래키·열·참조 키 …)을 읽는다. 열 이름 목록은 위치 순서로 <c>", "</c> 로 이어져 있다. 구역이 없으면 빈 목록.
    /// </summary>
    public static List<ReferencingForeignKey> ReadReferencedBy(IReadOnlyList<DetailSection> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        var title = ObjectDetailParts.TitleOf(DetailPart.ReferencedBy);
        var section = sections.FirstOrDefault(x => string.Equals(x.Title, title, StringComparison.Ordinal));
        if (section is null)
        {
            return [];
        }

        var headers = section.Columns.ToList();
        int At(string header, int fallback) => headers.IndexOf(header) is var i && i >= 0 ? i : fallback;
        int owner = At("소유자", 0), table = At("테이블", 1), name = At("외래키", 2), columns = At("열", 3), key = At("참조 키", 4);
        var list = new List<ReferencingForeignKey>();
        foreach (var row in section.Rows)
        {
            if (Text(row, owner) is { } o && Text(row, table) is { } t && Text(row, name) is { } n
                && Text(row, columns) is { } c && Text(row, key) is { } k)
            {
                list.Add(new ReferencingForeignKey(o, t, n, c.Split(", ", StringSplitOptions.RemoveEmptyEntries), k));
            }
        }

        return list;

        static string? Text(IReadOnlyList<object?> row, int index) =>
            index < row.Count && row[index] is { } v && Convert.ToString(v, CultureInfo.InvariantCulture) is { Length: > 0 } text ? text : null;
    }
}
