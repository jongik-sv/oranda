using Oranda.Core.Tuning;
using Oranda.Language.Lexing;

namespace Oranda.Language.Tuning;

/// <summary>
/// 재작성 규칙들이 같이 쓰는 도우미: 제안 만들기, 토큰으로 SELECT 항목·조건·열 참조 찾기, 날짜 리터럴, 문자 열 고치기.
/// </summary>
public static partial class RewriteAdvisor
{
    // ---- 도우미 -----------------------------------------------------------------------------------

    private static RewriteAdvice Advice(RewriteRule rule, string id, string title, string label, string detail, string? sql, int? line) =>
        new(new RewriteCandidate(id, detail, sql ?? string.Empty), rule) { Title = title, ShortLabel = label, Line = line };

    private static string Detail(string detail, string? why, bool en) =>
        why is null ? detail : detail + (en ? " Not rewritten automatically: " : " 자동으로 바꾸지 못했습니다: ") + why + ".";

    /// <summary>SELECT 목록(힌트·DISTINCT 뺀) 토큰 범위.</summary>
    private static (int From, int To) SelectItems(TuningSql t, SelectBlock b)
    {
        var from = b.Select + 1;
        if (from < t.Count && t.Kind(from) == TokenKind.Hint)
        {
            from++;
        }

        if (t.Is(from, "DISTINCT") || t.Is(from, "UNIQUE") || t.Is(from, "ALL"))
        {
            from++;
        }

        return (from, b.From - 1);
    }

    private static bool HasCommaAt(TuningSql t, int from, int to, int depth) =>
        Enumerable.Range(from, Math.Max(0, to - from + 1)).Any(k => t.Depth[k] == depth && t.IsPunct(k, ','));

    private static bool HasAggregate(TuningSql t, int from, int to) =>
        Enumerable.Range(from, Math.Max(0, to - from + 1)).Any(k => t.Kind(k) == TokenKind.Identifier && Aggregates.Contains(t.Word(k)) && t.IsPunct(k + 1, '('));

    /// <summary>항목의 별칭(<c>AS x</c>·끝 이름)을 뺀 식의 끝.</summary>
    private static int ItemExpressionEnd(TuningSql t, int from, int to, int depth)
    {
        for (var k = from; k <= to; k++)
        {
            if (t.Depth[k] == depth && t.Is(k, "AS"))
            {
                return k - 1;
            }
        }

        return to > from && t.IsName(to) && !t.IsPunct(to - 1, '.') && (t.IsName(to - 1) || t.IsPunct(to - 1, ')')) ? to - 1 : to;
    }

    /// <summary>한정하지 않은 열 이름(함수·의사 열·별칭 앞뒤 점 제외). 없으면 null.</summary>
    private static string? BareName(TuningSql t, int from, int to)
    {
        for (var k = from; k <= to; k++)
        {
            if (t.Kind(k) != TokenKind.Identifier && t.Kind(k) != TokenKind.QuotedIdent)
            {
                continue;
            }

            if (t.IsPunct(k - 1, '.') || t.IsPunct(k + 1, '.') || t.IsPunct(k + 1, '(') || PlanPredicates.PseudoColumns.Contains(t.Word(k)))
            {
                continue;
            }

            return t.Word(k);
        }

        return null;
    }

    /// <summary>조건 글에서 <paramref name="alias"/>.열 뒤마다 (+) 를 붙인다.</summary>
    private static string OuterJoinMarks(TuningSql t, int from, int to, string alias)
    {
        var edits = new List<(int Start, int End, string With)>();
        for (var k = from; k + 2 <= to; k++)
        {
            if (t.IsName(k) && string.Equals(t.Word(k), alias, StringComparison.OrdinalIgnoreCase) && t.IsPunct(k + 1, '.') && t.IsName(k + 2) && !t.IsPunct(k + 3, '('))
            {
                edits.Add((t.Tokens[k + 2].End, t.Tokens[k + 2].End, "(+)"));
            }
        }

        var start = t.Tokens[from].Start;
        var text = t.Text[start..t.Tokens[to].End];
        return Apply(text, edits.Select(e => (e.Start - start, e.End - start, e.With)).ToList()).Trim();
    }

