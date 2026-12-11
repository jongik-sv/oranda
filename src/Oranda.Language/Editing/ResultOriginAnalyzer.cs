using Oranda.Language.Lexing;

namespace Oranda.Language.Editing;

/// <summary>결과가 표 하나의 열 그대로가 아닌 이유(여럿일 수 있다).</summary>
[Flags]
public enum ResultOriginReasons
{
    None = 0,

    /// <summary>바깥 SELECT 목록의 집계 함수(SUM·COUNT·AVG …) 또는 PIVOT.</summary>
    Aggregate = 1 << 0,

    /// <summary>GROUP BY·HAVING.</summary>
    GroupBy = 1 << 1,

    /// <summary>SELECT DISTINCT·UNIQUE.</summary>
    Distinct = 1 << 2,

    /// <summary>FROM 에 표가 둘 이상(조인).</summary>
    Join = 1 << 3,

    /// <summary>FROM 의 인라인 뷰·TABLE()·LATERAL, 또는 SELECT 목록의 스칼라 하위 질의.</summary>
    Subquery = 1 << 4,

    /// <summary>WITH 절(CTE).</summary>
    With = 1 << 5,

    /// <summary>UNION·INTERSECT·MINUS·EXCEPT.</summary>
    SetOperation = 1 << 6,

    /// <summary>열 그대로가 아닌 식(계산·함수·상수·의사 열).</summary>
    Computed = 1 << 7,

    /// <summary>조회 문장이 아니거나 읽지 못했다(확인 필요).</summary>
    Unknown = 1 << 8,
}

/// <summary>SELECT 목록 항목 하나의 출처.</summary>
/// <param name="Label">결과 열 이름으로 보이는 것: 별칭, 없으면 열 이름. 식이면 null</param>
/// <param name="Source">항목 원문(별칭 빼고 공백은 하나로). 예 <c>SUM(D.CSM_QTY)</c></param>
/// <param name="IsPlainColumn">표 열 그대로(<c>col</c>·<c>q.col</c>)</param>
/// <param name="IsStar"><c>*</c>·<c>q.*</c></param>
public sealed record ResultOriginItem(string? Label, string Source, bool IsPlainColumn, bool IsStar);

/// <summary>조회 결과의 출처 분석 결과: 표 하나의 열 그대로인지(<see cref="IsDerived"/> = false), 아니면 왜 아닌지.</summary>
public sealed record ResultOrigin
{
    public ResultOriginReasons Reasons { get; init; }

    /// <summary>바깥 SELECT 목록에서 찾은 집계 함수 이름(처음 나온 순서, 겹침 없음).</summary>
    public IReadOnlyList<string> Aggregates { get; init; } = [];

    /// <summary>첫 집합 연산 낱말(UNION·INTERSECT·MINUS·EXCEPT). 없으면 null.</summary>
    public string? SetOperator { get; init; }

    /// <summary>SELECT 목록 항목(첫 SELECT 의 것). 읽지 못했으면 비어 있다.</summary>
    public IReadOnlyList<ResultOriginItem> Items { get; init; } = [];

    /// <summary>표 하나의 결과면 그 표. 아니면 null.</summary>
    public SelectTableRef? Table { get; init; }

    /// <summary>표 하나의 열 그대로가 아니다(이유가 하나라도 있다).</summary>
    public bool IsDerived => Reasons != ResultOriginReasons.None;

    public bool Has(ResultOriginReasons reason) => (Reasons & reason) != 0;

    /// <summary>읽지 못한 결과(확인 필요).</summary>
    public static ResultOrigin Unknown { get; } = new() { Reasons = ResultOriginReasons.Unknown };
}

/// <summary>
/// 조회 문장 글로 결과의 출처를 가린다(내보내기 INSERT 의 대상 표 확인). 표 하나의 열 그대로면 <see cref="ResultOrigin.IsDerived"/> 가 false,
/// 집계·GROUP BY·DISTINCT·조인·인라인 뷰·WITH·집합 연산·계산식 열이 있으면 그 이유를 모두 모은다. 읽지 못하면 <see cref="ResultOriginReasons.Unknown"/>.
/// 바깥 깊이(괄호 0단)만 본다 — WHERE 의 하위 질의(EXISTS·IN)는 결과 모양을 바꾸지 않으므로 이유가 아니다. 렉서 토큰만 쓴다(L1, 문법 오류에 관대함).
/// </summary>
public static class ResultOriginAnalyzer
{
    /// <summary>문장을 분석한다. 비었거나 null 이면 <see cref="ResultOrigin.Unknown"/>.</summary>
    public static ResultOrigin Analyze(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return ResultOrigin.Unknown;
        }

