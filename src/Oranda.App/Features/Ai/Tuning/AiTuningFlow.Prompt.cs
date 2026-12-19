using System;
using System.Globalization;
using System.Linq;
using System.Text;
using Oranda.App.Features.Ai.Tuning.Commands;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Settings;
using Oranda.Language.Tuning;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>튜닝 프롬프트: 시작 요청 글과 응답 형식·인덱스·조인 규칙, 자리표시 안내.</summary>
public sealed partial class AiTuningFlow
{
    /// <summary>시작 확인 창의 선택과 대상 문장으로 요청 글을 만든다(문장은 씨앗, 나머지는 도구로 가져오게 한다). <paramref name="vault"/> 가 있으면 문장은 이미 가려진 글이고 자리표시 안내가 붙는다.</summary>
    public static string BuildPrompt(TuningStartChoice choice, string statement, LiteralVault? vault = null, AiJoinSyntax joinSyntax = AiJoinSyntax.Oracle)
    {
        ArgumentNullException.ThrowIfNull(choice);
        var text = new StringBuilder();
        text.AppendLine("Tune this Oracle SQL statement. Use the Oranda tools to inspect the plan, tables, indexes and statistics; do not guess.");
        text.AppendLine(CultureInfo.InvariantCulture, $"Call at most {ToolBudget} tools. Answer in Korean. Return the structured result.");
        text.AppendLine(choice.Benchmark
            ? "You may compare candidates with benchmark_queries and compare_results."
            : "Do not benchmark: do not run candidate statements.");
        text.AppendLine(choice.IndexDdl
            ? IndexRules(choice.Benchmark)
            : "Do not suggest indexes; leave index_suggestions empty.");
        text.AppendLine(ResponseStyle);
        text.AppendLine(KeepCommentsRule);
        text.AppendLine(TuningJoinRule(joinSyntax));
        if (vault is not null)
        {
            text.AppendLine(PlaceholderReminder(vault));
        }

        text.AppendLine();
        text.AppendLine("<statement>");
        text.AppendLine(statement);
        text.AppendLine("</statement>");
        return text.ToString();
    }

    /// <summary>
    /// 응답 규칙(처음 요청과 이어 말하기 모두). 결론 한 줄(굵게) → 원문·제안 수치 표 → 근거 블릿 → 제안 → 뺀 후보 → 다음 → 확인할 것(인용 한 줄).
    /// 대화 창이 결론 줄+표를 결론 상자로, 인용을 주의 상자로 그린다. 본문 SQL 은 구조 결과의 제안 항목에만 둔다.
    /// 도구·함수 이름은 쓰지 않고 사람 말(벤치마크·실행 계획·튜닝 정보)로, 지표 이름도 한국어로 쓴다.
    /// </summary>
    internal const string ResponseStyle =
        "Response style (applies to every answer, including follow-ups; the summary field is this chat answer in Markdown): write in Korean and be brief. "
        + "Use this order and skip a part that has nothing to say. "
        + "1) The conclusion as one bold line, for example **keep_last 재작성 · 37% 빨라짐**; a second plain line may add how it was measured. "
        + "2) Right after it, a Markdown table of the numbers with three columns: 지표 | 원문 | 제안; name the metrics in Korean (경과, 논리 읽기, 결과 행, 계획 해시 and so on, not elapsed or logical reads); put numbers in the table, not in sentences. "
        + "3) ## 근거: 3 to 5 bullets, each about 40 characters on one line, ending in the noun style 「~함」 or 「~음」, quoting plan or statistics numbers. "
        + "4) ## 제안: one line per rewrite or index; put the full SQL only in the structured result, not in the chat text. "
        + "5) ## 뺀 후보: candidates you measured and dropped, one line each with why. "
        + "6) ## 다음: what could be tried next, marked 미측정 if not measured. "
        + "7) One line starting with > that says what the user must check before applying. "
        + "Use bold only for the conclusion line. No [name] tags, no long remarks in parentheses, no preamble or closing remarks, "
        + "do not narrate each tool call and do not repeat yourself. "
        + "Never write tool or function names (get_*, benchmark_queries, explain_plan and so on) in the answer; say what was done in plain words such as 벤치마크, 실행 계획, 튜닝 정보.";

