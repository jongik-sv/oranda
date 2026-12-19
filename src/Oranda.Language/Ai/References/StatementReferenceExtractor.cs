using System.Collections.Frozen;
using Oranda.Core.Metadata;
using Oranda.Language.Lexing;

namespace Oranda.Language.Ai.References;

/// <summary>
/// 문장 하나에서 참조 객체(FROM·JOIN·UPDATE·INSERT INTO·MERGE 대상)와 쓰는 열(SELECT·WHERE·JOIN·GROUP·ORDER·HAVING)을 렉서 토큰으로 찾는다.
/// WITH 절·인라인 뷰·스칼라 부분 질의·UNION 가지는 각각 블록으로 나눠 별칭을 따로 푼다. DB 를 모르므로 시노님은 <see cref="ResolveAsync"/> 가 푼다.
/// 한계: 인라인 뷰·WITH 이름을 거친 열은 원래 표로 되짚지 않는다(그 안의 열은 안쪽 블록에서 이미 잡힌다).
/// </summary>
public sealed partial class StatementReferenceExtractor
{
    /// <summary>FROM 목록에서 별칭으로 보지 않는 낱말.</summary>
    private static readonly FrozenSet<string> AliasStop = new[]
    {
        "WHERE", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "NATURAL", "ON", "USING", "GROUP", "ORDER",
        "HAVING", "CONNECT", "START", "UNION", "INTERSECT", "MINUS", "EXCEPT", "MODEL", "WINDOW", "FETCH", "OFFSET", "FOR",
        "PARTITION", "SUBPARTITION", "SAMPLE", "PIVOT", "UNPIVOT", "AS", "SET", "VALUES", "RETURNING", "WHEN", "THEN",
        "SELECT", "FROM", "INTO", "WITH", "LATERAL", "LIMIT", "AND", "OR", "NOT", "IS", "IN", "VERSIONS",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>열 이름이 아닌 낱말(식 안의 예약어·유사 열·자료형·단위).</summary>
    private static readonly FrozenSet<string> NotColumn = new[]
    {
        "ROWNUM", "ROWID", "LEVEL", "SYSDATE", "SYSTIMESTAMP", "CURRENT_DATE", "CURRENT_TIMESTAMP", "LOCALTIMESTAMP", "USER",
        "NULL", "TRUE", "FALSE", "NEXTVAL", "CURRVAL", "ASC", "DESC", "NULLS", "FIRST", "LAST", "ROW", "ROWS", "ONLY",
        "NUMBER", "DATE", "TIMESTAMP", "INTERVAL", "CHAR", "VARCHAR2", "NVARCHAR2", "DAY", "MONTH", "YEAR", "HOUR", "MINUTE",
        "SECOND", "AND", "OR", "NOT", "IS", "IN", "LIKE", "BETWEEN", "EXISTS", "ANY", "ALL", "SOME", "DISTINCT", "UNIQUE",
        "CASE", "WHEN", "THEN", "ELSE", "END", "OVER", "PARTITION", "BY", "ESCAPE", "ROWS", "RANGE", "UNBOUNDED", "PRECEDING",
        "FOLLOWING", "CURRENT", "PRIOR", "CONNECT_BY_ROOT", "SIBLINGS", "KEEP", "DENSE_RANK", "WITHIN",
        "OFFSET", "NEXT", "SKIP", "LOCKED", "NOWAIT", "WAIT", "NOCYCLE", "NATURAL", "IGNORE", "RESPECT", "LEADING", "TRAILING",
        "BOTH", "PERCENT", "TIES", "OF", "FETCH", "SAMPLE", "BLOCK", "SEED",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>열은 아니지만 식의 끝이 되는 낱말(뒤따르는 식별자는 별칭이다).</summary>
    private static readonly FrozenSet<string> PseudoEnd = new[]
    {
        "ROWNUM", "ROWID", "LEVEL", "SYSDATE", "SYSTIMESTAMP", "CURRENT_DATE", "CURRENT_TIMESTAMP", "LOCALTIMESTAMP", "USER",
        "NULL", "TRUE", "FALSE", "END",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary><paramref name="sql"/> 의 첫 문장(첫 <c>;</c> 앞까지)을 분석한다.</summary>
    public static StatementReferences Extract(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        return new Parser(Lex(sql)).Run();
    }

    /// <summary>
    /// 적힌 이름을 실제 소유자.이름으로 푼다(시노님·PUBLIC 시노님 포함). 소유자를 적지 않은 이름은 <paramref name="defaultOwner"/> 스키마에서 시작한다.
    /// DB 링크 객체와 풀 수 없는 시노님은 <see cref="ResolvedReference.Target"/> 이 null 이고 이유가 <see cref="ResolvedReference.Problem"/> 에 있다.
    /// </summary>
    public static async Task<IReadOnlyList<ResolvedReference>> ResolveAsync(
        StatementReferences references, string defaultOwner, Func<string, string, Task<NameStep?>> step)
    {
        ArgumentNullException.ThrowIfNull(references);
        ArgumentNullException.ThrowIfNull(step);
        var result = new List<ResolvedReference>(references.Objects.Count);
        foreach (var o in references.Objects)
        {
            if (o.IsRemote)
            {
                result.Add(new ResolvedReference(o, null, $"{o.Display}@{o.DbLink} 은(는) DB 링크 너머의 객체라 이 DB 에서 조회하지 않습니다."));
                continue;
            }

            try
            {
                var target = await SynonymResolver
                    .ResolveAsync(step, new DbObjectRef(o.Owner ?? defaultOwner, o.Name, "TABLE"), o.Owner is not null)
                    .ConfigureAwait(false);
                result.Add(new ResolvedReference(o, target, null));
            }
            catch (SynonymResolutionException ex)
            {
                result.Add(new ResolvedReference(o, null, ex.Message));
            }
        }

        return result;
    }

    private readonly record struct Tok(string Text, string Upper, TokenKind Kind)
    {
        public bool IsName => Kind is TokenKind.Identifier or TokenKind.QuotedIdent;

        public string Name => Kind == TokenKind.QuotedIdent ? Text.Trim('"') : Upper;
    }

    /// <summary>따옴표 없이도 쓸 수 있는 글자로만 된 이름인가(대소문자는 따로 본다).</summary>
    private static bool IsPlainName(string s) =>
        s.Length > 0 && char.IsAsciiLetter(s[0]) && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '$' or '#');

    private static List<Tok> Lex(string sql)
    {
        var list = new List<Tok>();
        foreach (var t in SqlLexer.Tokenize(sql))
        {
            if (t.Kind is TokenKind.Comment or TokenKind.Hint)
            {
                continue;
            }

            var text = sql.Substring(t.Start, t.Length);
            if (t.Kind == TokenKind.Punct && text == ";")
            {
                break;
            }

            list.Add(new Tok(text, text.ToUpperInvariant(), t.Kind));
        }

        return list;
    }

    private sealed class Source(ReferencedObject? obj)
    {
        /// <summary>null 이면 WITH 이름 또는 인라인 뷰.</summary>
        public ReferencedObject? Obj { get; } = obj;
    }

    private sealed record Pending(string[] Qualifier, string Column, ColumnClause Clause);

    private sealed class Block(Block? parent, HashSet<string> ctes, HashSet<string> aliases)
    {
        public Block? Parent { get; } = parent;

        /// <summary>SELECT 목록에서 붙인 별칭(UNION 가지끼리 공유). ORDER BY 에서 이 이름은 열이 아니다.</summary>
        public HashSet<string> Aliases { get; } = aliases;

        /// <summary>같은 질의 수준(UNION 가지끼리)이 공유하는 WITH 이름.</summary>
        public HashSet<string> Ctes { get; } = ctes;

        public Dictionary<string, Source> Sources { get; } = new(StringComparer.Ordinal);

        public List<Pending> Columns { get; } = [];
    }

    private sealed partial class Parser(List<Tok> t)
    {
        private readonly int _n = t.Count;
        private readonly List<Block> _blocks = [];
        private readonly List<ReferencedObject> _objects = [];
        private readonly List<string> _calls = [];
        private bool _uncertain;
        private bool _remoteLink;
        private bool _forUpdate;
        private int _i;

        public StatementReferences Run()
        {
            ParseQuery(null, false);
            var uses = new Dictionary<string, ColumnUse>(StringComparer.Ordinal);
            foreach (var b in _blocks)
            {
                foreach (var p in b.Columns)
                {
                    Attribute(b, p, uses);
                }
            }

            return new StatementReferences(_objects.Distinct().ToList(), [.. uses.Values]) { Calls = [.. _calls.Distinct()], HasLockingClause = _forUpdate, HasRemoteLink = _remoteLink, Uncertain = _uncertain };
        }

        private static void Attribute(Block b, Pending p, Dictionary<string, ColumnUse> uses)
        {
            ReferencedObject? table = null;
            IReadOnlyList<ReferencedObject> candidates = [];
            if (p.Qualifier.Length > 0)
            {
                var q = string.Join('.', p.Qualifier);
                Source? found = null;
                for (var x = b; x is not null && found is null; x = x.Parent)
                {
                    x.Sources.TryGetValue(q, out found);
                }

                if (found?.Obj is null)
                {
                    return; // WITH 이름·인라인 뷰의 열이거나 알 수 없는 한정자(패키지 상수 등)
                }

                table = found.Obj;
            }
            else
            {
                if (p.Clause == ColumnClause.Order && b.Aliases.Contains(p.Column))
                {
                    return; // ORDER BY 에 쓴 SELECT 별칭
                }

                var own = b.Sources.Values.Select(s => s.Obj).OfType<ReferencedObject>().Distinct().ToList();
                if (own.Count == 0)
                {
                    return;
                }

                // WITH 이름·인라인 뷰가 같이 있으면 한정자 없는 열이 어느 쪽 것인지 모르므로 후보로만 둔다.
                if (own.Count == 1 && b.Sources.Values.All(s => s.Obj is not null))
                {
                    table = own[0];
                }
                else
                {
                    candidates = own;
                }
            }

            var key = (table?.Display ?? string.Join('|', candidates.Select(c => c.Display))) + "#" + table?.DbLink + "#" + p.Column;
            uses[key] = uses.TryGetValue(key, out var prev)
                ? prev with { Clauses = prev.Clauses | p.Clause }
                : new ColumnUse(table, candidates, p.Column, p.Clause);
        }

        private Block NewBlock(Block? parent, HashSet<string> ctes, HashSet<string> aliases)
        {
            var b = new Block(parent, ctes, aliases);
            _blocks.Add(b);
            return b;
        }

        private bool Is(int k, string upper) => k < _n && t[k].Upper == upper;

        private bool IsQueryStart(int k) => k < _n && t[k].Upper is "SELECT" or "WITH";
    }
}
