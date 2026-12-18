using Oranda.Language.Lexing;

namespace Oranda.Language.Completion;

/// <summary>
/// 자동완성 문맥 판정 중 별칭 표: 문장 안 FROM·JOIN·UPDATE·INSERT INTO·MERGE 의 테이블 참조에서 별칭 → 객체 이름을 모은다(커서를 감싼 가장 안쪽 괄호가 이긴다).
/// </summary>
internal static partial class CompletionContextAnalyzer
{
    // ---- 별칭 표 -----------------------------------------------------------------------------

    /// <summary>
    /// 문장 안 FROM·JOIN·UPDATE·INSERT INTO·MERGE INTO/USING 의 테이블 참조에서 별칭 → 객체 이름 표를 만든다.
    /// 테이블 이름 자신(<c>EMP</c>, <c>HR.EMP</c>)도 키로 넣는다. 같은 별칭이 여러 번 나오면 커서를 감싼 가장 안쪽 괄호의 것을 쓴다.
    /// </summary>
    private static Dictionary<string, string> CollectAliases(List<Tok> toks, int offset)
    {
        // 괄호 짝
        var close = new int[toks.Count];
        var stack = new Stack<int>();
        for (int i = 0; i < toks.Count; i++)
        {
            close[i] = -1;
            if (toks[i].Upper == "(")
            {
                stack.Push(i);
            }
            else if (toks[i].Upper == ")" && stack.Count > 0)
            {
                close[stack.Pop()] = i;
            }
        }

        var refs = new List<TableRef>();
        var groupStack = new Stack<(int Open, bool FromList)>();
        groupStack.Push((-1, false));
        for (int i = 0; i < toks.Count; i++)
        {
            var t = toks[i];
            if (t.Upper == "(")
            {
                groupStack.Push((i, false));
                continue;
            }

            if (t.Upper == ")")
            {
                if (groupStack.Count > 1)
                {
                    groupStack.Pop();
                }

                continue;
            }

            var (open, fromList) = groupStack.Peek();
            bool parse = false;
            if (t.Kind is TokenKind.Keyword or TokenKind.Identifier)
            {
                if (t.Upper is "FROM" or "JOIN")
                {
                    if (IsTableKeyword(toks, i))
                    {
                        fromList = true;
                        parse = true;
                    }
                }
                else if (IsTableKeyword(toks, i))
                {
                    parse = true;
                }
                else if (FromListEnd.Contains(t.Upper))
                {
                    fromList = false;
                }
            }
            else if (t.Upper == "," && fromList)
            {
                parse = true;
            }

            groupStack.Pop();
            groupStack.Push((open, fromList));
            if (parse && i + 1 < toks.Count)
            {
                int score = ScoreOf(open, close, toks, offset);
                ParseTableRef(toks, i + 1, score, offset, refs);
            }
        }

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var scores = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in refs)
        {
            if (!scores.TryGetValue(r.Alias, out var s) || r.Score > s)
            {
                map[r.Alias] = r.Name;
                scores[r.Alias] = r.Score;
            }
        }

        return map;
    }

    /// <summary>참조가 든 괄호 묶음이 커서를 감싸면 안쪽일수록 큰 점수, 아니면 가장 낮다.</summary>
    private static int ScoreOf(int open, int[] close, List<Tok> toks, int offset)
    {
        if (open < 0)
        {
            return 0;
        }

        int end = close[open] < 0 ? int.MaxValue : toks[close[open]].Start;
        return toks[open].End <= offset && offset <= end ? open + 1 : -1;
    }

    private static void ParseTableRef(List<Tok> toks, int j, int score, int offset, List<TableRef> refs)
    {
        if (!TryReadTableRef(toks, j, offset, out var parts, out var alias, out _))
        {
            return;
        }

        string name = string.Join('.', parts);
        refs.Add(new TableRef(name, name, score));
        if (parts.Count > 1)
        {
            refs.Add(new TableRef(parts[^1], name, score - 1));
        }

        if (alias is { } a)
        {
            refs.Add(new TableRef(a, name, score));
        }
    }

    /// <summary>
    /// <paramref name="j"/> 에서 시작하는 테이블 참조(<c>[스키마.]이름[@링크] [AS] [별칭]</c>)를 읽는다. 부분 질의·키워드·커서가 쓰고 있는 낱말이면 false.
    /// <paramref name="next"/> 는 참조 뒤 첫 토큰 번호.
    /// </summary>
    private static bool TryReadTableRef(List<Tok> toks, int j, int offset, out List<string> parts, out string? alias, out int next)
    {
        parts = [];
        alias = null;
        next = j;
        if (toks[j].Upper == "(")
        {
            return false; // 부분 질의·TABLE(…) — 열을 모른다
        }

        int k = j;
        while (k < toks.Count && toks[k].Kind is TokenKind.Identifier or TokenKind.QuotedIdent or TokenKind.Keyword)
        {
            var t = toks[k];
            if (t.Kind == TokenKind.Keyword && parts.Count == 0 && t.Upper is not ("USER" or "TABLE" or "INDEX"))
            {
                return false;
            }

            // 커서가 지금 쓰고 있는 낱말은 아직 이름이 아니다.
            if (t.Start <= offset && offset <= t.End)
            {
                return false;
            }

            parts.Add(NameOf(t));
            if (k + 1 < toks.Count && toks[k + 1].Upper == "." && k + 2 < toks.Count && toks[k + 1].End == toks[k + 2].Start)
            {
                k += 2;
                continue;
            }

            k++;
            break;
        }

        if (parts.Count == 0)
        {
            return false;
        }

        // @dblink
        if (k < toks.Count && toks[k].Upper == "@")
        {
            k++;
            while (k < toks.Count && (toks[k].Kind is TokenKind.Identifier or TokenKind.QuotedIdent || toks[k].Upper == "."))
            {
                k++;
            }
        }

        if (k < toks.Count && toks[k].Upper == "AS")
        {
            k++;
        }

        if (k < toks.Count && toks[k].Kind is TokenKind.Identifier or TokenKind.QuotedIdent && !AliasStopWords.Contains(toks[k].Upper))
        {
            var a = toks[k];
            if (!(a.Start <= offset && offset <= a.End))
            {
                alias = NameOf(a);
                k++;
            }
        }

        next = k;
        return true;
    }

    /// <summary>토큰 이름(따옴표 없는 이름은 대문자, 따옴표 이름은 그대로).</summary>
    private static string NameOf(Tok t) => t.Upper;
}