    /// <summary>열 참조가 <paramref name="end"/> 에서 끝나면 그 첫 토큰. 아니면 -1.</summary>
    private static int ColumnRefStart(TuningSql t, int end)
    {
        if (!t.IsName(end))
        {
            return -1;
        }

        var start = end;
        while (t.IsPunct(start - 1, '.') && t.IsName(start - 2))
        {
            start -= 2;
        }

        return t.IsPunct(start - 1, '.') ? -1 : start;
    }

    /// <summary><paramref name="k"/> 가 조건 하나의 앞 경계(WHERE·AND·OR·ON·( 등)인가.</summary>
    private static bool IsConditionStart(TuningSql t, int k) =>
        k < 0 || t.IsPunct(k, '(') || t.Is(k, "WHERE") || t.Is(k, "AND") || t.Is(k, "OR") || t.Is(k, "ON") || t.Is(k, "HAVING") || t.Is(k, "NOT") || t.Is(k, "WHEN");

    /// <summary>
    /// 토큰 <paramref name="i"/> 가 조건(WHERE·ON·HAVING·AND·OR 뒤) 안에 있는가. SELECT 목록·ORDER BY·GROUP BY·SET 은 아니다.
    /// </summary>
    private static bool InPredicate(TuningSql t, int i)
    {
        var d = t.Depth[i];
        for (var k = i - 1; k >= 0; k--)
        {
            if (t.Depth[k] > d)
            {
                continue;
            }

            if (t.Depth[k] < d)
            {
                d = t.Depth[k];
                continue;
            }

            if (t.Is(k, "WHERE") || t.Is(k, "ON") || t.Is(k, "HAVING") || t.Is(k, "AND") || t.Is(k, "OR"))
            {
                return true;
            }

            if (t.Is(k, "SELECT") || t.Is(k, "BY") || t.Is(k, "SET") || t.Is(k, "THEN") || t.Is(k, "ELSE") || t.Is(k, "WHEN") || t.Is(k, "INTO")
                || t.Is(k, "VALUES") || t.Is(k, "FROM") || t.Is(k, "RETURNING"))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>비교 오른쪽 식의 끝(같은 깊이의 AND·OR·절 낱말·쉼표·닫는 괄호 앞).</summary>
    private static int ConditionEnd(TuningSql t, int from, int depth)
    {
        var k = from;
        for (; k < t.Count; k++)
        {
            if (t.Depth[k] < depth)
            {
                break;
            }

            if (t.Depth[k] == depth && (t.Is(k, "AND") || t.Is(k, "OR") || t.IsPunct(k, ',') || t.IsPunct(k, ')') || t.IsPunct(k, ';')
                || t.Is(k, "GROUP") || t.Is(k, "ORDER") || t.Is(k, "HAVING") || t.Is(k, "UNION") || t.Is(k, "MINUS") || t.Is(k, "INTERSECT")
                || t.Is(k, "CONNECT") || t.Is(k, "START") || t.Is(k, "FETCH") || t.Is(k, "FOR") || t.Is(k, "THEN") || t.Is(k, "JOIN")
                || t.Is(k, "LEFT") || t.Is(k, "RIGHT") || t.Is(k, "INNER") || t.Is(k, "FULL") || t.Is(k, "CROSS") || t.Is(k, "WHERE")))
            {
                break;
            }
        }

        return k - 1;
    }

    /// <summary>TO_CHAR 날짜 형식이 하루·한 달·한 해를 뜻하면 다음 경계 식(<c>{0}</c> = 아래 경계)과 필요한 TRUNC 단위. 시각이 든 형식·모르는 형식이면 null.</summary>
    private static (string High, string? TruncUnit)? DateFormatStep(string formatLiteral) => PlainLiteral(formatLiteral)?.ToUpperInvariant() switch
    {
        "YYYYMMDD" or "YYYY-MM-DD" or "YYYY/MM/DD" or "YYYY.MM.DD" => ("{0} + 1", null),
        "YYYYMM" or "YYYY-MM" or "YYYY/MM" or "YYYY.MM" => ("ADD_MONTHS({0}, 1)", null),
        // TO_DATE('2026', 'YYYY') 는 그해 「이번 달」 1 일이라 해 첫날로 자른다.
        "YYYY" => ("ADD_MONTHS({0}, 12)", "'YYYY'"),
        _ => null,
    };

    /// <summary>리터럴 값이 형식과 같은 길이의 숫자·구분자 글인가(그래야 TO_DATE 가 같은 날을 만든다).</summary>
    private static bool LiteralFits(string literal, string formatLiteral) =>
        PlainLiteral(literal) is { } v && PlainLiteral(formatLiteral) is { } f && v.Length == f.Length
        && v.Zip(f).All(p => char.IsAsciiLetter(p.Second) ? char.IsAsciiDigit(p.First) : p.First == p.Second);

    /// <summary><c>'abc'</c> 의 안쪽. 따옴표가 겹친 글·q''·N'' 이면 null.</summary>
    private static string? PlainLiteral(string literal) =>
        literal.Length >= 2 && literal[0] == '\'' && literal[^1] == '\'' && literal.IndexOf('\'', 1, literal.Length - 2) < 0 ? literal[1..^1] : null;

    /// <summary>
    /// 문자형 열 <paramref name="column"/>(별칭 <paramref name="alias"/>)을 숫자와 비교하는 조건의 값 쪽 고침:
    /// <c>열 = 123</c>·<c>123 = 열</c>·<c>열 IN (1, 2)</c> 의 정수 리터럴은 <c>'123'</c>, 바인드는 <c>TO_CHAR(:b)</c>.
    /// 크기 비교(&lt; &gt;)·식 안의 열처럼 확실하지 않은 쓰임이 하나라도 있으면 빈 목록(반쯤 바꾸지 않는다).
    /// </summary>
    private static List<(int Start, int End, string With)> CharColumnEdits(TuningSql t, string? alias, string column)
    {
        var edits = new List<(int Start, int End, string With)>();
        if (!t.Balanced)
        {
            return edits;
        }

        string? Fix(int k) => k < 0 || k >= t.Count ? null : t.Kind(k) switch
        {
            TokenKind.Number when t.Word(k).All(char.IsAsciiDigit) => "'" + t.Word(k) + "'",
            TokenKind.Bind => "TO_CHAR(" + t.Word(k) + ")",
            _ => null,
        };

        for (var k = 0; k < t.Count; k++)
        {
            var end = t.ColumnRefEnd(k);
            if (end < 0 || t.IsPunct(k - 1, '.') || TuningSql.Normalize(t.Word(end)) != column || !InPredicate(t, k))
            {
                continue;
            }

            if (end > k && alias is not null && TuningSql.Normalize(t.Word(end - 2)) != alias)
            {
                continue;
            }

            if (t.Is(end + 1, "=") && ConditionEnd(t, end + 2, t.Depth[k]) == end + 2 && Fix(end + 2) is { } right)
            {
                edits.Add((t.Tokens[end + 2].Start, t.Tokens[end + 2].End, right));
            }
            else if (t.Is(k - 1, "=") && IsConditionStart(t, k - 3) && ConditionEnd(t, k, t.Depth[k]) == end && Fix(k - 2) is { } left)
            {
                edits.Add((t.Tokens[k - 2].Start, t.Tokens[k - 2].End, left));
            }
            else if (t.Is(end + 1, "IN") && t.IsPunct(end + 2, '(') && t.Partner[end + 2] > end + 3)
            {
                var close = t.Partner[end + 2];
                for (var v = end + 3; v < close; v += 2)
                {
                    if (Fix(v) is not { } item || !(t.IsPunct(v + 1, ',') || v + 1 == close))
                    {
                        return [];
                    }

                    edits.Add((t.Tokens[v].Start, t.Tokens[v].End, item));
                }

                k = close;
            }
            else
            {
                return []; // 크기 비교·식 안의 열·하위 질의: 문자 비교로 바꾸면 뜻이 달라질 수 있다
            }
        }

        return edits;
    }

    private static string Replace(string text, int start, int end, string with) => text[..start] + with + text[end..];

    /// <summary>겹치지 않는 고침 여럿을 뒤에서부터 적용한다.</summary>
    private static string Apply(string text, List<(int Start, int End, string With)> edits)
    {
        foreach (var e in edits.OrderByDescending(e => e.Start).ThenByDescending(e => e.End))
        {
            text = Replace(text, e.Start, e.End, e.With);
        }

        return text;
    }
}