        var text = sql;
        var toks = new List<Token>();
        try
        {
            foreach (var t in SqlLexer.Tokenize(text))
            {
                if (t.Kind is not (TokenKind.Comment or TokenKind.Hint))
                {
                    toks.Add(t);
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return ResultOrigin.Unknown;
        }

        // 끝의 ; 는 뺀다.
        while (toks.Count > 0 && SelectAnalyzer.IsPunct(text, toks[^1], ';'))
        {
            toks.RemoveAt(toks.Count - 1);
        }

        var reasons = ResultOriginReasons.None;
        var i = 0;
        if (i < toks.Count && SelectAnalyzer.Word(text, toks[i]) == "WITH")
        {
            reasons |= ResultOriginReasons.With;
            i = SkipWith(text, toks, i + 1);
        }

        if (i >= toks.Count || SelectAnalyzer.Word(text, toks[i]) != "SELECT")
        {
            return new ResultOrigin { Reasons = reasons | ResultOriginReasons.Unknown };
        }

        var select = i;

        // 1. 바깥 깊이 구조: 집합 연산·GROUP BY·HAVING·PIVOT 등, 첫 FROM 과 첫 SELECT 의 끝.
        int depth = 0, fromIndex = -1, end = toks.Count;
        string? setOperator = null;
        var aggregates = new List<string>();
        for (var k = select + 1; k < toks.Count; k++)
        {
            var t = toks[k];
            if (SelectAnalyzer.IsPunct(text, t, '('))
            {
                depth++;
                continue;
            }

            if (SelectAnalyzer.IsPunct(text, t, ')'))
            {
                depth--;
                continue;
            }

            if (depth != 0)
            {
                continue;
            }

            switch (SelectAnalyzer.Word(text, t))
            {
                case "UNION" or "INTERSECT" or "MINUS" or "EXCEPT" when setOperator is null:
                    setOperator = SelectAnalyzer.Word(text, t);
                    reasons |= ResultOriginReasons.SetOperation;
                    end = Math.Min(end, k);
                    break;
                case "GROUP" when k + 1 < toks.Count && SelectAnalyzer.Word(text, toks[k + 1]) == "BY" && setOperator is null:
                case "HAVING" when setOperator is null:
                    reasons |= ResultOriginReasons.GroupBy;
                    break;
                case "PIVOT" when setOperator is null:
                    reasons |= ResultOriginReasons.Aggregate;
                    aggregates.Add("PIVOT");
                    break;
                case "UNPIVOT" or "MODEL" or "MATCH_RECOGNIZE" when setOperator is null:
                    reasons |= ResultOriginReasons.Computed;
                    break;
                case "FROM" when fromIndex < 0 && setOperator is null:
                    fromIndex = k;
                    break;
            }
        }

        if (depth != 0)
        {
            return new ResultOrigin { Reasons = reasons | ResultOriginReasons.Unknown };
        }

        var listStart = select + 1;
        if (listStart < end && SelectAnalyzer.Word(text, toks[listStart]) is "DISTINCT" or "UNIQUE")
        {
            reasons |= ResultOriginReasons.Distinct;
            listStart++;
        }
        else if (listStart < end && SelectAnalyzer.Word(text, toks[listStart]) == "ALL")
        {
            listStart++;
        }

        if (fromIndex < 0 || fromIndex <= listStart)
        {
            return new ResultOrigin { Reasons = reasons | ResultOriginReasons.Unknown, SetOperator = setOperator };
        }

        // 2. SELECT 목록
        var items = new List<ResultOriginItem>();
        foreach (var (a, b) in SelectAnalyzer.SplitTopLevel(text, toks, listStart, fromIndex))
        {
            var special = false; // 집계·하위 질의 항목은 그 이유로 충분하다(계산식 열로 겹쳐 세지 않는다)
            if (SelectAnalyzer.AggregateIn(text, toks, a, b) is { } aggregate)
            {
                special = true;
                reasons |= ResultOriginReasons.Aggregate;
                if (!aggregates.Contains(aggregate, StringComparer.Ordinal))
                {
                    aggregates.Add(aggregate);
                }
            }

            if (HasSubquery(text, toks, a, b))
            {
                special = true;
                reasons |= ResultOriginReasons.Subquery;
            }

            var item = SelectAnalyzer.ReadItem(text, toks, a, b);
            var plain = item.Column is not null;
            if (!plain && !item.IsStar && !special)
            {
                reasons |= ResultOriginReasons.Computed;
            }

            var (sourceEnd, alias) = SplitAlias(text, toks, a, b, plain || item.IsStar);
            var source = Flatten(text[toks[a].Start..toks[sourceEnd - 1].End]);
            items.Add(new ResultOriginItem(alias ?? item.Column, source, plain, item.IsStar));
        }

        if (items.Count == 0)
        {
            return new ResultOrigin { Reasons = reasons | ResultOriginReasons.Unknown, SetOperator = setOperator };
        }

        // 3. FROM 절(첫 SELECT 의 것)
        var fromEnd = end;
        depth = 0;
        for (var k = fromIndex + 1; k < end; k++)
        {
            if (SelectAnalyzer.IsPunct(text, toks[k], '('))
            {
                depth++;
            }
            else if (SelectAnalyzer.IsPunct(text, toks[k], ')'))
            {
                depth--;
            }
            else if (depth == 0 && SelectAnalyzer.FromEnd.Contains(SelectAnalyzer.Word(text, toks[k]) ?? string.Empty))
            {
                fromEnd = k;
                break;
            }
        }

        var tables = SelectAnalyzer.ReadTables(text, toks, fromIndex + 1, fromEnd);
        if (tables.Count == 0)
        {
            reasons |= ResultOriginReasons.Unknown;
        }
        else
        {
            if (tables.Count > 1)
            {
                reasons |= ResultOriginReasons.Join;
            }

            if (tables.Any(t => t.IsInlineView))
            {
                reasons |= ResultOriginReasons.Subquery;
            }
        }

        return new ResultOrigin
        {
            Reasons = reasons,
            Aggregates = aggregates,
            SetOperator = setOperator,
            Items = items,
            Table = reasons == ResultOriginReasons.None ? tables[0] : null,
        };
    }

    /// <summary>WITH 이름 [(열들)] AS [MATERIALIZED] ( … ) [, …] 를 건너뛰고 본 질의의 첫 토큰 자리를 돌려준다.</summary>
    private static int SkipWith(string text, List<Token> toks, int i)
    {
        while (i < toks.Count)
        {
            // FUNCTION·PROCEDURE 정의(12c WITH 함수)는 읽지 않는다 → 본 질의를 못 찾아 Unknown.
            if (SelectAnalyzer.Word(text, toks[i]) is "FUNCTION" or "PROCEDURE")
            {
                return toks.Count;
            }

            i++; // 이름
            if (i < toks.Count && SelectAnalyzer.IsPunct(text, toks[i], '('))
            {
                i = SelectAnalyzer.MatchParen(text, toks, i, toks.Count) + 1;
            }

            if (i < toks.Count && SelectAnalyzer.Word(text, toks[i]) == "AS")
            {
                i++;
            }

            while (i < toks.Count && SelectAnalyzer.Word(text, toks[i]) is "MATERIALIZED" or "NOT")
            {
                i++;
            }

            if (i >= toks.Count || !SelectAnalyzer.IsPunct(text, toks[i], '('))
            {
                return toks.Count;
            }

            i = SelectAnalyzer.MatchParen(text, toks, i, toks.Count) + 1;

            // SEARCH … SET …·CYCLE … SET … 절은 다음 , 나 SELECT 까지 건너뛴다.
            while (i < toks.Count && !SelectAnalyzer.IsPunct(text, toks[i], ',') && SelectAnalyzer.Word(text, toks[i]) != "SELECT")
            {
                i++;
            }

            if (i < toks.Count && SelectAnalyzer.IsPunct(text, toks[i], ','))
            {
                i++;
                continue;
            }

            return i;
        }

        return i;
    }

    /// <summary>항목 안에 하위 질의(<c>(SELECT …</c>·<c>(WITH …</c>)가 있나.</summary>
    private static bool HasSubquery(string text, List<Token> toks, int a, int b)
    {
        for (var k = a; k + 1 < b; k++)
        {
            if (SelectAnalyzer.IsPunct(text, toks[k], '(') && SelectAnalyzer.Word(text, toks[k + 1]) is "SELECT" or "WITH")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>항목의 별칭을 뗀다: (원문 끝 토큰 자리, 정규화 별칭). <c>… AS x</c>·<c>expr x</c>. 별칭이 없으면 (b, null).</summary>
    private static (int End, string? Alias) SplitAlias(string text, List<Token> toks, int a, int b, bool plain)
    {
        if (b - a < 2 || toks[b - 1].Kind is not (TokenKind.Identifier or TokenKind.QuotedIdent or TokenKind.Keyword))
        {
            return (b, null);
        }

        var prev = toks[b - 2];
        if (SelectAnalyzer.Word(text, prev) == "AS")
        {
            return (b - 2, SelectAnalyzer.Name(text, toks[b - 1]));
        }

        if (toks[b - 1].Kind == TokenKind.Keyword)
        {
            return (b, null); // 키워드는 AS 없이 별칭으로 보지 않는다(식의 끝 낱말일 수 있다)
        }

        if (SelectAnalyzer.IsPunct(text, prev, '.') || prev.Kind == TokenKind.Operator)
        {
            return (b, null);
        }

        // 열 그대로인 항목(col·q.col)에서 마지막 토큰은 열 이름이지 별칭이 아니다(ReadItem 과 같은 판정).
        if (plain && b - a is 1 or 3 or 5)
        {
            return (b, null);
        }

        return (b - 1, SelectAnalyzer.Name(text, toks[b - 1]));
    }

    private static string Flatten(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
