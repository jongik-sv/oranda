using Oranda.Core.Ai.Wiki.Register;
using Oranda.Language.Ai.Wiki;

namespace Oranda.Language.Tests.Ai.Wiki.Register;

/// <summary>SQL 위키 스킬 틀이 위키 프롬프트와 같은 울타리 글자를 쓰는지.</summary>
public class SqlWikiTemplateFenceTests
{
    [Fact]
    public void Sql_skill_template_uses_wiki_prompt_fences()
    {
        var text = SqlWikiScaffold.ReadTemplate("sql.SKILL.md");
        Assert.Contains("```" + WikiPrompt.SqlFenceInfo, text);
        Assert.Contains("```" + WikiPrompt.BindsFenceInfo, text);
    }
}
