using Oranda.Core.Plans;
using Oranda.Core.Tuning;

namespace Oranda.Language.Tuning;

/// <summary>재작성 규칙(TN-10·11).</summary>
public enum RewriteRule
{
    NotInToNotExists,
    OrToUnionAll,
    FunctionOnColumn,
    ImplicitConversion,
    ScalarSubqueryToJoin,
    SelectStar,
}

/// <summary>
/// 재작성 후보 하나. <see cref="Candidate"/> 는 Core 계약 형(<see cref="RewriteCandidate.Sql"/> 이 빈 글이면 경고만).
/// </summary>
public sealed record RewriteAdvice(RewriteCandidate Candidate, RewriteRule Rule)
{
    /// <summary>목록에 보일 제목(예: <c>NOT IN → NOT EXISTS</c>).</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>벤치마크 표의 짧은 이름(예: <c>NOT EXISTS</c>).</summary>
    public string ShortLabel { get; init; } = string.Empty;

    /// <summary>문장 안 줄(1 부터). 계획에서 찾은 것이면 null.</summary>
    public int? Line { get; init; }

    /// <summary>계획 단계 Id(암시적 형 변환). 문장에서 찾은 것이면 null.</summary>
    public int? StepId { get; init; }

    /// <summary>결과가 달라질 수 있는 재작성(NULL 의미·행 중복). 벤치마크 체크를 꺼 둔다.</summary>
    public bool SemanticsMayChange { get; init; }

    /// <summary>경고 상자 글. 없으면 null.</summary>
    public string? Caution { get; init; }

    /// <summary>바꾼 SQL 이 없는 까닭 한 마디(목록 줄에 보인다). 없으면 화면이 일반 문구를 쓴다.</summary>
    public string? NoRewriteReason { get; init; }

    /// <summary>고친 SQL 이 있다.</summary>
    public bool HasRewrite => Candidate.Sql.Length > 0;

    /// <summary>위치 칸 글(줄 7 / Id 4).</summary>
    public string Location(bool english = false) =>
        Line is { } l ? (english ? $"line {l}" : $"줄 {l}") : StepId is { } id ? $"Id {id}" : string.Empty;
}

