using System.Globalization;
using System.Text;
using Oranda.Core.Language;
using Oranda.Core.Metadata;

namespace Oranda.Language.Completion;

/// <summary>
/// FK 기반 조인 완성(docs/idea.md §3, DataGrip 방식). <c>JOIN</c> 뒤에서는 문장에 이미 쓴 테이블과 외래키로 이어진 테이블(자식 → 부모, 부모 → 자식)을
/// 별칭과 <c>ON</c> 조건까지 붙여 먼저 보이고, FROM 목록의 쉼표·CROSS·NATURAL 조인 뒤에서는 테이블과 별칭만, <c>ON</c> 뒤에서는 조건을 보인다.
/// 조회는 문장에 쓴 테이블마다 테이블 정보 한 번과 「참조됨」 구역 한 번뿐이고(메모리 캐시), 후보 테이블은 읽지 않는다.
/// </summary>
internal sealed partial class CompletionProvider
{
    private static async Task<List<CompletionItem>> JoinItemsAsync(Source src, CompletionContext ctx, CompletionJoin join, bool lower)
    {
        var refs = join.Kind == CompletionJoinKind.On && join.Joined is { } joined ? [.. join.Tables, joined] : join.Tables.ToList();
        if (refs.Count == 0)
        {
            return [];
        }

        var infos = await Task.WhenAll(refs.Select(r => ResolveTableAsync(src, r.Name))).ConfigureAwait(false);
        var builder = new JoinBuilder(src.DefaultOwner, lower);
        return join.Kind == CompletionJoinKind.On
            ? OnItems(builder, ctx, refs, infos)
            : await TableItemsAsync(src, builder, ctx, join.Kind, refs, infos).ConfigureAwait(false);
    }

    /// <summary>문장에 쓴 이름의 테이블 정보(시노님이면 대상). 객체 목록이 메모리에 있으면 그 유형으로, 없으면 TABLE 로 묻는다.</summary>
    private static async Task<TableInfo?> ResolveTableAsync(Source src, string qualifiedName)
    {
        var (owner, name) = Split(qualifiedName, src.DefaultOwner);
        if (owner.Contains('.', StringComparison.Ordinal))
        {
            return null; // owner.table@link 등
        }

        var type = src.KnownTableType(owner, name) ?? "TABLE";
        return await src.TableAsync(new DbObjectRef(owner, name, type)).ConfigureAwait(false)
            ?? await SynonymTargetAsync(src, owner, name, ownerWritten: qualifiedName.Contains('.', StringComparison.Ordinal)).ConfigureAwait(false);
    }

    /// <summary><c>JOIN</c>·쉼표 뒤: 가장 최근에 쓴 테이블부터, 자식 → 부모(그 테이블의 외래키) 다음 부모 → 자식(참조됨).</summary>
    private static async Task<List<CompletionItem>> TableItemsAsync(Source src, JoinBuilder b, CompletionContext ctx, CompletionJoinKind kind,
                                                                    List<TableReference> refs, TableInfo?[] infos)
    {
        var referencedByTask = Task.WhenAll(infos.Select(i => i is { Table.ObjectType: "TABLE" } ? src.ReferencedByAsync(i.Table) : Task.FromResult<IReadOnlyList<DetailSection>?>(null)));

        // 테이블 정보의 외래키에는 참조 키 이름만 있고 참조 열이 없을 수 있다(메타데이터 제공자의 테이블 정보): 부모 키 열은 부모 테이블 정보에서 찾는다.
        // 부모들을 한꺼번에 읽는다(외래키마다 차례로 기다리지 않는다).
        var parents = infos.OfType<TableInfo>()
            .SelectMany(i => i.Constraints)
            .Where(fk => fk is { Kind: ConstraintKind.ForeignKey, ReferencedTable: not null } && ForeignKeys.ReferencedColumns(fk, null) is null)
            .Select(fk => fk.ReferencedTable!)
            .DistinctBy(t => (t.Owner, t.Name))
            .ToList();
        var parentInfos = await Task.WhenAll(parents.Select(t => src.TableAsync(t))).ConfigureAwait(false);
        var referencedBy = await referencedByTask.ConfigureAwait(false);
        TableInfo? ParentInfo(DbObjectRef t)
        {
            int at = parents.FindIndex(p => Same(p, t));
            return at < 0 ? null : parentInfos[at];
        }

        var used = new HashSet<string>(ctx.Aliases.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var r in refs)
        {
            used.Add(r.Qualifier);
        }

        var inScope = infos.OfType<TableInfo>().Select(i => i.Table).ToList();
        var seen = new HashSet<(string, string, string)>();
        var items = new List<CompletionItem>();
        for (int i = refs.Count - 1; i >= 0; i--)
        {
            if (infos[i] is not { } info)
            {
                continue;
            }

            var me = info.Table;
            foreach (var fk in info.Constraints)
            {
                if (fk is not { Kind: ConstraintKind.ForeignKey, ReferencedTable: { } parent } || !seen.Add((me.Owner, me.Name, fk.Name))
                    || IsOtherTableInScope(parent, me, inScope))
                {
                    continue;
                }

                var keyColumns = ForeignKeys.ReferencedColumns(fk, null) ?? ForeignKeys.ReferencedColumns(fk, ParentInfo(parent));
                if (keyColumns is not null)
                {
                    items.Add(b.TableItem(kind, refs[i], parent, fk.Columns, keyColumns, used, b.Detail(me, fk.Columns, parent)));
                }
            }

            if (referencedBy[i] is not { } sections)
            {
                continue;
            }

            foreach (var child in ForeignKeys.ReadReferencedBy(sections))
            {
                var childTable = new DbObjectRef(child.Owner, child.Table, "TABLE");
                if (!seen.Add((child.Owner, child.Table, child.Name)) || IsOtherTableInScope(childTable, me, inScope))
                {
                    continue;
                }

                var key = info.Constraints.FirstOrDefault(c => c.Kind is ConstraintKind.PrimaryKey or ConstraintKind.Unique
                                                               && string.Equals(c.Name, child.KeyName, StringComparison.Ordinal));
                if (key is not null && key.Columns.Count == child.Columns.Count && key.Columns.Count > 0)
                {
                    items.Add(b.TableItem(kind, refs[i], childTable, key.Columns, child.Columns, used, b.Detail(childTable, child.Columns, me)));
                }
            }
        }

        return items;
    }

