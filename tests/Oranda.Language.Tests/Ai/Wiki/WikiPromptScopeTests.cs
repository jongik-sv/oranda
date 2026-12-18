using Oranda.Core.Ai.Wiki;
using Oranda.Language.Ai.Wiki;

namespace Oranda.Language.Tests.Ai.Wiki;

public sealed class WikiPromptScopeTests
{
    private static readonly WikiPromptWiki Raw = new("원자재", "/w/원자재/SQL", true);
    private static readonly WikiPromptWiki Product = new("제품", "/w/제품/SQL");

    private static WikiPromptInput Input(WikiMode mode, IReadOnlyList<WikiPromptWiki>? personal = null, IReadOnlyList<WikiPromptWiki>? refs = null)
        => new(mode, "wiki-sql", "지난달 반품", "Oracle", "SCOTT", null, Personal: personal, References: refs);

    [Theory]
    [InlineData(WikiMode.Skill)]
    [InlineData(WikiMode.Index)]
    public void Empty_scope_keeps_prompt_unchanged(WikiMode mode)
    {
        var plain = new WikiPromptInput(mode, "wiki-sql", "지난달 반품", "Oracle", "SCOTT", null);
        var expected = WikiPrompt.Build(plain);
        Assert.Equal(expected, WikiPrompt.Build(Input(mode)));
        Assert.Equal(expected, WikiPrompt.Build(Input(mode, [], [])));
        Assert.Equal(WikiPrompt.BuildFollowUp(plain), WikiPrompt.BuildFollowUp(Input(mode, [], [])));
    }

