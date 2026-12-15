using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.Language.Tests.Ai.Wiki.Register;

/// <summary>위키 점검 프롬프트: ① 스킬이면 <c>/sql-lint</c> 를 부르고, ② index.md 면 <c>sql-lint.SKILL.md</c> 틀의 본문(YAML 머리를 뺀 것)을 지시로 넣는다.</summary>
public class SqlWikiLintPromptTests
{
    [Fact]
    public void Lint_skill_mode_prompt_calls_sql_lint()
    {
        Assert.Equal("/sql-lint 위키를 점검하고 보고만 한다. 파일은 고치지 않는다.", SqlWikiPrompts.Lint(WikiMode.Skill));
    }

    [Fact]
    public void Lint_index_mode_prompt_inlines_template()
    {
        var text = SqlWikiPrompts.Lint(WikiMode.Index);

        var template = SqlWikiScaffold.ReadTemplate("sql-lint.SKILL.md");
        var body = template[(template.IndexOf("\n---\n", 4, StringComparison.Ordinal) + 5)..].TrimStart('\n');
        Assert.Equal(body, text); // 본문만: YAML 머리(---…---)와 앞 빈 줄을 뺀다
        Assert.StartsWith("# 위키 점검", text, StringComparison.Ordinal);
        Assert.DoesNotContain("allowed-tools", text, StringComparison.Ordinal);
        Assert.DoesNotContain("name: sql-lint", text, StringComparison.Ordinal);
        Assert.Contains("## 점검 항목", text, StringComparison.Ordinal);
        Assert.Contains("파일을 고치지 않는다", text, StringComparison.Ordinal);
        Assert.False(text.StartsWith('/'), "② 방식은 스킬을 부르지 않는다");
    }
}