    /// <summary>
    /// <c>ON</c> 뒤: 방금 조인한 테이블과 앞 테이블 사이의 외래키 조건(앞 테이블 쪽을 먼저 쓴다). 자기 참조처럼 같은 외래키가 양쪽에서 보이면 하나만.
    /// 입력한 글자가 방금 조인한 별칭으로 시작하면 두 쪽을 바꿔 쓴다.
    /// </summary>
    private static List<CompletionItem> OnItems(JoinBuilder b, CompletionContext ctx, List<TableReference> refs, TableInfo?[] infos)
    {
        var items = new List<CompletionItem>();
        if (infos[^1] is not { } joined)
        {
            return items;
        }

        var j = refs[^1];
        var seen = new HashSet<(string, string, string)>();
        for (int i = refs.Count - 2; i >= 0; i--)
        {
            if (infos[i] is not { } info)
            {
                continue;
            }

            // 앞 테이블이 자식
            foreach (var fk in info.Constraints)
            {
                if (fk is { Kind: ConstraintKind.ForeignKey, ReferencedTable: { } parent } && Same(parent, joined.Table)
                    && seen.Add((info.Table.Owner, info.Table.Name, fk.Name)) && ForeignKeys.ReferencedColumns(fk, joined) is { } keyColumns)
                {
                    items.Add(b.OnItem(ctx.Prefix, refs[i], fk.Columns, j, keyColumns, b.Detail(info.Table, fk.Columns, joined.Table)));
                }
            }

            // 방금 조인한 테이블이 자식
            foreach (var fk in joined.Constraints)
            {
                if (fk is { Kind: ConstraintKind.ForeignKey, ReferencedTable: { } parent } && Same(parent, info.Table)
                    && seen.Add((joined.Table.Owner, joined.Table.Name, fk.Name)) && ForeignKeys.ReferencedColumns(fk, info) is { } keyColumns)
                {
                    items.Add(b.OnItem(ctx.Prefix, refs[i], keyColumns, j, fk.Columns, b.Detail(joined.Table, fk.Columns, info.Table)));
                }
            }
        }

        return items;
    }

    private static bool Same(DbObjectRef a, DbObjectRef b)
        => string.Equals(a.Owner, b.Owner, StringComparison.Ordinal) && string.Equals(a.Name, b.Name, StringComparison.Ordinal);

    /// <summary>이미 문장에 있는 다른 테이블인가(자기 참조는 다시 조인할 수 있다).</summary>
    private static bool IsOtherTableInScope(DbObjectRef candidate, DbObjectRef from, List<DbObjectRef> inScope)
        => !Same(candidate, from) && inScope.Exists(t => Same(t, candidate));

