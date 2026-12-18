using Oranda.Core.Language;
using Oranda.Language.Lexing;

namespace Oranda.Language.Completion;

/// <summary>
/// 자동완성 문맥 판정 중 커서가 있는 절 고르기: 절 찾기, 테이블 자리·함수 호출 안, 문맥 종류 판정.
/// </summary>
internal static partial class CompletionContextAnalyzer
{
    // ---- 문맥 판정 ---------------------------------------------------------------------------

    private static int LastIndexBefore(List<Tok> toks, int pos)
    {
        for (int i = toks.Count - 1; i >= 0; i--)
        {
            if (toks[i].End <= pos)
            {
                return i;
            }
        }

        return -1;
    }

    private static string FirstWord(List<Tok> toks) => toks.Count > 0 ? toks[0].Upper : string.Empty;

    /// <summary>같은 괄호 깊이에서 뒤로 걸어 처음 만나는 절 낱말. 괄호를 빠져나가면 "(".</summary>
    private static (string Clause, int Index) FindClause(List<Tok> toks, int from)
    {
        int depth = 0;
        for (int i = from; i >= 0; i--)
        {
            var t = toks[i];
            if (t.Upper == ")")
            {
                depth++;
            }
            else if (t.Upper == "(")
            {
                if (depth == 0)
                {
                    return ("(", i);
                }

                depth--;
            }
            else if (depth == 0 && t.Kind == TokenKind.Keyword && ClauseKeywords.Contains(t.Upper))
            {
                return (t.Upper, i);
            }
            else if (depth == 0 && t.Kind == TokenKind.Identifier && t.Upper is "START" or "DESCRIBE")
            {
                return (t.Upper, i);
            }
        }

        return (string.Empty, -1);
    }

    private static bool IsTableKeyword(List<Tok> toks, int i)
    {
        var t = toks[i];
        if (t.Kind is not (TokenKind.Keyword or TokenKind.Identifier))
        {
            return false;
        }

        switch (t.Upper)
        {
            case "FROM":
                return !InsideFunctionCall(toks, i);
            case "JOIN":
            case "UPDATE":
                return true;
            case "INTO":
                {
                    // INSERT INTO, MERGE INTO, INSERT ALL INTO 만 테이블. SELECT … INTO 변수는 아니다.
                    var p = i > 0 ? toks[i - 1].Upper : string.Empty;
                    return p is "INSERT" or "MERGE" or "ALL" or "FIRST" or ")" || (p != "COLLECT" && FirstWord(toks) is "INSERT" or "MERGE");
                }

            case "USING":
                return FirstWord(toks) == "MERGE" && !(i + 1 < toks.Count && toks[i + 1].Upper == "(");
            case "TABLE":
                return i > 0 && toks[i - 1].Upper is "TRUNCATE" or "LOCK" or "ALTER" or "DROP" or "ANALYZE" or "COMMENT" or "ON";
            case "DESC":
            case "DESCRIBE":
                return i == 0;
            default:
                return false;
        }
    }

    /// <summary><c>EXTRACT(YEAR FROM x)</c>·<c>TRIM(… FROM x)</c> 안의 FROM 인지.</summary>
    private static bool InsideFunctionCall(List<Tok> toks, int i)
    {
        int depth = 0;
        for (int k = i - 1; k >= 0; k--)
        {
            if (toks[k].Upper == ")")
            {
                depth++;
            }
            else if (toks[k].Upper == "(")
            {
                if (depth == 0)
                {
                    return k > 0 && toks[k - 1].Upper is "EXTRACT" or "TRIM";
                }

                depth--;
            }
        }

        return false;
    }

    private static CompletionContextKind Classify(List<Tok> toks, int before)
    {
        if (before < 0)
        {
            return CompletionContextKind.Keyword;
        }

        var p = toks[before];
        if (IsTableKeyword(toks, before))
        {
            return CompletionContextKind.TableOrView;
        }

        // ALTER SESSION SET CURRENT_SCHEMA = |
        if (p.Upper == "=" && before > 0 && toks[before - 1].Upper == "CURRENT_SCHEMA")
        {
            return CompletionContextKind.Schema;
        }

        var (clause, ci) = FindClause(toks, before);
        if (p.Upper == "," && clause is "FROM")
        {
            return CompletionContextKind.TableOrView;
        }

        if (clause is "FROM" or "JOIN" or "UPDATE" or "TABLE" or "DESC" or "DESCRIBE" || (clause == "INTO" && ci >= 0 && IsTableKeyword(toks, ci)))
        {
            return CompletionContextKind.Keyword; // 테이블 이름·별칭 뒤
        }

        if (clause is "BEGIN" or "DECLARE" or "LOOP" or "EXCEPTION" || clause.Length == 0)
        {
            // PL/SQL 문 시작 또는 문장 시작. 식 안(연산자 뒤)이면 열.
            return IsExpressionStart(p) ? CompletionContextKind.Column : CompletionContextKind.Keyword;
        }

        // 식 자리: 연산자·쉼표·여는 괄호·식 낱말 뒤면 열, 완성된 식 뒤면 키워드(별칭·다음 절).
        return IsExpressionStart(p) ? CompletionContextKind.Column : CompletionContextKind.Keyword;
    }

    private static bool IsExpressionStart(Tok p) => p.Kind switch
    {
        TokenKind.Operator => true,
        TokenKind.Punct => p.Upper is "," or "(",
        TokenKind.Keyword => ExpressionClauses.Contains(p.Upper) || p.Upper is "THEN" or "ELSE" or "WHEN",
        TokenKind.Identifier => p.Upper is "PRIOR",
        _ => false,
    };

    private static CompletionContextKind ClassifyQualified(List<Tok> toks, int before, string qualifier, Dictionary<string, string> aliases)
    {
        // 점 앞 이름 사슬의 앞 토큰을 본다(FROM hr.| → 스키마 안 객체).
        if (before >= 0 && (IsTableKeyword(toks, before) || (toks[before].Upper == "," && FindClause(toks, before).Clause == "FROM")))
        {
            return CompletionContextKind.TableOrView;
        }

        if (aliases.ContainsKey(qualifier))
        {
            return CompletionContextKind.Column;
        }

        return CompletionContextKind.PackageMember;
    }
}
