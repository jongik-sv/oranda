using Oranda.Core.Language;
using Oranda.Language.Lexing;

namespace Oranda.Language.Completion;

/// <summary>
/// 자동완성 문맥 판정 중 조인 자리: JOIN·FROM 목록 뒤 테이블 자리, ON 뒤 열 자리.
/// </summary>
internal static partial class CompletionContextAnalyzer
{
    // ---- 조인 자리 -----------------------------------------------------------------------------

    /// <summary>
    /// 조인 자리 문맥: 테이블 자리면 바로 앞이 <c>JOIN</c>(앞에 CROSS·NATURAL 이 있으면 목록) 또는 FROM 목록의 쉼표, 열 자리면 바로 앞이 <c>ON</c>.
    /// 테이블 참조는 커서가 든 질의 단계(같은 괄호 깊이, 가장 가까운 SELECT 뒤)에서 커서 앞에 쓴 것만 모은다. 문장 토큰을 한 번만 훑는다.
    /// </summary>
    private static CompletionJoin? JoinContext(List<Tok> toks, int before, int offset, CompletionContextKind kind)
    {
        if (before < 0)
        {
            return null;
        }

        var p = toks[before];
        CompletionJoinKind mode;
        if (kind == CompletionContextKind.TableOrView)
        {
            if (p.Upper == "JOIN" && p.Kind is TokenKind.Keyword or TokenKind.Identifier)
            {
                mode = CompletionJoinKind.Join;
                for (int i = before - 1; i >= 0 && toks[i].Upper is "INNER" or "LEFT" or "RIGHT" or "FULL" or "OUTER" or "CROSS" or "NATURAL"; i--)
                {
                    if (toks[i].Upper is "CROSS" or "NATURAL")
                    {
                        mode = CompletionJoinKind.List; // ON 을 쓰지 않는 조인
                    }
                }

                if (mode == CompletionJoinKind.Join && NextAfter(toks, offset) is { } n && n.Upper == "ON")
                {
                    mode = CompletionJoinKind.List; // 이미 ON 이 있다
                }
            }
            else if (p.Upper == "," && FindClause(toks, before).Clause == "FROM")
            {
                mode = CompletionJoinKind.List;
            }
            else
            {
                return null;
            }
        }
        else if (p.Upper == "ON" && p.Kind == TokenKind.Keyword)
        {
            mode = CompletionJoinKind.On;
        }
        else
        {
            return null;
        }

        // 질의 단계의 시작: 같은 깊이에서 뒤로 걸어 처음 만나는 SELECT, 또는 감싼 여는 괄호.
        int start = 0, depth = 0;
        for (int i = before; i >= 0; i--)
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
                    start = i + 1;
                    break;
                }

                depth--;
            }
            else if (depth == 0 && t.Upper == "SELECT" && t.Kind == TokenKind.Keyword)
            {
                start = i + 1;
                break;
            }
        }

        var tables = new List<TableReference>();
        bool fromList = false, lastFromJoin = false;
        depth = 0;
        for (int i = start; i < before; i++)
        {
            var t = toks[i];
            if (t.Upper == "(")
            {
                depth++;
                continue;
            }

            if (t.Upper == ")")
            {
                depth = Math.Max(0, depth - 1);
                continue;
            }

            if (depth > 0)
            {
                continue;
            }

            bool read = false, viaJoin = false;
            if (t.Kind is TokenKind.Keyword or TokenKind.Identifier)
            {
                if (t.Upper is "FROM" or "JOIN" && IsTableKeyword(toks, i))
                {
                    fromList = true;
                    read = true;
                    viaJoin = t.Upper == "JOIN";
                }
                else if (FromListEnd.Contains(t.Upper))
                {
                    fromList = false;
                }
            }
            else if (t.Upper == "," && fromList)
            {
                read = true;
            }

            if (read)
            {
                if (TryReadTableRef(toks, i + 1, offset, out var parts, out var alias, out _))
                {
                    tables.Add(new TableReference(string.Join('.', parts), alias));
                    lastFromJoin = viaJoin;
                }
                else
                {
                    lastFromJoin = false; // 부분 질의·TABLE(…) 조인: ON 앞 테이블을 모른다
                }
            }
        }

        if (mode != CompletionJoinKind.On)
        {
            return new CompletionJoin(mode, tables);
        }

        // ON 바로 앞은 JOIN 으로 들인 테이블이어야 한다.
        if (tables.Count < 2 || !lastFromJoin)
        {
            return null;
        }

        var joined = tables[^1];
        tables.RemoveAt(tables.Count - 1);
        return new CompletionJoin(mode, tables) { Joined = joined };
    }

    /// <summary>커서 뒤 첫 토큰(지금 쓰고 있는 낱말 다음).</summary>
    private static Tok? NextAfter(List<Tok> toks, int offset)
    {
        foreach (var t in toks)
        {
            if (t.Start >= offset)
            {
                return t;
            }
        }

        return null;
    }
}
