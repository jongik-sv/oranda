using Oranda.Language.Lexing;

namespace Oranda.Language.Ai.References;

/// <summary>쿼리 블록 읽기: SELECT·WITH 와 집합 연산 가지, 절마다의 열.</summary>
public sealed partial class StatementReferenceExtractor
{
    private sealed partial class Parser
    {
        private void ParseQuery(Block? parent, bool inParen)
        {
            var ctes = new HashSet<string>(StringComparer.Ordinal);
            var aliases = new HashSet<string>(StringComparer.Ordinal);
            var cur = NewBlock(parent, ctes, aliases);
            var levelStart = _i;
            var clause = ColumnClause.Other;
            var fromList = false;
            var prevEnds = false;
            var depth = 0;
            var dml = string.Empty;
            while (_i < _n)
            {
                var tk = t[_i];
                if (tk.Upper == ")")
                {
                    if (depth > 0)
                    {
                        depth--;
                        _i++;
                        prevEnds = true;
                        continue;
                    }

                    if (inParen)
                    {
                        return;
                    }

                    _i++;
                    continue;
                }

                if (tk.Upper == "(")
                {
                    if (IsQueryStart(_i + 1))
                    {
                        _i++;
                        ParseQuery(cur, true);
                        if (Is(_i, ")"))
                        {
                            _i++;
                        }

                        prevEnds = true;
                        continue;
                    }

                    depth++;
                    _i++;
                    prevEnds = false;
                    continue;
                }

                if (depth == 0 && tk.Kind is TokenKind.Keyword or TokenKind.Identifier or TokenKind.Punct)
                {
                    var handled = true;
                    switch (tk.Upper)
                    {
                        case "WITH" when _i == levelStart:
                            _i++;
                            ParseWith(cur, ctes);
                            break;
                        case "SELECT":
                            if (dml == "INSERT" && cur.Sources.Count > 0)
                            {
                                dml = "INSERT-SELECT";
                                cur = NewBlock(parent, ctes, aliases); // INSERT 대상 블록과 SELECT 블록을 나눈다
                            }

                            clause = ColumnClause.Select;
                            fromList = false;
                            _i++;
                            break;
                        case "FROM":
                            clause = ColumnClause.Other;
                            fromList = true;
                            _i++;
                            ParseTableSource(cur);
                            break;
                        case "JOIN":
                            fromList = true;
                            _i++;
                            ParseTableSource(cur);
                            break;
                        case "," when fromList:
                            _i++;
                            ParseTableSource(cur);
                            break;
                        case "ON":
                            clause = ColumnClause.Join;
                            _i++;
                            break;
                        case "USING" when dml == "MERGE":
                            _i++;
                            ParseTableSource(cur);
                            break;
                        case "USING":
                            clause = ColumnClause.Join;
                            _i++;
                            break;
                        case "WHERE":
                        case "CONNECT" or "START" when Is(_i + 1, "BY") || Is(_i + 1, "WITH"):
                            clause = ColumnClause.Where;
                            fromList = false;
                            _i++;
                            break;
                        case "GROUP" when Is(_i + 1, "BY"):
                            clause = ColumnClause.Group;
                            fromList = false;
                            _i++;
                            break;
                        case "HAVING":
                            clause = ColumnClause.Having;
                            fromList = false;
                            _i++;
                            break;
                        case "ORDER" when Is(_i + 1, "BY") || Is(_i + 1, "SIBLINGS"):
                            clause = ColumnClause.Order;
                            fromList = false;
                            _i++;
                            break;
                        case "SET" or "VALUES":
                            clause = ColumnClause.Other;
                            fromList = false;
                            _i++;
                            break;
                        case "UPDATE" when !(_i > 0 && t[_i - 1].Upper == "FOR"):
                            dml = "UPDATE";
                            _i++;
                            ParseTableSource(cur);
                            break;
                        case "DELETE":
                            dml = "DELETE";
                            _i++;
                            if (_i < _n && t[_i].IsName)
                            {
                                ParseTableSource(cur); // FROM 을 생략한 DELETE 대상
                            }

                            break;
                        case "INSERT" or "MERGE":
                            dml = tk.Upper;
                            _i++;
                            break;
                        case "FOR":
                            _forUpdate |= Is(_i + 1, "UPDATE"); // 주석을 뺀 토큰으로 본다
                            clause = ColumnClause.Other;
                            fromList = false;
                            _i++;
                            break;
                        case "INTO" when dml is not ("INSERT" or "MERGE"):
                            clause = ColumnClause.None; // SELECT … INTO 변수: 변수 이름은 열이 아니다
                            _i++;
                            break;
                        case "INTO" when dml is "INSERT" or "MERGE":
                            clause = ColumnClause.Other;
                            _i++;
                            ParseTableSource(cur, columnListFollows: true);
                            break;
                        case "UNION" or "INTERSECT" or "MINUS" or "EXCEPT":
                            cur = NewBlock(parent, ctes, aliases);
                            clause = ColumnClause.Other;
                            fromList = false;
                            _i++;
                            break;
                        default:
                            handled = false;
                            break;
                    }

                    if (handled)
                    {
                        prevEnds = false;
                        continue;
                    }
                }

                if (tk.IsName)
                {
                    prevEnds = ReadChain(cur, clause, depth, prevEnds);
                    continue;
                }

                prevEnds = tk.Kind is TokenKind.Number or TokenKind.StringLiteral or TokenKind.Bind || PseudoEnd.Contains(tk.Upper);
                _i++;
            }
        }

        private void ParseWith(Block cur, HashSet<string> ctes)
        {
            while (_i < _n)
            {
                if (!t[_i].IsName)
                {
                    return;
                }

                ctes.Add(t[_i].Name);
                _i++;
                if (Is(_i, "("))
                {
                    SkipGroup();
                }

                if (Is(_i, "AS"))
                {
                    _i++;
                }

                if (!Is(_i, "(") || !IsQueryStart(_i + 1))
                {
                    return;
                }

                _i++;
                ParseQuery(cur, true);
                if (Is(_i, ")"))
                {
                    _i++;
                }

                if (!Is(_i, ","))
                {
                    return;
                }

                _i++;
            }
        }
    }
}