    /// <summary>조인 후보의 글을 만든다. 이름은 자동완성의 다른 후보와 같은 규칙(소문자 입력이면 소문자, 대문자가 아닌 이름은 큰따옴표)으로 쓴다.</summary>
    private sealed class JoinBuilder(string defaultOwner, bool lower)
    {
        private string Name(string name) => Format(name, CompletionItemKind.Table, lower);

        private string Word(string keyword) => lower ? keyword.ToLowerInvariant() : keyword;

        /// <summary>목록 상세: <c>FK: 자식.열 → 부모</c>(다른 스키마면 스키마를 붙인다).</summary>
        public string Detail(DbObjectRef child, IReadOnlyList<string> columns, DbObjectRef parent)
            => "FK: " + Display(child) + "." + string.Join(", ", columns) + " → " + Display(parent);

        private string Display(DbObjectRef t) => string.Equals(t.Owner, defaultOwner, StringComparison.Ordinal) ? t.Name : t.Owner + "." + t.Name;

        /// <summary>
        /// <c>DEPT D ON E.DEPTNO = D.DEPTNO</c>(목록 자리면 <c>DEPT D</c>). 이름표는 테이블 이름으로 시작하고(입력 글자로 걸러지게), 다른 스키마의 테이블은
        /// 넣는 글에만 스키마를 붙인다.
        /// </summary>
        public CompletionItem TableItem(CompletionJoinKind kind, TableReference from, DbObjectRef target, IReadOnlyList<string> fromColumns,
                                        IReadOnlyList<string> targetColumns, HashSet<string> used, string detail)
        {
            var alias = Name(NewAlias(target.Name, used));
            var tail = new StringBuilder(" ").Append(alias);
            if (kind == CompletionJoinKind.Join)
            {
                tail.Append(' ').Append(Word("ON")).Append(' ').Append(Condition(Name(from.Qualifier), fromColumns, alias, targetColumns));
            }

            var label = Name(target.Name) + tail;
            var insert = string.Equals(target.Owner, defaultOwner, StringComparison.Ordinal) ? label : Name(target.Owner) + "." + label;
            return new CompletionItem(label, CompletionItemKind.Join, insert) { Detail = detail };
        }

        /// <summary><c>E.DEPTNO = D.DEPTNO</c>. 입력한 글자로 시작하지 않고 두 쪽을 바꾸면 시작하면 바꿔 쓴다.</summary>
        public CompletionItem OnItem(string prefix, TableReference left, IReadOnlyList<string> leftColumns, TableReference right,
                                     IReadOnlyList<string> rightColumns, string detail)
        {
            var text = Condition(Name(left.Qualifier), leftColumns, Name(right.Qualifier), rightColumns);
            if (prefix.Length > 0 && !text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var flipped = Condition(Name(right.Qualifier), rightColumns, Name(left.Qualifier), leftColumns);
                if (flipped.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    text = flipped;
                }
            }

            return new CompletionItem(text, CompletionItemKind.Join, text) { Detail = detail };
        }

        private string Condition(string left, IReadOnlyList<string> leftColumns, string right, IReadOnlyList<string> rightColumns)
        {
            var sb = new StringBuilder();
            for (int k = 0; k < leftColumns.Count; k++)
            {
                if (k > 0)
                {
                    sb.Append(' ').Append(Word("AND")).Append(' ');
                }

                sb.Append(left).Append('.').Append(Name(leftColumns[k])).Append(" = ").Append(right).Append('.').Append(Name(rightColumns[k]));
            }

            return sb.ToString();
        }
    }

    /// <summary>
    /// 새 별칭: 이름을 <c>_</c>·<c>$</c>·<c>#</c> 로 나눈 낱말의 머리글자(<c>ORDER_ITEMS</c> → <c>OI</c>). 문장에 이미 있는 별칭·테이블 이름이나
    /// 키워드(<c>IN</c> 등)와 겹치면 숫자를 붙인다(<c>E1</c>, <c>E2</c> …).
    /// </summary>
    internal static string NewAlias(string table, IReadOnlySet<string> used)
    {
        var initials = new StringBuilder();
        foreach (var part in table.Split(['_', '$', '#'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (char.IsAsciiLetter(part[0]))
            {
                initials.Append(char.ToUpperInvariant(part[0]));
            }
        }

        var stem = initials.Length > 0 ? initials.ToString() : "T";
        var alias = stem;
        for (int n = 1; used.Contains(alias) || CompletionContextAnalyzer.IsReservedAlias(alias); n++)
        {
            alias = stem + n.ToString(CultureInfo.InvariantCulture);
        }

        return alias;
    }
}