    /// <summary>
    /// 인덱스 제안 규칙(인덱스 DDL 을 켠 요청만): 기존 인덱스를 먼저 확인하고, 변형(modify)을 새 인덱스(create)보다 먼저 고려하며,
    /// 열은 조건·조인 열만 4개 이하로 하고 조회 열을 담는 커버링은 측정 근거가 있을 때만 쓰게 한다.
    /// </summary>
    internal static string IndexRules(bool benchmark) =>
        "Index rules (index_suggestions items are text only and never executed): "
        + "(a) Before suggesting any index, check the existing indexes of that table (tuning information or index information); never suggest from the plan alone. "
        + "(b) If the leading column(s) of an existing index equal the leading column(s) of your candidate, do not create a new index: modify that index (add a column or reorder) with action=modify, "
        + "existing_index as OWNER.NAME and existing_columns as its current columns, and keep the same index name (DROP INDEX then CREATE INDEX in ddl). "
        + "Use action=create only when no existing index of the table fits. "
        + "(c) If an existing index already covers the candidate columns, do not suggest an index; suggest a hint or a rewrite instead. "
        + $"(d) Index columns are the condition and join columns only, at most {IndexAdvisor.MaxColumns}. "
        + "Do not add the selected columns just to make the index covering"
        + (benchmark
            ? "; a covering index is allowed only with benchmark evidence, and the rationale must state that measurement."
            : "; a covering index needs benchmark evidence, which is not available here, so do not suggest one.")
        + " (e) For modify, state in risk which other SQL that uses the existing index may be affected.";

    /// <summary>재작성 SQL 에 원래 주석을 남기라는 규칙(처음 요청과 이어 말하기 모두). 가린 대화면 주석 자리표시를 그대로 두라는 말이 <see cref="PlaceholderReminder"/> 에 붙는다.</summary>
    internal const string KeepCommentsRule =
        "Keep every comment of the original statement in each rewrite's sql, unchanged and next to the code it describes; do not drop, merge or reword comments.";

    /// <summary>
    /// Oracle 조인 문법 규칙의 공통 글(튜닝 <see cref="OracleJoinRule"/>·오류 고치기 <c>FixErrorCommand.FixErrorJoinRule</c> 이 const 조합으로 같이 쓴다): 쉼표 FROM·WHERE 조인 조건·<c>(+)</c>,
    /// 외부 조인 쪽 상수 조건의 <c>(+)</c>. 프롬프트 글만이다(결과가 Oracle 문법인지 검사하거나 바꾸지 않는다).
    /// </summary>
    internal const string OracleJoinSyntaxRule =
        "Oracle join syntax: list the tables in the FROM clause separated by commas, put every join condition in the WHERE clause, and mark an outer join with the (+) operator on the optional side. "
        + "Put (+) on every condition that belongs to the outer join (what was in the ON clause) and refers to the outer-joined table, including conditions against a constant, a literal or a bind variable such as t.status(+) = 'A' or t.k(+) = :v1; if you leave one out the outer join silently turns into an inner join and the result changes. "
        + "Do not put (+) on a filter that was in the WHERE clause and applies after the join, and a condition that only restricts the preserved (non-optional) table inside an ON clause cannot take (+), so keep that join in ANSI syntax. ";

    /// <summary>Oracle 문법으로 쓸 수 없을 때의 ANSI 예외와, 같은 쿼리 블록에 ANSI 와 <c>(+)</c> 를 섞지 말라는 제약(ORA-25156). 두 규칙이 공유한다.</summary>
    internal const string OracleJoinExceptionRule =
        "Use ANSI join syntax only when Oracle syntax cannot express the join, for example FULL OUTER JOIN, a partitioned outer join, LATERAL or APPLY, or a condition that (+) rejects (ORA-01417, ORA-01719, ORA-01799), and then state the reason in that proposal's rationale. "
        + "Never mix ANSI joins and (+) in one query block (ORA-25156): a query block that keeps an ANSI join must not use (+), so write every join of that block in ANSI. ";

    /// <summary>두 규칙이 공유하는 맺음: 가림 자리표시(<c>:vN</c>)와 주석 유지 규칙을 깨지 않는다.</summary>
    internal const string OracleJoinKeepRule =
        "Keep every bind variable token of the statement (such as :1, :name or :v1) exactly as it is; the rule about keeping comments still applies.";

