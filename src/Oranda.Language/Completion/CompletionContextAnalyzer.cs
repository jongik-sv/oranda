using System.Collections.Frozen;
using Oranda.Core.Language;
using Oranda.Core.Text;
using Oranda.Language.Lexing;

namespace Oranda.Language.Completion;

/// <summary>
/// L1(렉서 토큰) 기반 자동완성 문맥 판정(TRD 4.5). 커서가 속한 문장(<c>;</c>·단독 <c>/</c> 줄 사이)만 렉싱하고,
/// 커서 앞 토큰으로 절(FROM 뒤 테이블, <c>별칭.</c> 뒤 열, <c>스키마.</c>·<c>패키지.</c> 뒤 객체·멤버, 힌트 주석 안)을 고른다.
/// 별칭 표는 문장 전체(커서 뒤 FROM 포함)에서 모은다. L2(ANTLR) 결과로 다듬는 자리는 <see cref="LanguageService"/> 의 partial 메서드다.
/// </summary>
internal static partial class CompletionContextAnalyzer
{
    /// <summary>FROM 목록에서 별칭으로 보지 않는 낱말(렉서가 식별자로 내는 것 포함).</summary>
    private static readonly FrozenSet<string> AliasStopWords = new[]
    {
        "WHERE", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "NATURAL", "ON", "USING", "GROUP", "ORDER",
        "HAVING", "CONNECT", "START", "UNION", "INTERSECT", "MINUS", "EXCEPT", "MODEL", "WINDOW", "FETCH", "OFFSET", "FOR",
        "PARTITION", "SUBPARTITION", "SAMPLE", "PIVOT", "UNPIVOT", "AS", "SET", "VALUES", "RETURNING", "RETURN", "LOG",
        "WHEN", "THEN", "SELECT", "FROM", "INTO", "WITH", "LATERAL", "APPLY", "VERSIONS", "QUALIFY", "LIMIT", "AND", "OR",
        "NOT", "IS", "IN", "DEFAULT", "BULK", "COLLECT", "SEED",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>FROM 목록을 끝내는 낱말.</summary>
    private static readonly FrozenSet<string> FromListEnd = new[]
    {
        "WHERE", "ON", "USING", "GROUP", "ORDER", "HAVING", "CONNECT", "START", "UNION", "INTERSECT", "MINUS", "EXCEPT",
        "MODEL", "WINDOW", "FETCH", "OFFSET", "SELECT", "RETURNING", "SET", "VALUES", "QUALIFY", "LIMIT", "FOR",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>뒤에 열·식이 오는 절 낱말.</summary>
    private static readonly FrozenSet<string> ExpressionClauses = new[]
    {
        "SELECT", "WHERE", "ON", "BY", "HAVING", "SET", "VALUES", "RETURNING", "WITH", "WHEN", "THEN", "ELSE", "AND", "OR",
        "NOT", "DISTINCT", "UNIQUE", "ALL", "CASE", "IN", "LIKE", "BETWEEN", "IS", "PRIOR", "EXISTS", "ANY", "SOME", "RETURN",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>뒤로 걸어가며 만나면 멈추는 절 시작 낱말.</summary>
    private static readonly FrozenSet<string> ClauseKeywords = new[]
    {
        "SELECT", "FROM", "JOIN", "WHERE", "ON", "BY", "HAVING", "SET", "INTO", "UPDATE", "VALUES", "USING", "RETURNING",
        "DELETE", "INSERT", "MERGE", "TABLE", "BEGIN", "DECLARE", "LOOP", "THEN", "ELSE", "IS", "AS", "WITH", "START",
        "DESC", "DESCRIBE", "TRUNCATE", "EXCEPTION",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>별칭으로 쓸 수 없는 낱말인가(렉서 키워드·FROM 목록에서 별칭으로 보지 않는 낱말).</summary>
    internal static bool IsReservedAlias(string word) => SqlLexer.IsKeyword(word) || AliasStopWords.Contains(word);

    private readonly record struct Tok(int Start, int End, TokenKind Kind, string Upper);

    private readonly record struct TableRef(string Alias, string Name, int Score);

    public static CompletionContext Analyze(string text, int offset)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (offset < 0 || offset > text.Length)
        {
            return CompletionContext.None;
        }

        var all = CollectStatementTokens(text, offset);

        // 1) 주석·문자열·힌트 안인지
        foreach (var t in all)
        {
            if (t.Start >= offset)
            {
                break;
            }

            if (t.Kind is TokenKind.Comment or TokenKind.StringLiteral or TokenKind.QuotedIdent or TokenKind.Hint && IsInside(text, t, offset))
            {
                return t.Kind == TokenKind.Hint ? HintContext(text, t, offset) : CompletionContext.None;
            }
        }

        // 2) 커서 앞 낱말(접두어)과 점 앞 이름(한정자)
        int prefixStart = offset;
        while (prefixStart > 0 && IsIdentPart(text[prefixStart - 1]))
        {
            prefixStart--;
        }

        if (prefixStart < offset && !char.IsLetter(text[prefixStart]))
        {
            return CompletionContext.None; // 숫자
        }

        if (prefixStart > 0 && text[prefixStart - 1] is ':' or '&')
        {
            return CompletionContext.None; // 바인드·치환 변수
        }

        string prefix = text[prefixStart..offset];
        var range = new TextRange(prefixStart, offset - prefixStart);
        int nameStart = prefixStart;
        string? qualifier = null;
        if (prefixStart > 0 && text[prefixStart - 1] == '.')
        {
            if (prefixStart > 1 && text[prefixStart - 2] == '.')
            {
                return CompletionContext.None; // 범위 연산자 ..
            }

            qualifier = ReadQualifier(text, prefixStart - 1, out nameStart);
            if (qualifier is null)
            {
                return CompletionContext.None;
            }
        }

        var toks = new List<Tok>(all.Count);
        foreach (var t in all)
        {
            if (t.Kind is not (TokenKind.Comment or TokenKind.Hint))
            {
                toks.Add(t);
            }
        }

        var aliases = CollectAliases(toks, offset);
        int before = LastIndexBefore(toks, nameStart);
        var kind = qualifier is null
            ? Classify(toks, before)
            : ClassifyQualified(toks, before, qualifier, aliases);

        var join = qualifier is null && kind is CompletionContextKind.TableOrView or CompletionContextKind.Column
            ? JoinContext(toks, before, offset, kind)
            : null;
        return new CompletionContext(kind, prefix, range) { Qualifier = qualifier, Aliases = aliases, Join = join };
    }

    // ---- 문장 토큰 ---------------------------------------------------------------------------

    /// <summary>커서가 든 문장의 토큰. 커서 앞 <c>;</c>·<c>/</c> 줄에서 버리고, 커서 뒤 첫 끝 표지에서 멈춘다.</summary>
    private static List<Tok> CollectStatementTokens(string text, int offset)
    {
        // 문서 앞쪽 문장의 토큰은 곧 버려지므로 이름 문자열은 마지막에 남은 문장 토큰만 만든다.
        var raw = new List<Token>();
        var line = new List<Token>();
        int state = SqlLexer.Normal, pos = RestartPoint(text, offset);
        while (pos <= text.Length)
        {
            int nl = text.IndexOf('\n', pos);
            int end = nl < 0 ? text.Length : nl;
            if (state == SqlLexer.Normal)
            {
                var trimmed = text.AsSpan(pos, end - pos).Trim();
                if (trimmed.Length == 1 && trimmed[0] == '/')
                {
                    if (pos > offset)
                    {
                        break;
                    }

                    raw.Clear();
                    if (nl < 0)
                    {
                        break;
                    }

                    pos = nl + 1;
                    continue;
                }
            }

            line.Clear();
            state = SqlLexer.LexLine(text.AsSpan(pos, end - pos), state, line);
            foreach (var lt in line)
            {
                var t = lt with { Start = lt.Start + pos };
                if (t.Kind == TokenKind.Punct && text[t.Start] == ';')
                {
                    if (t.End <= offset)
                    {
                        raw.Clear();
                        continue;
                    }

                    return Named(text, raw);
                }

                raw.Add(t);
            }

            if (nl < 0)
            {
                break;
            }

            pos = nl + 1;
        }

        return Named(text, raw);
    }

    /// <summary>
    /// 렉싱을 시작할 줄. 커서 줄 위로 올라가며 <c>;</c> 로 끝나는 줄이나 단독 <c>/</c> 줄을 찾아 그 다음 줄에서 시작한다
    /// (1만 줄 문서에서 문서 전체를 렉싱하지 않기 위해). 여러 줄 문자열·블록 주석 안의 줄이 <c>;</c> 로 끝나면 잘못 짚을 수 있다 — L2 가 바로잡는 자리.
    /// </summary>
    private static int RestartPoint(string text, int offset)
    {
        int pos = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
        while (pos > 0)
        {
            int prevEnd = pos - 1; // 줄바꿈 위치
            int prevStart = prevEnd == 0 ? 0 : text.LastIndexOf('\n', prevEnd - 1) + 1;
            var prev = text.AsSpan(prevStart, prevEnd - prevStart).Trim();
            if (prev.Length > 0 && (prev[^1] == ';' || (prev.Length == 1 && prev[0] == '/')))
            {
                return pos;
            }

            pos = prevStart;
        }

        return 0;
    }

    private static List<Tok> Named(string text, List<Token> raw)
    {
        var toks = new List<Tok>(raw.Count);
        foreach (var t in raw)
        {
            string upper = t.Kind switch
            {
                TokenKind.Identifier or TokenKind.Keyword => text.Substring(t.Start, t.Length).ToUpperInvariant(),
                TokenKind.Punct or TokenKind.Operator => text.Substring(t.Start, t.Length),
                TokenKind.QuotedIdent => text.Substring(t.Start, t.Length).Trim('"'),
                _ => string.Empty,
            };
            toks.Add(new Tok(t.Start, t.End, t.Kind, upper));
        }

        return toks;
    }

    private static bool IsInside(string text, Tok t, int offset)
    {
        if (offset <= t.Start)
        {
            return false;
        }

        if (offset < t.End)
        {
            return true;
        }

        // 끝 위치: 닫히지 않은 주석·문자열이면 안쪽.
        var s = text.AsSpan(t.Start, t.End - t.Start);
        return t.Kind switch
        {
            TokenKind.Comment when s.StartsWith("--") => true,
            TokenKind.Comment or TokenKind.Hint => !(s.Length >= 4 && s.EndsWith("*/")),
            TokenKind.QuotedIdent => !(s.Length >= 2 && s[^1] == '"'),
            _ => !(s.Length >= 2 && s[^1] == '\'' || s.Length >= 3 && s[^1] == '\'' && s[0] is 'q' or 'Q' or 'n' or 'N'),
        };
    }

    private static bool IsClosedString(ReadOnlySpan<char> s)
    {
        if (s.Length > 0 && s[0] is 'n' or 'N')
        {
            s = s[1..];
        }

        if (s.Length > 0 && s[0] is 'q' or 'Q')
        {
            return s.Length >= 5 && s[^1] == '\'';
        }

        return s.Length >= 2 && s[^1] == '\'';
    }

    private static CompletionContext HintContext(string text, Tok hint, int offset)
    {
        int bodyStart = hint.Start + 3; // "/*+"
        if (offset < bodyStart)
        {
            return CompletionContext.None;
        }

        int start = offset;
        while (start > bodyStart && IsIdentPart(text[start - 1]))
        {
            start--;
        }

        // 괄호 안(테이블·인덱스 인자)은 힌트 이름이 아니다.
        int depth = 0;
        for (int i = bodyStart; i < start; i++)
        {
            if (text[i] == '(')
            {
                depth++;
            }
            else if (text[i] == ')' && depth > 0)
            {
                depth--;
            }
        }

        if (depth > 0)
        {
            return CompletionContext.None;
        }

        return new CompletionContext(CompletionContextKind.Hint, text[start..offset], new TextRange(start, offset - start));
    }

    // ---- 한정자 ------------------------------------------------------------------------------

    /// <summary><paramref name="dot"/> 위치의 점 앞 이름 사슬(<c>a.b</c>). 이름은 정규화(따옴표 없으면 대문자).</summary>
    private static string? ReadQualifier(string text, int dot, out int start)
    {
        var parts = new List<string>();
        int i = dot;
        start = dot;
        while (i >= 0 && text[i] == '.')
        {
            int end = i;
            int j = end;
            string part;
            if (j > 0 && text[j - 1] == '"')
            {
                int open = text.LastIndexOf('"', j - 2 < 0 ? 0 : j - 2);
                if (open < 0 || open == j - 1)
                {
                    break;
                }

                part = text[(open + 1)..(j - 1)];
                j = open;
            }
            else
            {
                while (j > 0 && IsIdentPart(text[j - 1]))
                {
                    j--;
                }

                if (j == end || !char.IsLetter(text[j]))
                {
                    break;
                }

                part = text[j..end].ToUpperInvariant();
            }

            parts.Insert(0, part);
            start = j;
            i = j - 1;
        }

        return parts.Count == 0 ? null : string.Join('.', parts);
    }

    private static bool IsIdentPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '#';
}
