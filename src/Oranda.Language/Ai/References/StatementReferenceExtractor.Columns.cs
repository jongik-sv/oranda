using Oranda.Language.Lexing;

namespace Oranda.Language.Ai.References;

/// <summary>열과 호출 읽기: 식별자 사슬, 함수 호출 이름, GROUP BY 묶음 구문, 괄호 건너뛰기.</summary>
public sealed partial class StatementReferenceExtractor
{
    private sealed partial class Parser
    {
        /// <summary>
        /// 호출 이름(<paramref name="first"/> 부터 점으로 이은 낱말들)을 더한다. 따옴표 이름에 식별자 밖 글자(점·공백 등)가 있으면
        /// 점으로 이은 이름이 다른 객체를 가리키게 되므로("A.B" ≠ A.B) 확신하지 않는다.
        /// </summary>
        private void AddCall(List<string> parts, int first)
        {
            _calls.Add(string.Join('.', parts));
            for (var p = first; p < first + (2 * parts.Count); p += 2)
            {
                _uncertain |= t[p].Kind == TokenKind.QuotedIdent && !IsPlainName(t[p].Name);
            }
        }

        /// <summary><c>(</c> 에서 시작하는 묶음 안의 함수 호출 이름(<c>a.b(</c>)을 호출 목록에 더한다. 위치는 옮기지 않는다.</summary>
        private void CollectCalls()
        {
            var d = 0;
            for (var k = _i; k < _n; k++)
            {
                if (t[k].Upper == "(")
                {
                    d++;
                }
                else if (t[k].Upper == ")" && --d == 0)
                {
                    return;
                }

                if (!t[k].IsName || (k > 0 && t[k - 1].Upper == "."))
                {
                    continue;
                }

                var parts = new List<string> { t[k].Name };
                var j = k + 1;
                while (j + 1 < _n && t[j].Upper == "." && t[j + 1].IsName)
                {
                    parts.Add(t[j + 1].Name);
                    j += 2;
                }

                if (j < _n && t[j].Upper == "(" && !(parts.Count == 1 && t[k].Kind != TokenKind.QuotedIdent && NotColumn.Contains(parts[0])))
                {
                    AddCall(parts, k);
                }
            }
        }

        /// <summary><c>(</c> 에서 시작해 짝이 되는 <c>)</c> 다음까지 건너뛴다.</summary>
        private void SkipGroup()
        {
            var d = 0;
            while (_i < _n)
            {
                if (t[_i].Upper == "(")
                {
                    d++;
                }
                else if (t[_i].Upper == ")")
                {
                    d--;
                    if (d == 0)
                    {
                        _i++;
                        return;
                    }
                }

                _i++;
            }
        }

        /// <summary>
        /// GROUP BY 목록의 그룹 구문 자리(<c>GROUP BY ROLLUP (…)</c>·<c>, CUBE (…)</c>·<c>GROUPING SETS (…)</c>, GROUPING SETS 바로 안의 ROLLUP·CUBE)인가.
        /// 이 자리의 낱말은 Oracle 이 늘 구문으로 읽어 같은 이름의 사용자 함수가 있어도 불리지 않는다. 식 안(<c>NVL(cube(a), 0)</c>·<c>a + rollup(b)</c>)이나
        /// ROLLUP·CUBE 의 식 목록 안은 함수 호출일 수 있어 거짓이다.
        /// </summary>
        private bool IsGroupingConstruct(int first)
        {
            var word = t[first].Upper;
            if (first == 0)
            {
                return false;
            }

            if (word == "SETS")
            {
                return t[first - 1].Upper == "GROUPING" && IsGroupingItemStart(first - 1);
            }

            return word is "ROLLUP" or "CUBE" && IsGroupingItemStart(first);
        }

