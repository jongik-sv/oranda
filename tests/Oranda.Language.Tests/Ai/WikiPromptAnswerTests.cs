using Oranda.Core.Ai.Wiki;
using Oranda.Language.Ai.Wiki;

namespace Oranda.Language.Tests.Ai;

public sealed class WikiPromptAnswerTests
{
    [Fact]
    public void Skill_prompt_starts_with_the_skill_call_on_one_line()
    {
        var prompt = WikiPrompt.Build(new WikiPromptInput(WikiMode.Skill, "/wiki-sql", "지난달 반품\n건수", "Oracle", "SCOTT", null));

        Assert.StartsWith("/wiki-sql 지난달 반품 건수\n", prompt, StringComparison.Ordinal);
        Assert.Contains("DB: Oracle · 접속 스키마: SCOTT", prompt, StringComparison.Ordinal);
        Assert.Contains("지금 편집기 SQL: 없음", prompt, StringComparison.Ordinal);
        Assert.Contains("```sql oranda", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Skill_prompt_needs_a_skill_name()
    {
        Assert.Throws<ArgumentException>(() => WikiPrompt.Build(new WikiPromptInput(WikiMode.Skill, " ", "q", null, null, null)));
    }

    [Fact]
    public void Index_prompt_reads_index_first_and_ends_with_the_question()
    {
        var prompt = WikiPrompt.Build(new WikiPromptInput(WikiMode.Index, null, "공장별 반품", "Tibero", null, "SELECT 1 FROM DUAL"));

        Assert.StartsWith("이 폴더는 Karpathy 식 llm-wiki 다.", prompt, StringComparison.Ordinal);
        Assert.Contains("index.md 를 읽고", prompt, StringComparison.Ordinal);
        Assert.Contains("log.md 에도 적지 않는다", prompt, StringComparison.Ordinal);
        Assert.Contains("```sql\nSELECT 1 FROM DUAL\n```", prompt, StringComparison.Ordinal);
        Assert.Contains("접속 스키마: 모름", prompt, StringComparison.Ordinal);
        Assert.EndsWith("[질문]\n공장별 반품\n", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Index_prompt_starts_from_a_nested_index_file_relative_to_the_wiki_root()
    {
        var prompt = WikiPrompt.Build(new WikiPromptInput(WikiMode.Index, null, "공장별 반품", "Oracle", null, null, IndexPath: "modules/a/index.md"));

        Assert.Contains("- modules/a/index.md: 이 질문의 시작 index.", prompt, StringComparison.Ordinal);
        Assert.Contains("1. modules/a/index.md 를 읽고", prompt, StringComparison.Ordinal);
        Assert.Contains("이 폴더(위키 맨 위) 기준", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("1. index.md 를 읽고", prompt, StringComparison.Ordinal);
        Assert.EndsWith("[질문]\n공장별 반품\n", prompt, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("index.md")]
    [InlineData("../x/index.md")]
    public void Index_prompt_without_a_nested_start_file_is_unchanged(string? indexPath)
    {
        var plain = WikiPrompt.Build(new WikiPromptInput(WikiMode.Index, null, "q", null, null, null));

        Assert.Equal(plain, WikiPrompt.Build(new WikiPromptInput(WikiMode.Index, null, "q", null, null, null, IndexPath: indexPath)));
        Assert.Contains("- index.md: 모든 페이지의 링크와 한 줄 요약. 여기서 시작한다.", plain, StringComparison.Ordinal);
    }

    [Fact]
    public void Oranda_block_wins_over_a_later_plain_sql_block()
    {
        var result = WikiAnswer.Read("근거\n```sql oranda\nSELECT A FROM T;\n```\n참고\n```sql\nDELETE FROM T\n```\n");

        Assert.Equal(WikiAnswerKind.Query, result.Kind);
        Assert.Equal("SELECT A FROM T", result.Sql);
    }

    [Fact]
    public void Last_plain_sql_block_is_used_without_an_oranda_block()
    {
        var result = WikiAnswer.Read("```sql\nSELECT 1 FROM DUAL\n```\n고침:\n```SQL\nWITH X AS (SELECT 1 C FROM DUAL) SELECT C FROM X\n```");

        Assert.Equal(WikiAnswerKind.Query, result.Kind);
        Assert.StartsWith("WITH X", result.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_and_multiple_statements_are_told_apart()
    {
        Assert.Equal(WikiAnswerKind.Write, WikiAnswer.Read("```sql oranda\nUPDATE T SET A = 1\n```").Kind);
        var many = WikiAnswer.Read("```sql oranda\nSELECT 1 FROM DUAL;\nSELECT 2 FROM DUAL;\n```");
        Assert.Equal(WikiAnswerKind.MultipleStatements, many.Kind);
        Assert.Contains("SELECT 2", many.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Answer_without_sql_is_a_question_only_when_it_ends_with_one()
    {
        Assert.Equal(WikiAnswerKind.Question, WikiAnswer.Read("공정을 가릴까요, 전부 볼까요?\n").Kind);
        Assert.Equal(WikiAnswerKind.NoSql, WikiAnswer.Read("위키에서 찾지 못했습니다.").Kind);
        Assert.Equal(WikiAnswerKind.NoSql, WikiAnswer.Read("```sql oranda\n\n```").Kind);
        Assert.Equal(WikiAnswerKind.NoSql, WikiAnswer.Read("```python\nprint(1)\n```").Kind);
    }

    [Theory]
    [InlineData(WikiMode.Skill, "nl2sql")]
    [InlineData(WikiMode.Index, null)]
    public void Both_prompts_give_today_and_ask_for_sources_and_a_binds_block(WikiMode mode, string? skill)
    {
        var prompt = WikiPrompt.Build(new WikiPromptInput(mode, skill, "이번 달 입사자", "Oracle", "SCOTT", null, Today: new DateOnly(2026, 12, 11)));

        Assert.Contains("- 오늘: 2026-12-11\n", prompt, StringComparison.Ordinal);
        Assert.Contains(WikiPrompt.BindsInstruction, prompt, StringComparison.Ordinal);
        Assert.Contains("```binds oranda", prompt, StringComparison.Ordinal);
        Assert.Contains("SQL 에 그대로 두고 값으로 바꾸지 않는다", prompt, StringComparison.Ordinal);
        Assert.Contains(WikiPrompt.SourcesInstruction, prompt, StringComparison.Ordinal);
        Assert.Contains("\n/* 출처\n - 원본 쿼리: ", prompt, StringComparison.Ordinal);
        Assert.Contains("이미 /* 출처 주석으로 시작하면 그대로 두고 둘째 것을 더하지 않는다", prompt, StringComparison.Ordinal); // 스킬이 만든 것은 그대로(대비책)
        Assert.Contains("절대 경로 금지", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void A_leading_sources_comment_keeps_a_query_a_query_and_stays_in_the_text()
    {
        const string sql = "/* 출처\n - 원본 쿼리: queries/emp/EMP001.md (사원조회)\n - 테이블 설명: tables/EMP.md\n - 해석: 재직 = 퇴사일 없음\n*/\n"
            + "SELECT /*+ ADHOC EMP001 */ ename FROM EMP WHERE deptno = :DEPTNO";
        var result = WikiAnswer.Read("```sql oranda\n" + sql + "\n```");

        Assert.Equal(WikiAnswerKind.Query, result.Kind);
        Assert.Equal(sql, result.Sql);
        Assert.Equal(["DEPTNO"], result.BindNames);
    }

    [Fact]
    public void The_binds_block_gives_values_only_for_binds_in_the_statement()
    {
        var result = WikiAnswer.Read(
            "```sql oranda\nSELECT ename FROM EMP WHERE hiredate >= TO_DATE(:FR_DD, 'YYYYMMDD') AND hiredate < TO_DATE(:TO_DD, 'YYYYMMDD') AND deptno = :DEPTNO\n```\n"
            + "```binds oranda\n{\":fr_dd\": \"20261201\", \"TO_DD\": \"20261211\", \"DEPTNO\": 10, \"EMPNO\": \"7369\", \"X\": \"\"}\n```");

        Assert.Equal(WikiAnswerKind.Query, result.Kind);
        Assert.Contains(":FR_DD", result.Sql, StringComparison.Ordinal); // SQL 은 바꾸지 않는다
        Assert.Equal(2, result.Binds.Count); // 숫자 값·문장에 없는 이름·빈 값은 버린다
        Assert.Equal("20261201", result.Binds["FR_DD"]);
        Assert.Equal("20261211", result.Binds["to_dd"]);
        Assert.Equal(["DEPTNO"], result.MissingBinds);
    }

    [Theory]
    [InlineData("```binds oranda\n{not json\n```")]
    [InlineData("```binds oranda\n[\"20261201\"]\n```")]
    [InlineData("```binds\n{\"DEPTNO\":\"10\"}\n```")]
    [InlineData("")]
    public void A_missing_or_unreadable_binds_block_gives_no_values(string binds)
    {
        var result = WikiAnswer.Read("```sql oranda\nSELECT ename FROM EMP WHERE deptno = :DEPTNO\n```\n" + binds);

        Assert.Equal(WikiAnswerKind.Query, result.Kind);
        Assert.Empty(result.Binds);
        Assert.Equal(["DEPTNO"], result.MissingBinds);
    }
}