    /// <summary>
    /// 튜닝, 설정이 Oracle 일 때: 제안하는 재작성 SQL 을 Oracle 조인 문법으로 쓴다(처음 요청과 이어 말하기 모두). 원래 문장이 ANSI 조인이어도 바꾸며 결과 집합은 같아야 한다.
    /// 설명 명령은 제안 SQL 이 없어 붙이지 않는다. 오류 고치기는 자기가 쓰거나 고치는 조인만 다루는 <c>FixErrorCommand.FixErrorJoinRule</c> 을 따로 쓴다.
    /// </summary>
    internal const string OracleJoinRule =
        "Write the sql of every rewrite you propose in " + OracleJoinSyntaxRule
        + "Do this even when the original statement uses ANSI joins (JOIN ... ON, LEFT or RIGHT OUTER JOIN): convert them, and the proposed SQL must return the same result set. "
        + OracleJoinExceptionRule
        + OracleJoinKeepRule;

    /// <summary>
    /// ANSI 조인 문법 규칙의 공통 글. <c>(+)</c> 가 붙은 조건은 상수 조건까지 ON 으로 옮기고, <c>(+)</c> 없는 조건은 조인 뒤 필터라 WHERE 에 둔다.
    /// </summary>
    internal const string AnsiJoinSyntaxRule =
        "ANSI join syntax: write every join in the FROM clause with JOIN ... ON, LEFT OUTER JOIN, RIGHT OUTER JOIN, FULL OUTER JOIN or CROSS JOIN, put each join condition in its ON clause and keep filters in the WHERE clause. "
        + "When you convert an Oracle outer join, move every condition that carries (+), including conditions against a constant, a literal or a bind variable such as t.status(+) = 'A' or t.k(+) = :v1, into that join's ON clause without the (+); if you leave one in the WHERE clause the outer join silently turns into an inner join and the result changes. "
        + "A condition on the outer-joined table without (+) is a filter applied after the join, so keep it in the WHERE clause. ";

    /// <summary>ANSI 문법으로 쓸 수 없을 때의 Oracle 예외와, 같은 쿼리 블록에 섞으면 안 되는 조합(쉼표 나열 + ANSI 는 ON 이 앞 표를 못 봄, ANSI + <c>(+)</c> 는 ORA-25156).</summary>
    internal const string AnsiJoinExceptionRule =
        "Use Oracle join syntax only when ANSI syntax cannot be used for the statement, and then state the reason in that proposal's rationale. "
        + "Never mix ANSI joins and (+) in one query block (ORA-25156), and do not put comma-separated tables and ANSI joins in one query block, because an ON clause cannot see a table listed before the comma (ORA-00904). ";

    /// <summary>튜닝, 설정이 ANSI 일 때: 제안하는 재작성 SQL 을 ANSI 조인 문법으로 쓴다. 원래 문장이 Oracle 조인이어도 바꾸며 결과 집합은 같아야 한다.</summary>
    internal const string AnsiJoinRule =
        "Write the sql of every rewrite you propose in " + AnsiJoinSyntaxRule
        + "Do this even when the original statement uses Oracle joins (comma-separated tables or (+)): convert them, and the proposed SQL must return the same result set. "
        + AnsiJoinExceptionRule
        + OracleJoinKeepRule;

    /// <summary>설정의 문법에 맞는 튜닝 조인 규칙.</summary>
    internal static string TuningJoinRule(AiJoinSyntax syntax) => syntax == AiJoinSyntax.Ansi ? AnsiJoinRule : OracleJoinRule;

    /// <summary>리터럴 값을 자리표시로 가렸다는 안내. 값은 싣지 않고 접두만 쓴다. 가린 주석이 있으면 주석 자리표시도 그대로 두라고 덧붙인다.</summary>
    private static string PlaceholderReminder(LiteralVault vault, bool statementOnly = false) =>
        (statementOnly
            ? $"Literal values in the statement above and in the tool results were replaced with placeholders such as {vault.Placeholder(1)}; the user's own message was not masked. Use the same placeholders unchanged when you pass SQL to the tools and when you write SQL in your answer; never guess the original values."
            : $"Literal values in the SQL were replaced with placeholders such as {vault.Placeholder(1)}. Use the same placeholders unchanged when you pass SQL to the tools and when you write SQL in your answer; never guess the original values.")
        + (vault.CommentCount == 0
            ? string.Empty
            : $" Comments were replaced with placeholders such as {LiteralVault.CommentPlaceholder(1, lineComment: false)} and {LiteralVault.CommentPlaceholder(1, lineComment: true)}; keep each comment placeholder exactly as written, in the same place, in every SQL you write.");
}
