using System.Globalization;
using System.Text.RegularExpressions;
using Oranda.Core.Plans;
using Oranda.Language.Lexing;

namespace Oranda.Language.Tuning;

/// <summary>
/// 재작성 규칙 중 조건의 열에 씌운 함수와 실행 계획 조건의 암시적 형 변환 의심.
/// </summary>
public static partial class RewriteAdvisor
{
    // ---- 열에 씌운 함수 ---------------------------------------------------------------------------

    private static void FunctionOnColumn(TuningSql t, List<RewriteAdvice> list, bool en)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i + 3 < t.Count; i++)
        {
            if (t.Kind(i) != TokenKind.Identifier || !WrapFunctions.Contains(t.Word(i)) || !t.IsPunct(i + 1, '(') || t.Partner[i + 1] < 0 || t.IsPunct(i - 1, '.'))
            {
                continue;
            }

            var arg = i + 2;
            var end = t.ColumnRefEnd(arg);
            if (end < 0 || !(t.IsPunct(end + 1, ',') || t.IsPunct(end + 1, ')')) || (end == arg && PlanPredicates.PseudoColumns.Contains(t.Word(arg))) || !InPredicate(t, i))
            {
                continue;
            }

            var close = t.Partner[i + 1];
            var call = t.Slice(i, close);
            if (!seen.Add(call))
            {
                continue;
            }

            var column = t.Slice(arg, end);
            var fn = t.Word(i).ToUpperInvariant();
            string? rewritten = null;
            var label = string.Empty;
            string? caution = null;
            string? done = null;
            var rhsEnd = t.Is(close + 1, "=") && t.Balanced ? ConditionEnd(t, close + 2, t.Depth[i]) : -1;
            if (fn == "TRUNC" && t.IsPunct(end + 1, ')') && rhsEnd >= close + 2)
            {
                var rhs = t.Slice(close + 2, rhsEnd).Trim();
                rewritten = Replace(t.Text, t.Tokens[i].Start, t.Tokens[rhsEnd].End, $"({column} >= TRUNC({rhs}) AND {column} < TRUNC({rhs}) + 1)");
                label = en ? "TRUNC removed" : "TRUNC 제거";
                caution = en
                    ? "Same result when the column is DATE or TIMESTAMP (for a NUMBER column negative values can differ)."
                    : "열이 DATE·TIMESTAMP 이면 같은 결과입니다(숫자 열이면 음수에서 달라질 수 있습니다).";
                done = en ? " TRUNC(column) = value was turned into a one-day range." : " TRUNC(열) = 값 을 하루 범위 조건으로 바꿨습니다.";
            }
            else if (fn == "TO_CHAR" && rhsEnd == close + 2 && t.IsPunct(end + 1, ',') && end + 3 == close && t.Kind(end + 2) == TokenKind.StringLiteral
                     && DateFormatStep(t.Word(end + 2)) is { } step
                     && (t.Kind(close + 2) == TokenKind.Bind || (t.Kind(close + 2) == TokenKind.StringLiteral && LiteralFits(t.Word(close + 2), t.Word(end + 2)))))
            {
                // TO_CHAR(날짜 열, 'YYYYMMDD') = '20261001' → 그날(그달·그해) 범위.
                var fmt = t.Word(end + 2);
                var value = t.Word(close + 2);
                var low = step.TruncUnit is null ? $"TO_DATE({value}, {fmt})" : $"TRUNC(TO_DATE({value}, {fmt}), {step.TruncUnit})";
                var high = step.High.Replace("{0}", low, StringComparison.Ordinal);
                rewritten = Replace(t.Text, t.Tokens[i].Start, t.Tokens[rhsEnd].End, $"({column} >= {low} AND {column} < {high})");
                label = en ? "TO_CHAR removed" : "TO_CHAR 제거";
                caution = en
                    ? "Same result when the column is DATE or TIMESTAMP and the value is a valid date in that format (a bad value now raises an error instead of matching nothing)."
                    : "열이 DATE·TIMESTAMP 이고 값이 그 형식의 올바른 날짜면 같은 결과입니다(틀린 값은 0 행 대신 오류가 납니다).";
                done = en ? " TO_CHAR(column, format) = value was turned into a date range on the bare column." : " TO_CHAR(열, 형식) = 값 을 맨 열의 날짜 범위로 바꿨습니다.";
            }
            else if (fn == "SUBSTR" && rhsEnd == close + 2 && t.IsPunct(end + 1, ',') && t.Word(end + 2) == "1" && t.IsPunct(end + 3, ',')
                     && t.Kind(end + 4) == TokenKind.Number && end + 5 == close && t.Kind(close + 2) == TokenKind.StringLiteral
                     && PlainLiteral(t.Word(close + 2)) is { Length: > 0 } prefix && prefix.IndexOfAny(['%', '_']) < 0
                     && int.TryParse(t.Word(end + 4), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n == prefix.Length)
            {
                // SUBSTR(열, 1, n) = 'n 글자' → 열 LIKE '글자%'(앞부분이라 인덱스 범위 읽기가 된다).
                rewritten = Replace(t.Text, t.Tokens[i].Start, t.Tokens[rhsEnd].End, $"{column} LIKE '{prefix}%'");
                label = "LIKE";
                done = en ? " SUBSTR(column, 1, n) = 'n chars' was turned into a LIKE prefix match." : " SUBSTR(열, 1, n) = 'n 글자' 를 LIKE 앞부분 비교로 바꿨습니다.";
            }

            var shortCall = call.Length > 40 ? call[..37] + "…" : call;
            var detail = en
                ? $"Wrapping a column in a function ({shortCall}) keeps the optimizer from using a normal index on {column}. Leave the column bare and transform the value side, or consider a function-based index."
                : $"{shortCall} 처럼 열에 함수를 씌우면 {column} 의 일반 인덱스를 쓰지 못합니다. 열은 그대로 두고 비교 값 쪽을 바꾸거나 함수 기반 인덱스를 검토하세요.";
            string? reason = null;
            if (done is not null)
            {
                detail += done;
            }
            else
            {
                reason = en ? "Can't rewrite safely — consider a function-based index" : "같은 결과로 못 바꿈 — 함수 기반 인덱스 검토";
                detail += en
                    ? $" This shape cannot be turned into a condition on the bare column with a surely equal result. If the condition is frequent, a function-based index on ({call}) lets the optimizer use an index."
                    : $" 이 모양은 결과가 확실히 같은 맨 열 조건으로 바꿀 수 없습니다. 자주 쓰는 조건이면 ({call}) 로 만든 함수 기반 인덱스로 인덱스를 쓸 수 있습니다.";
            }

            list.Add(Advice(RewriteRule.FunctionOnColumn, "function-on-column", (en ? "Function on a column · " : "열에 씌운 함수 · ") + shortCall, label, detail, rewritten, t.LineOf(i)) with
            {
                Caution = caution,
                NoRewriteReason = reason,
            });
        }
    }

    // ---- 암시적 형 변환 의심(계획의 조건) ---------------------------------------------------------

    private static void ImplicitConversion(TuningSql t, ExecutionPlan plan, List<RewriteAdvice> list, bool en)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in plan.Steps)
        {
            foreach (var term in PlanPredicates.Parse(step.AccessPredicates, step.FilterPredicates))
            {
                if (term.Kind != PredicateKind.Function || term.Function is not { } fn || !PlanPredicates.ConversionFunctions.Contains(fn))
                {
                    continue;
                }

                // 사용자가 직접 쓴 TO_NUMBER(열) 등은 「열에 씌운 함수」 가 이미 말한다.
                if (!fn.Equals("INTERNAL_FUNCTION", StringComparison.OrdinalIgnoreCase)
                    && Regex.IsMatch(t.Text, $@"\b{Regex.Escape(fn)}\s*\(\s*(""?[\w$#]+""?\s*\.\s*)?""?{Regex.Escape(term.Column)}""?\s*[,)]", RegexOptions.IgnoreCase))
                {
                    continue;
                }

                var target = (term.Alias is null ? string.Empty : term.Alias + ".") + term.Column;
                if (!seen.Add(target))
                {
                    continue;
                }

                var detail = en
                    ? $"Plan Id {step.Id} shows {fn}({target}) in its condition ({term.Text}). When the compared value has a different type Oracle converts the column, and the index on {term.Column} cannot be used. Match the bind or literal type to the column type."
                    : $"계획 Id {step.Id} 의 조건({term.Text})에 {fn}({target}) 이 보입니다. 비교 값의 형이 열과 달라 Oracle 이 열 쪽을 바꾸면 {term.Column} 인덱스를 쓰지 못합니다. 바인드·리터럴의 형을 열 형에 맞추세요.";
                if (fn.Equals("INTERNAL_FUNCTION", StringComparison.OrdinalIgnoreCase))
                {
                    detail += en ? " INTERNAL_FUNCTION also appears for IN lists, so read it with the condition." : " INTERNAL_FUNCTION 은 IN 목록 등에서도 보이니 조건 원문과 함께 보세요.";
                }

                // TO_NUMBER(열) 이 보이면 열은 문자형이고 비교 값이 숫자다 → 문장의 정수 리터럴은 따옴표로, 바인드는 TO_CHAR 로 맞춘다.
                // 다른 변환(INTERNAL_FUNCTION·TO_CHAR·TO_DATE…)은 계획만으로 열 형을 알 수 없어 경고만 둔다.
                string? rewritten = null;
                string? reason;
                if (fn.Equals("TO_NUMBER", StringComparison.OrdinalIgnoreCase))
                {
                    var edits = CharColumnEdits(t, term.Alias, term.Column);
                    rewritten = edits.Count > 0 ? Apply(t.Text, edits) : null;
                    reason = rewritten is null ? en ? "No comparison that can be changed safely" : "같은 결과로 바꿀 비교가 아님" : null;
                }
                else
                {
                    reason = en ? "Column type unknown — can't rewrite" : "열 형을 몰라 못 바꿈";
                }

                if (rewritten is not null)
                {
                    detail += en
                        ? $" The plan converts the column with TO_NUMBER, so it holds text: number literals compared with {target} were quoted and binds wrapped in TO_CHAR."
                        : $" 계획이 열을 TO_NUMBER 로 바꾸므로 열은 문자형입니다. {target} 와 비교하는 숫자 리터럴은 따옴표로, 바인드는 TO_CHAR 로 감쌌습니다.";
                }

                list.Add(Advice(RewriteRule.ImplicitConversion, "implicit-conversion", (en ? "Suspected implicit conversion · " : "암시적 형 변환 의심 · ") + term.Column,
                    rewritten is null ? string.Empty : en ? "types matched" : "형 맞춤", detail, rewritten, null) with
                {
                    StepId = step.Id,
                    NoRewriteReason = reason,
                    SemanticsMayChange = rewritten is not null,
                    Caution = rewritten is null ? null : en
                        ? $"A number comparison also matches '0123' or ' 123'; a text comparison matches only '123'. Check that {term.Column} holds plain digits."
                        : $"숫자 비교는 '0123'·' 123' 도 맞지만 문자 비교는 '123' 만 맞습니다. {term.Column} 값이 앞 0·공백 없는 숫자 글인지 확인하세요.",
                });
            }
        }
    }
}