/// <summary>
/// 규칙 기반 재작성 후보(TSK-06-05, TN-10·11). 순수 함수: SQL 글(토큰)과, 있으면 계획의 조건만 본다.
/// 바꿀 수 있는 것은 고친 SQL 전체를 주고, 바꾸기 위험하거나 모양을 모르면 경고만 준다. TSK-06-07 보고서도 이것을 쓴다.
/// </summary>
public static partial class RewriteAdvisor
{
    private static readonly HashSet<string> WrapFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "TRUNC", "UPPER", "LOWER", "INITCAP", "TO_CHAR", "TO_DATE", "TO_NUMBER", "SUBSTR", "NVL", "NVL2", "TRIM", "LTRIM", "RTRIM", "ROUND",
        "DECODE", "COALESCE", "ABS", "REPLACE", "INSTR", "LENGTH", "LPAD", "RPAD",
    };

    private static readonly HashSet<string> Aggregates = new(StringComparer.OrdinalIgnoreCase)
    {
        "COUNT", "SUM", "AVG", "MIN", "MAX", "LISTAGG", "STDDEV", "VARIANCE", "MEDIAN", "XMLAGG", "JSON_ARRAYAGG", "COLLECT",
    };

    /// <summary>후보를 모두 만든다. 규칙 순서·문장 순서. 빈 글이면 빈 목록.</summary>
    public static IReadOnlyList<RewriteAdvice> Analyze(string sql, ExecutionPlan? plan = null, bool english = false)
    {
        var list = new List<RewriteAdvice>();
        if (string.IsNullOrWhiteSpace(sql))
        {
            return list;
        }

        sql = sql.TrimEnd();
        if (sql.EndsWith(';'))
        {
            sql = sql[..^1];
        }

        var t = new TuningSql(sql);
        if (t.Count == 0)
        {
            return list;
        }

        NotIn(t, list, english);
        OrExpansion(t, list, english);
        FunctionOnColumn(t, list, english);
        if (plan is not null)
        {
            ImplicitConversion(t, plan, list, english);
        }

        ScalarSubquery(t, list, english);
        SelectStar(t, list, english);
        return list;
    }

    // ---- NOT IN (하위 질의) → NOT EXISTS ---------------------------------------------------------

    private static void NotIn(TuningSql t, List<RewriteAdvice> list, bool en)
    {
        for (var i = 0; i + 3 < t.Count; i++)
        {
            if (!t.Is(i, "NOT") || !t.Is(i + 1, "IN") || !t.IsPunct(i + 2, '(') || !t.Is(i + 3, "SELECT") || t.Partner[i + 2] < 0)
            {
                continue;
            }

            var close = t.Partner[i + 2];
            string? why = null, rewritten = null, item = null;
            var leftStart = ColumnRefStart(t, i - 1);
            var inner = t.Block(i + 3);
            if (!t.Balanced)
            {
                why = en ? "the parentheses do not balance" : "괄호 짝이 맞지 않습니다";
            }
            else if (leftStart < 0 || !IsConditionStart(t, leftStart - 1))
            {
                why = en ? "the left side is not a single column" : "왼쪽이 열 하나가 아닙니다";
            }
            else if (inner is null || inner.Limit != close)
            {
                why = en ? "the subquery shape is not recognised" : "하위 질의 모양을 알 수 없습니다";
            }
            else if (inner.HasSetOperator || inner.HasGroupBy || inner.HasConnectBy || inner.HasOrderBy || inner.HasFetch)
            {
                why = en ? "the subquery has UNION, GROUP BY, CONNECT BY, ORDER BY or FETCH" : "하위 질의에 UNION·GROUP BY·CONNECT BY·ORDER BY·FETCH 가 있습니다";
            }
            else
            {
                var (itemFrom, itemTo) = SelectItems(t, inner);
                var innerTables = t.TablesOf(inner.From, inner.FromEnd);
                var left = t.Slice(leftStart, i - 1);
                if (itemFrom > itemTo || HasCommaAt(t, itemFrom, itemTo, inner.Depth))
                {
                    why = en ? "the subquery returns more than one column" : "하위 질의가 열을 여러 개 고릅니다";
                }
                else if (innerTables.Count == 0)
                {
                    why = en ? "the subquery has no table" : "하위 질의에 테이블이 없습니다";
                }
                else
                {
                    item = t.Slice(itemFrom, itemTo);
                    if (itemFrom == itemTo && t.IsName(itemFrom))
                    {
                        var q = innerTables.Count == 1 ? innerTables[0].Qualifier : null;
                        item = q is null ? null : q + "." + item;
                        why = q is null ? (en ? "the subquery column cannot be qualified" : "하위 질의 열을 한정할 수 없습니다") : null;
                    }

                    if (why is null && leftStart == i - 1)
                    {
                        // 한정 안 된 바깥 열: 바깥 블록의 표가 하나면 그 이름으로 한정한다.
                        var outer = t.Enclosing(i);
                        var outerTables = outer is null ? [] : t.TablesOf(outer.From, outer.FromEnd);
                        var oq = outerTables.Count == 1 ? outerTables[0].Qualifier : null;
                        if (oq is null || innerTables.Any(r => string.Equals(r.Qualifier, oq, StringComparison.OrdinalIgnoreCase)))
                        {
                            why = en ? "the outer column cannot be qualified (add a table alias)" : "바깥 열을 한정할 수 없습니다(테이블 별칭을 붙이세요)";
                        }
                        else
                        {
                            left = oq + "." + left;
                        }
                    }

                    if (why is null)
                    {
                        var cond = item + " = " + left;
                        string body;
                        if (inner.Where >= 0)
                        {
                            var w = t.Slice(inner.Where + 1, close - 1);
                            var hasOr = t.SplitAt(inner.Where + 1, close - 1, "OR").Count > 1;
                            body = t.Slice(inner.From, inner.Where) + " " + (hasOr ? "(" + w + ")" : w) + "\n   AND " + cond;
                        }
                        else
                        {
                            body = t.Slice(inner.From, close - 1) + "\n WHERE " + cond;
                        }

                        rewritten = Replace(t.Text, t.Tokens[leftStart].Start, t.Tokens[close].End, "NOT EXISTS (SELECT 1 " + body + ")");
                    }
                }
            }

            var detail = en
                ? "Rewrites NOT IN (subquery) as NOT EXISTS so the optimizer can use an anti-join instead of re-reading the subquery."
                : "NOT IN (하위 질의) 를 NOT EXISTS 로 바꿉니다. 안티 조인이 되어 하위 질의를 행마다 다시 읽지 않습니다.";
            list.Add(Advice(RewriteRule.NotInToNotExists, "not-in-to-not-exists", "NOT IN → NOT EXISTS", "NOT EXISTS",
                Detail(detail, why, en), rewritten, t.LineOf(i)) with
            {
                SemanticsMayChange = true,
                Caution = en
                    ? $"If the subquery column{(item is null ? string.Empty : " (" + item + ")")} can be NULL the results differ (NOT IN returns no rows). Check that the column is NOT NULL."
                    : $"하위 질의 열{(item is null ? string.Empty : "(" + item + ")")}에 NULL 이 있으면 결과가 달라집니다(NOT IN 은 0 행). 열이 NOT NULL 인지 확인하세요.",
            });
        }
    }

    // ---- OR → UNION ALL ---------------------------------------------------------------------------

    private static void OrExpansion(TuningSql t, List<RewriteAdvice> list, bool en)
    {
        var main = t.MainSelect();
        if (main < 0 || t.Block(main) is not { Where: >= 0 } b)
        {
            return;
        }

        var w0 = b.Where + 1;
        var w1 = b.WhereEnd - 1;
        if (w0 > w1)
        {
            return;
        }

        List<(int From, int To)>? disjuncts = null;
        var rest = new List<(int From, int To)>();
        var ors = t.SplitAt(w0, w1, "OR");
        if (ors.Count > 1)
        {
            disjuncts = ors;
        }
        else
        {
            var ands = t.SplitAt(w0, w1, "AND");
            for (var k = 0; k < ands.Count; k++)
            {
                var (s, e) = t.Strip(ands[k].From, ands[k].To);
                var inner = s != ands[k].From ? t.SplitAt(s, e, "OR") : [];
                if (inner.Count > 1)
                {
                    disjuncts = inner;
                    rest.AddRange(ands.Where((_, x) => x != k));
                    break;
                }
            }
        }

        if (disjuncts is null || SameColumnEquality(t, disjuncts))
        {
            return; // OR 가 없거나, 같은 열 등호뿐(IN 목록과 같다)
        }

        string? why = null;
        if (!t.Balanced)
        {
            why = en ? "the parentheses do not balance" : "괄호 짝이 맞지 않습니다";
        }
        else if (t.Depth[main] != 0)
        {
            why = en ? "the query is wrapped in parentheses" : "질의가 괄호로 감싸여 있습니다";
        }
        else if (b.HasSetOperator || b.HasGroupBy || b.HasDistinct || b.HasOrderBy || b.HasConnectBy || b.HasForUpdate || b.HasFetch || b.WhereEnd != t.Count)
        {
            why = en ? "the query has UNION, GROUP BY, DISTINCT, ORDER BY, CONNECT BY or FETCH" : "질의에 UNION·GROUP BY·DISTINCT·ORDER BY·CONNECT BY·FETCH 가 있습니다";
        }
        else if (Enumerable.Range(w0, w1 - w0 + 1).Any(k => t.Is(k, "ROWNUM")))
        {
            why = en ? "the condition uses ROWNUM" : "조건에 ROWNUM 이 있습니다";
        }
        else if (HasAggregate(t, b.Select + 1, b.From - 1))
        {
            why = en ? "the select list has an aggregate" : "SELECT 목록에 집계 함수가 있습니다";
        }
        else if (disjuncts.Count > 4)
        {
            why = en ? "more than four OR branches" : "OR 가지가 넷보다 많습니다";
        }
        else if (disjuncts.Any(d => Complex(t, d.From, d.To)))
        {
            why = en ? "a branch has AND, OR or a subquery" : "가지 안에 AND·OR·하위 질의가 있습니다";
        }

        string? rewritten = null;
        if (why is null)
        {
            var prefix = t.Slice(b.Select, b.Where);
            var with = main > 0 ? t.Slice(0, main - 1) + "\n" : string.Empty;
            var restText = rest.Select(r => t.Slice(r.From, r.To).Trim()).ToList();
            var branches = new List<string>();
            for (var k = 0; k < disjuncts.Count; k++)
            {
                var conds = new List<string>(restText) { "(" + Text(t, disjuncts[k]) + ")" };
                conds.AddRange(disjuncts.Take(k).Select(d => "LNNVL(" + Text(t, d) + ")"));
                branches.Add(prefix + " " + string.Join("\n   AND ", conds));
            }

            rewritten = with + string.Join("\nUNION ALL\n", branches);
        }

        var orToken = Enumerable.Range(w0, w1 - w0 + 1).FirstOrDefault(k => t.Is(k, "OR"), w0);
        var detail = en
            ? "Reads each OR branch separately and joins them with UNION ALL, so each branch can use its own index. LNNVL drops rows already returned by an earlier branch."
            : "OR 로 묶인 조건을 가지마다 따로 읽어 UNION ALL 로 합칩니다. 가지마다 자기 조건의 인덱스를 쓸 수 있고, 앞 가지에서 나온 행은 LNNVL 로 뺍니다.";
        list.Add(Advice(RewriteRule.OrToUnionAll, "or-to-union-all", "OR → UNION ALL", "UNION ALL", Detail(detail, why, en), rewritten, t.LineOf(orToken)));
    }

    private static bool SameColumnEquality(TuningSql t, List<(int From, int To)> parts)
    {
        string? column = null;
        foreach (var p in parts)
        {
            var (s, e) = t.Strip(p.From, p.To);
            var end = t.ColumnRefEnd(s);
            if (end < 0 || !t.Is(end + 1, "=") || end + 1 >= e)
            {
                return false;
            }

            var name = string.Join(".", Enumerable.Range(s, end - s + 1).Where(k => t.IsName(k)).Select(k => TuningSql.Normalize(t.Word(k))));
            if (column is not null && column != name)
            {
                return false;
            }

            column = name;
        }

        return column is not null;
    }

    private static bool Complex(TuningSql t, int from, int to)
    {
        var (s, e) = t.Strip(from, to);
        return t.SplitAt(s, e, "AND").Count > 1 || t.SplitAt(s, e, "OR").Count > 1 || Enumerable.Range(s, e - s + 1).Any(k => t.Is(k, "SELECT"));
    }

    private static string Text(TuningSql t, (int From, int To) part)
    {
        var (s, e) = t.Strip(part.From, part.To);
        return t.Slice(s, e).Trim();
    }
}