    [Fact]
    public void Personal_block_lists_areas_with_default_marked()
    {
        var prompt = WikiPrompt.Build(Input(WikiMode.Skill, [Raw, Product]));
        Assert.Contains("개인 SQL 위키", prompt, StringComparison.Ordinal);
        Assert.Contains("원자재 (기본)", prompt, StringComparison.Ordinal);
        Assert.Contains("/w/원자재/SQL", prompt, StringComparison.Ordinal);
        Assert.Contains("- 제품: /w/제품/SQL", prompt, StringComparison.Ordinal);
        Assert.Contains("index.md → concepts/ → tables/ → queries/", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Block_sits_after_oranda_info_and_before_answer_format()
    {
        foreach (var mode in new[] { WikiMode.Skill, WikiMode.Index })
        {
            var prompt = WikiPrompt.Build(Input(mode, [Raw]));
            var info = prompt.IndexOf("[Oranda 에서 온 정보]", StringComparison.Ordinal);
            var block = prompt.IndexOf("개인 SQL 위키 (읽기만", StringComparison.Ordinal);
            var format = prompt.IndexOf("[답 형식]", StringComparison.Ordinal);
            Assert.True(info < block && block < format);
        }
    }

    [Fact]
    public void One_area_never_asks_which_area()
    {
        var prompt = WikiPrompt.Build(Input(WikiMode.Index, [Raw]));
        Assert.Contains("업무를 되묻지 않는다", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("어느 업무", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_areas_ask_when_ambiguous()
    {
        var prompt = WikiPrompt.Build(Input(WikiMode.Index, [Raw, Product]));
        Assert.Contains("어느 업무", prompt, StringComparison.Ordinal);
        Assert.Contains("SQL 을 만들기 전에", prompt, StringComparison.Ordinal);
        Assert.Contains("답에 업무 이름", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("업무를 되묻지 않는다", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Pending_review_is_marked_in_sources()
    {
        var prompt = WikiPrompt.Build(Input(WikiMode.Skill, [Raw]));
        Assert.Contains("status: pending-review", prompt, StringComparison.Ordinal);
        Assert.Contains("검토 전", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void References_are_read_only_and_not_sql_basis()
    {
        var prompt = WikiPrompt.Build(Input(WikiMode.Skill, null, [new WikiPromptWiki("원자재 업무 메모", "/w/원자재/notes")]));
        Assert.Contains("참고 위키", prompt, StringComparison.Ordinal);
        Assert.Contains("읽기만", prompt, StringComparison.Ordinal);
        Assert.Contains("고치지 않는다", prompt, StringComparison.Ordinal);
        Assert.Contains("- 원자재 업무 메모: /w/원자재/notes", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("개인 SQL 위키", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("pending-review", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Follow_up_includes_scope_block_too()
    {
        var prompt = WikiPrompt.BuildFollowUp(Input(WikiMode.Skill, [Raw, Product], [new WikiPromptWiki("메모", "/w/notes")]));
        Assert.Contains("개인 SQL 위키", prompt, StringComparison.Ordinal);
        Assert.Contains("참고 위키", prompt, StringComparison.Ordinal);
        Assert.True(prompt.IndexOf("참고 위키", StringComparison.Ordinal) < prompt.IndexOf("[답 형식]", StringComparison.Ordinal));
    }

    /// <summary>사용자 결정 2026-12-18: 뜻은 팀 위키를 따르고, 다른 뜻은 가정과 출처 주석에 남긴다. 본보기 쿼리는 검토한 것부터.</summary>
    [Theory]
    [InlineData(WikiMode.Skill)]
    [InlineData(WikiMode.Index)]
    public void Team_wiki_wins_on_meanings_and_reviewed_queries_come_first(WikiMode mode)
    {
        var prompt = WikiPrompt.Build(Input(mode, [Raw, Product], [new WikiPromptWiki("메모", "/w/notes")]));
        Assert.Contains(WikiPrompt.TeamPriority, prompt, StringComparison.Ordinal);
        Assert.Contains("뜻은 팀 위키를 따른다", prompt, StringComparison.Ordinal);
        Assert.Contains("답의 가정에", prompt, StringComparison.Ordinal);
        Assert.Contains("출처 주석의 해석 줄", prompt, StringComparison.Ordinal);
        Assert.True(prompt.IndexOf("검토한 쿼리", StringComparison.Ordinal) < prompt.IndexOf("pending-review 쿼리는 마지막", StringComparison.Ordinal));
        Assert.Contains("뜻이 다르면 팀 위키·개인 SQL 위키를 따른다", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain(WikiPrompt.PersonalOnlyPriority, prompt, StringComparison.Ordinal);
    }

    /// <summary>「내 SQL 위키만」 에는 따를 팀 위키가 없다: 기본 업무의 위키가 기준이다.</summary>
    [Fact]
    public void Personal_only_follows_the_default_area()
    {
        var prompt = WikiPrompt.Build(Input(WikiMode.Index, [Raw, Product], [new WikiPromptWiki("메모", "/w/notes")]) with { PersonalOnly = true });
        Assert.Contains(WikiPrompt.PersonalOnlyPriority, prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("팀 위키를 따른다", prompt, StringComparison.Ordinal);
        Assert.Contains("뜻이 다르면 개인 SQL 위키를 따른다", prompt, StringComparison.Ordinal);
        Assert.Contains("검토한 쿼리", prompt, StringComparison.Ordinal);
    }

    /// <summary>앱 도구를 붙인 대화 위키 차례(설계 2026-12-18 wiki-app-tools §B): 앱에 대한 부탁이면 SQL 대신 앱 도구로 처리하라는 줄을 [답 형식] 앞에 싣는다. 이어 묻기도 같다.</summary>
    [Theory]
    [InlineData(WikiMode.Skill)]
    [InlineData(WikiMode.Index)]
    public void App_tools_line_is_only_in_chat_turns_with_app_tools(WikiMode mode)
    {
        var plain = new WikiPromptInput(mode, "wiki-sql", "세션 모니터 열어줘", "Oracle", "SCOTT", null);
        var app = plain with { AppTools = true };

        foreach (var (with, without) in new[] { (WikiPrompt.Build(app), WikiPrompt.Build(plain)), (WikiPrompt.BuildFollowUp(app), WikiPrompt.BuildFollowUp(plain)) })
        {
            Assert.DoesNotContain(WikiPrompt.AppToolsInstruction, without, StringComparison.Ordinal);
            Assert.DoesNotContain("mcp__orandactl__", without, StringComparison.Ordinal);
            var line = with.IndexOf(WikiPrompt.AppToolsInstruction, StringComparison.Ordinal);
            Assert.True(line > 0);
            Assert.True(line < with.IndexOf("[답 형식]", StringComparison.Ordinal));
            Assert.Equal(without, with.Remove(line, WikiPrompt.AppToolsInstruction.Length)); // 다른 글은 그대로
        }

        Assert.Contains("mcp__orandactl__", WikiPrompt.AppToolsInstruction, StringComparison.Ordinal);
        Assert.Contains("카드", WikiPrompt.AppToolsInstruction, StringComparison.Ordinal);
        Assert.Contains("list_buttons", WikiPrompt.AppToolsInstruction, StringComparison.Ordinal); // 단추 누르기를 앱 부탁이라 했으면 그 도구도 알린다
        Assert.Contains("press_button", WikiPrompt.AppToolsInstruction, StringComparison.Ordinal);
        Assert.Contains("확인 창", WikiPrompt.AppToolsInstruction, StringComparison.Ordinal); // 대화상자가 열려 있으면 needs_user 는 카드가 아니라 확인 창
        Assert.InRange(WikiPrompt.AppToolsInstruction.Length, 1, 420); // 대화 위키 차례마다 붙는다: 도구 설명과 겹치는 말은 빼고 짧게(2026-12-18 처음 글은 약 700자)
        Assert.StartsWith("/wiki-sql ", WikiPrompt.Build(app with { Mode = WikiMode.Skill }), StringComparison.Ordinal); // 스킬 호출은 여전히 첫머리
    }
}