        /// <summary><paramref name="at"/> 가 GROUP BY 목록의 한 항목 첫 낱말인가(<c>BY</c>·목록의 <c>,</c> 뒤, 또는 GROUPING SETS 괄호 바로 안의 <c>(</c>·<c>,</c> 뒤).</summary>
        private bool IsGroupingItemStart(int at)
        {
            var prev = t[at - 1].Upper;
            if (prev == "BY")
            {
                return at >= 2 && t[at - 2].Upper == "GROUP";
            }

            if (prev is not ("," or "("))
            {
                return false;
            }

            // 감싼 괄호를 찾는다: 없으면(GROUP BY 까지 닿으면) 목록의 맨 바깥, 있으면 그 괄호가 GROUPING SETS 의 것이어야 한다.
            var d = 0;
            for (var k = at - 1; k >= 0; k--)
            {
                var u = t[k].Upper;
                if (u == ")")
                {
                    d++;
                }
                else if (u == "(")
                {
                    if (d == 0)
                    {
                        return k >= 2 && t[k - 1].Upper == "SETS" && t[k - 2].Upper == "GROUPING";
                    }

                    d--;
                }
                else if (d == 0 && u == "BY" && k >= 1 && t[k - 1].Upper == "GROUP")
                {
                    return prev == ",";
                }
            }

            return false;
        }

        /// <summary>
        /// 식별자 사슬(<c>a</c>, <c>t.a</c>, <c>o.t.a</c>)을 읽어 열 사용으로 적는다. 함수 호출·별칭·예약어는 적지 않는다.
        /// </summary>
        /// <returns>다음 낱말이 식 뒤에 붙는 별칭 자리인지(이 사슬이 식의 끝이었는지).</returns>
        private bool ReadChain(Block cur, ColumnClause clause, int depth, bool prevEnds)
        {
            var afterAs = _i > 0 && t[_i - 1].Upper == "AS";
            var first = _i;
            var parts = new List<string> { t[_i].Name };
            var quoted = t[_i].Kind == TokenKind.QuotedIdent;
            _i++;
            while (_i + 1 < _n && t[_i].Upper == "." && (t[_i + 1].IsName || t[_i + 1].Kind == TokenKind.Keyword || t[_i + 1].Upper == "*"))
            {
                if (t[_i + 1].Upper == "*")
                {
                    _i += 2;
                    return true; // 별칭.* : 열 이름은 모른다
                }

                parts.Add(t[_i + 1].Name);
                _i += 2;
            }

            if (afterAs)
            {
                if (clause == ColumnClause.Select && depth == 0)
                {
                    cur.Aliases.Add(parts[^1]);
                }

                return true; // AS 별칭 또는 CAST(… AS 자료형)
            }

            if (Is(_i, "(") && !(Is(_i + 1, "+") && Is(_i + 2, ")")))
            {
                if (!(parts.Count == 1 && !quoted && (NotColumn.Contains(parts[0]) || (clause == ColumnClause.Group && IsGroupingConstruct(first)))))
                {
                    AddCall(parts, first);
                }

                return false; // 함수 호출: "(" 은 본문 순회가 괄호로 센다
            }

            if (Is(_i, "@"))
            {
                _remoteLink = true; // 원격 함수·열 참조(fn@link)
                _i++;
                while (_i < _n && (t[_i].IsName || t[_i].Upper == "."))
                {
                    _i++;
                }

                return true;
            }

            if (clause == ColumnClause.None)
            {
                return true;
            }

            if (prevEnds && clause == ColumnClause.Select && depth == 0 && parts.Count == 1)
            {
                cur.Aliases.Add(parts[0]);
                return true; // 식 바로 뒤의 식별자 = 암묵적 별칭
            }

            var last = parts[^1];
            if (parts.Count == 1 && !quoted && NotColumn.Contains(last))
            {
                return PseudoEnd.Contains(last);
            }

            if (parts.Count > 1 && last is "NEXTVAL" or "CURRVAL")
            {
                _calls.Add(string.Join('.', parts)); // 시퀀스 값을 올리므로 사용자 함수처럼 다룬다
                return true;
            }

            cur.Columns.Add(new Pending([.. parts[..^1]], last, clause));
            if (Is(_i, "(") && Is(_i + 1, "+") && Is(_i + 2, ")"))
            {
                _i += 3; // 외부 조인 표지 (+)
            }

            return true;
        }
    }
}
