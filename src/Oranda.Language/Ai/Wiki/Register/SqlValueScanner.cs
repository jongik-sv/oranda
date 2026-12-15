using Oranda.Language.Lexing;

namespace Oranda.Language.Ai.Wiki.Register;

/// <summary>리터럴 값의 종류. <see cref="Interval"/> 은 알리기만 하고 바인드로 바꾸지 않는다.</summary>
public enum SqlValueKind { Text, Number, Date, Timestamp, Interval }

/// <summary>
/// 리터럴 하나. <see cref="Start"/>·<see cref="Length"/> 는 바꿀 범위(날짜·시각은 DATE·TIMESTAMP 낱말 포함, 기간은 INTERVAL 낱말과 단위까지).
/// </summary>
public sealed record SqlValueFinding(int Start, int Length, string Literal, SqlValueKind Kind, string SuggestedName, bool CheckedByDefault)
{
    /// <summary>바인드로 바꿀 수 있다. <c>INTERVAL '…' DAY</c> 같은 기간 리터럴은 단위가 바인드 밖에 남아 바꾸지 않는다(알리기만).</summary>
    public bool Bindable => Kind != SqlValueKind.Interval;
}

/// <summary>숫자나 따옴표가 든 주석·힌트(바꾸지 않고 알리기만 한다).</summary>
public sealed record SqlCommentNote(int Start, int Length, string Text);

public sealed record SqlValueScan(
    IReadOnlyList<SqlValueFinding> Values,
    IReadOnlyList<SqlCommentNote> Comments,
    IReadOnlyList<string> ExistingBinds);

/// <summary>렉서 토큰 위치만으로 SQL 안의 리터럴을 찾고 기본 체크·바인드 이름을 정한다.</summary>
public static class SqlValueScanner
{
    static readonly HashSet<string> CompareOps = new(StringComparer.Ordinal) { "=", "<>", "!=", "^=", ">=", "<=", "<", ">" };

    public static SqlValueScan Scan(string sql, bool production)
    {
        var tokens = SqlLexer.Tokenize(sql);
        var comments = new List<SqlCommentNote>();
        var existing = new List<string>();
        var sig = new List<Token>();
        foreach (var t in tokens)
        {
            if (t.Kind is TokenKind.Comment or TokenKind.Hint)
            {
                var text = sql.Substring(t.Start, t.Length);
                if (HasStandaloneNumber(text) || text.Contains('\'') || text.Contains('"'))
                    comments.Add(new SqlCommentNote(t.Start, t.Length, text));
                continue;
            }
            if (t.Kind == TokenKind.Bind)
            {
                var name = sql.Substring(t.Start + 1, t.Length - 1);
                if (!existing.Contains(name, StringComparer.OrdinalIgnoreCase)) existing.Add(name);
            }
            // 여러 줄에 걸친 문자열은 줄마다 토큰이 나뉘므로 줄바꿈만 사이에 둔 것끼리 합친다.
            if (t.Kind == TokenKind.StringLiteral && sig.Count > 0 && sig[^1].Kind == TokenKind.StringLiteral
                && sql.AsSpan(sig[^1].End, t.Start - sig[^1].End).Trim("\r\n").Length == 0
                && t.Start > sig[^1].End)
            {
                sig[^1] = new Token(sig[^1].Start, t.End - sig[^1].Start, TokenKind.StringLiteral);
                continue;
            }
            sig.Add(t);
        }

        string Text(int i) => sql.Substring(sig[i].Start, sig[i].Length);
        bool IsWord(int i, string w) => i >= 0 && sig[i].Kind is TokenKind.Keyword or TokenKind.Identifier
                                         && string.Equals(Text(i), w, StringComparison.OrdinalIgnoreCase);

        var used = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        var values = new List<SqlValueFinding>();
        int unnamed = 0;
        // BETWEEN 의 앞 값이 쓴 열 이름(다음 AND 뒤 값이 _TO 로 받는다).
        string? betweenColumn = null; int betweenFromIdx = -1;

        for (int i = 0; i < sig.Count; i++)
        {
            var t = sig[i];
            int start = t.Start, end = t.End, first = i;
            SqlValueKind kind;
            if (t.Kind == TokenKind.StringLiteral) kind = SqlValueKind.Text;
            else if (t.Kind == TokenKind.Number) kind = SqlValueKind.Number;
            else continue;

            if (kind == SqlValueKind.Text && i > 0 && sig[i - 1].Kind == TokenKind.Keyword)
            {
                // DATE '…'·TIMESTAMP '…' 는 낱말까지 한 값으로 바꾼다. INTERVAL '…' <단위> 는 단위까지 한 값으로 알리기만 한다.
                var typed = IsWord(i - 1, "DATE") ? SqlValueKind.Date
                    : IsWord(i - 1, "TIMESTAMP") ? SqlValueKind.Timestamp
                    : IsWord(i - 1, "INTERVAL") ? SqlValueKind.Interval
                    : SqlValueKind.Text;
                if (typed != SqlValueKind.Text)
                {
                    kind = typed; start = sig[i - 1].Start; first = i - 1;
                }
            }

            if (kind == SqlValueKind.Interval)
            {
                var last = IntervalUnitEnd(i);
                end = sig[last].End;
                values.Add(new SqlValueFinding(start, end - start, sql.Substring(start, end - start), kind, "", false));
                i = last; // 단위의 자릿수 DAY(3) 의 숫자는 값이 아니다
                continue;
            }

            // ROWNUM 비교·FETCH FIRST/NEXT n·OFFSET n 의 숫자는 값이 아니다.
            if (kind == SqlValueKind.Number)
            {
                if (IsWord(i - 1, "OFFSET")) continue;
                if ((IsWord(i - 1, "FIRST") || IsWord(i - 1, "NEXT")) && IsWord(i - 2, "FETCH")) continue;
                if (i >= 2 && sig[i - 1].Kind == TokenKind.Operator && CompareOps.Contains(Text(i - 1)) && IsWord(i - 2, "ROWNUM")) continue;
            }

            string? name = null;
            int p = first - 1;
            if (p >= 0 && sig[p].Kind == TokenKind.Operator && CompareOps.Contains(Text(p)) || p >= 0 && IsWord(p, "LIKE"))
                name = ColumnBefore(p - 1);
            else if (IsWord(p, "BETWEEN"))
            {
                var col = ColumnBefore(p - 1 - (IsWord(p - 1, "NOT") ? 1 : 0));
                if (col != null) { name = col + "_FROM"; betweenColumn = col; betweenFromIdx = i; }
            }
            else if (IsWord(p, "AND") && betweenColumn != null && values.Count > 0 && FindIndexOfValueBefore(p) == betweenFromIdx)
            {
                name = betweenColumn + "_TO"; betweenColumn = null;
            }
            name ??= "V" + (++unnamed);
            name = Unique(name, used);

            var literal = sql.Substring(start, end - start);
            values.Add(new SqlValueFinding(start, end - start, literal, kind, name, production || !IsTrivial(sql.Substring(t.Start, t.Length), kind)));
        }
        return new SqlValueScan(values, comments, existing);

        // p 위치(비교 연산자) 앞의 식별자. 점 뒤 마지막 조각을 대문자로.
        string? ColumnBefore(int j)
        {
            if (j < 0) return null;
            var k = sig[j].Kind;
            if (k is not (TokenKind.Identifier or TokenKind.QuotedIdent)) return null;
            var raw = Text(j).Trim('"');
            return raw.Length == 0 ? null : raw.ToUpperInvariant();
        }

        int FindIndexOfValueBefore(int andIdx) => andIdx - 1;

        // INTERVAL 문자열(i) 뒤의 단위 낱말(YEAR·MONTH·DAY·HOUR·MINUTE·SECOND·TO)과 자릿수 괄호 (n[, m]) 의 마지막 토큰 위치.
        int IntervalUnitEnd(int i)
        {
            var last = i;
            var j = i + 1;
            while (j < sig.Count && sig[j].Kind is TokenKind.Keyword or TokenKind.Identifier && IntervalUnits.Contains(Text(j)))
            {
                last = j++;
                if (j < sig.Count && Text(j) == "(")
                {
                    var k = j + 1;
                    while (k < sig.Count && (sig[k].Kind == TokenKind.Number || Text(k) == ",")) k++;
                    if (k < sig.Count && Text(k) == ")") { last = k; j = k + 1; }
                }
            }
            return last;
        }
    }

