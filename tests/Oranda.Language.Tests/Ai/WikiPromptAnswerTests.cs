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
}
