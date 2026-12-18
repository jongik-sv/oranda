using Oranda.Language.Lexing;

namespace Oranda.Language.Tuning;

/// <summary>
/// 재작성 규칙 중 SELECT 목록: 스칼라 하위 질의 → 바깥 조인, SELECT *.
/// </summary>
public static partial class RewriteAdvisor
{
    // ---- 스칼라 하위 질의 → 바깥 조인 -------------------------------------------------------------

    private static void ScalarSubquery(TuningSql t, List<RewriteAdvice> list, bool en)
    {
        var main = t.MainSelect();
        if (main < 0 || t.Block(main) is not { } b)
        {
            return;
        }

        for (var k = b.Select + 1; k < b.From; k++)
        {
            if (t.Depth[k] != b.Depth || !t.IsPunct(k, '(') || !t.Is(k + 1, "SELECT") || t.Partner[k] < 0)
            {
                continue;
            }

            var close = t.Partner[k];
            var inner = t.Block(k + 1);
            string? why = null, rewritten = null, table = null;
            if (!t.Balanced)
            {
                why = en ? "the parentheses do not balance" : "괄호 짝이 맞지 않습니다";
            }
            else if (inner is null || inner.Limit != close)
            {
                why = en ? "the subquery shape is not recognised" : "하위 질의 모양을 알 수 없습니다";
            }
            else if (inner.HasSetOperator || inner.HasGroupBy || inner.HasConnectBy || inner.HasOrderBy || inner.HasFetch || inner.HasDistinct)
            {
                why = en ? "the subquery has UNION, GROUP BY, DISTINCT, ORDER BY or FETCH" : "하위 질의에 UNION·GROUP BY·DISTINCT·ORDER BY·FETCH 가 있습니다";
            }
            else
            {
                var (itemFrom, itemTo) = SelectItems(t, inner);
                var innerTables = t.TablesOf(inner.From, inner.FromEnd);
                var outerTables = t.TablesOf(b.From, b.FromEnd);
                var itemEnd = ItemExpressionEnd(t, itemFrom, itemTo, inner.Depth);
                table = innerTables.Count > 0 ? innerTables[0].Name : null;
                if (itemFrom > itemTo || HasCommaAt(t, itemFrom, itemTo, inner.Depth))
                {
                    why = en ? "the subquery returns more than one column" : "하위 질의가 열을 여러 개 고릅니다";
                }
                else if (HasAggregate(t, itemFrom, itemTo))
                {
                    why = en ? "the subquery aggregates (a join would need GROUP BY)" : "하위 질의가 집계합니다(조인으로 바꾸면 GROUP BY 가 필요합니다)";
                }
                else if (innerTables.Count != 1 || innerTables[0].Name is null || HasCommaAt(t, inner.From + 1, inner.FromEnd - 1, inner.Depth)
                    || Enumerable.Range(inner.From + 1, Math.Max(0, inner.FromEnd - inner.From - 1)).Any(x => t.Depth[x] == inner.Depth && t.Is(x, "JOIN")))
                {
                    why = en ? "the subquery reads more than one table" : "하위 질의가 테이블을 여럿 읽습니다";
                }
                else if (innerTables[0].Alias is null)
                {
                    why = en ? "the subquery table has no alias" : "하위 질의 테이블에 별칭이 없습니다";
                }
                else if (inner.Where < 0)
                {
                    why = en ? "there is no correlation condition" : "상관 조건이 없습니다";
                }
                else if (outerTables.Any(o => string.Equals(o.Qualifier, innerTables[0].Alias, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(o.Name, innerTables[0].Alias, StringComparison.OrdinalIgnoreCase)))
                {
                    why = en ? "the subquery alias is also used outside" : "하위 질의 별칭을 바깥에서도 씁니다";
                }
                else if ((BareName(t, itemFrom, itemEnd) ?? BareName(t, inner.Where + 1, close - 1)) is { } bare)
                {
                    why = en ? $"the column {bare} is not qualified, so its table is unknown" : $"한정하지 않은 열({bare})이 있어 어느 테이블 열인지 모릅니다";
                }
                else
                {
                    var alias = innerTables[0].Alias!;
                    var tableText = t.Slice(innerTables[0].First, innerTables[0].Last);
                    var whereText = t.Slice(inner.Where + 1, close - 1).Trim();
                    var comma = HasCommaAt(t, b.From + 1, b.FromEnd - 1, b.Depth);
                    var innerOr = t.SplitAt(inner.Where + 1, close - 1, "OR").Count > 1;
                    if (comma && innerOr)
                    {
                        why = en ? "comma joins with an OR condition cannot take (+)" : "쉼표 조인에 OR 조건이라 (+) 를 붙일 수 없습니다";
                    }
                    else
                    {
                        var edits = new List<(int Start, int End, string With)>
                        {
                            (t.Tokens[k].Start, t.Tokens[close].End, t.Slice(itemFrom, itemEnd)),
                        };
                        var fromTail = t.Tokens[b.FromEnd - 1].End;
                        if (!comma)
                        {
                            edits.Add((fromTail, fromTail, "\n  LEFT JOIN " + tableText + " ON " + whereText));
                        }
                        else
                        {
                            var plus = OuterJoinMarks(t, inner.Where + 1, close - 1, alias);
                            edits.Add((fromTail, fromTail, ", " + tableText));
                            if (b.Where >= 0)
                            {
                                var ws = t.Tokens[b.Where + 1].Start;
                                var we = t.Tokens[b.WhereEnd - 1].End;
                                var outerOr = t.SplitAt(b.Where + 1, b.WhereEnd - 1, "OR").Count > 1;
                                var outerWhere = t.Text[ws..we];
                                edits.Add((ws, we, (outerOr ? "(" + outerWhere + ")" : outerWhere) + "\n   AND " + plus));
                            }
                            else
                            {
                                edits.Add((fromTail, fromTail, "\n WHERE " + plus));
                            }
                        }

                        rewritten = Apply(t.Text, edits);
                    }
                }
            }

            var detail = en
                ? "A scalar subquery in the select list runs once per outer row (slow when its cache misses). An outer join reads it in one pass."
                : "SELECT 목록의 스칼라 하위 질의는 바깥 행마다 한 번씩 돕니다(캐시가 안 맞으면 느립니다). 바깥 조인으로 바꾸면 한 번에 읽습니다.";
            list.Add(Advice(RewriteRule.ScalarSubqueryToJoin, "scalar-subquery-to-join",
                (en ? "Scalar subquery → join" : "스칼라 하위 질의 → 조인") + (table is null ? string.Empty : " · " + table),
                en ? "outer join" : "바깥 조인", Detail(detail, why, en), rewritten, t.LineOf(k)) with
            {
                SemanticsMayChange = true,
                Caution = en
                    ? "If the join column is not unique the join returns more rows (the scalar subquery would raise ORA-01427)."
                    : "조인 열이 유일하지 않으면 행이 늘어납니다(스칼라 하위 질의였다면 ORA-01427 오류).",
            });
        }
    }

    // ---- SELECT * --------------------------------------------------------------------------------

    private static void SelectStar(TuningSql t, List<RewriteAdvice> list, bool en)
    {
        for (var s = 0; s < t.Count; s++)
        {
            if (!t.Is(s, "SELECT") || (t.IsPunct(s - 1, '(') && t.Is(s - 2, "EXISTS")) || t.Block(s) is not { } b)
            {
                continue;
            }

            for (var k = s + 1; k < b.From; k++)
            {
                if (t.Depth[k] != b.Depth || !t.Is(k, "*"))
                {
                    continue;
                }

                var prev = k - 1;
                if (t.Is(prev, "SELECT") || t.Is(prev, "DISTINCT") || t.Is(prev, "UNIQUE") || t.Is(prev, "ALL") || t.IsPunct(prev, ',') || t.IsPunct(prev, '.')
                    || t.Kind(prev) == TokenKind.Hint)
                {
                    var detail = en
                        ? "Selecting only the needed columns reads and sends less, and may let an index answer alone. The result shape also changes when the table gains columns."
                        : "필요한 열만 고르면 읽는 양·전송량이 줄고 인덱스만으로 답할 수도 있습니다. 테이블에 열이 늘면 결과 모양도 바뀝니다.";
                    detail += en
                        ? " Only listing the columns runs the same plan, so there is nothing to benchmark — pick just the columns you need."
                        : " 열 목록을 펼치기만 해서는 같은 계획이라 벤치마크할 것이 없습니다 — 필요한 열만 고르세요.";
                    list.Add(Advice(RewriteRule.SelectStar, "select-star", en ? "SELECT * warning" : "SELECT * 경고", string.Empty, detail, null, t.LineOf(k)) with
                    {
                        NoRewriteReason = en ? "Same speed if expanded — pick needed columns" : "바꿔도 성능 같음 — 필요한 열만 고르세요",
                    });
                    break;
                }
            }
        }
    }
}