    static readonly HashSet<string> IntervalUnits = new(StringComparer.OrdinalIgnoreCase) { "YEAR", "MONTH", "DAY", "HOUR", "MINUTE", "SECOND", "TO" };

    /// <summary>글자·밑줄에 붙지 않은 숫자 덩어리(IX_1, TB2 의 숫자는 식별자의 일부라 제외)가 있는가.</summary>
    static bool HasStandaloneNumber(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsAsciiDigit(text[i])) continue;
            int j = i;
            while (j < text.Length && char.IsAsciiDigit(text[j])) j++;
            bool before = i > 0 && (char.IsLetter(text[i - 1]) || text[i - 1] == '_');
            bool after = j < text.Length && (char.IsLetter(text[j]) || text[j] == '_');
            if (!before && !after) return true;
            i = j - 1;
        }
        return false;
    }

    static string Unique(string name, HashSet<string> used)
    {
        var candidate = name;
        for (int n = 2; !used.Add(candidate); n++) candidate = name + "_" + n;
        return candidate;
    }

    /// <summary>1–2자 문자열 리터럴·1–2자리 숫자는 기본 해제 대상.</summary>
    static bool IsTrivial(string literal, SqlValueKind kind)
    {
        switch (kind)
        {
            case SqlValueKind.Number: return literal.Length <= 2;
            case SqlValueKind.Text:
                {
                    int p = 0;
                    if (p < literal.Length && literal[p] is 'n' or 'N') p++;
                    bool qForm = p < literal.Length && literal[p] is 'q' or 'Q';
                    if (qForm) p++;
                    if (p >= literal.Length || literal[p] != '\'') return false;
                    // q-quote 는 q'<구분자>…<구분자>' 라 앞 2글자·뒤 2글자를, 일반은 앞뒤 따옴표 1글자씩 뗀다.
                    int head = p + 1 + (qForm ? 1 : 0), tail = qForm ? 2 : 1;
                    var inner = literal.Length >= head + tail ? literal[head..^tail] : "";
                    return inner.Length <= 2;
                }
            default: return false;
        }
    }
}
