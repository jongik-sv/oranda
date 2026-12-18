using System.Text.RegularExpressions;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Tests.Shell;
using Oranda.Core.Ai.Manual;

namespace Oranda.App.Tests.Manual;

/// <summary>
/// 메뉴와 AI 는 앞에 있는 문서에만 명령을 쓴다(<see cref="AssistantVisibleDocument"/>). 그런 명령의 설명표 「쓸 수 있을 때」(<c>when</c>)는
/// 「…탭이 열려 있을 때」·「…탭이 활성일 때」 가 아니라 「…탭이 앞에 있을 때」 다: 열려 있어도, 편집기 호스트의 활성 탭이어도 다른 문서 뒤에 있으면 회색이다
/// (앞 화면 규칙 후속, 2026-12-18).
/// </summary>
public sealed partial class CommandHelpFrontRuleTests
{
    [Fact]
    public void Help_of_commands_for_the_document_in_front_says_in_front_not_open()
    {
        var registry = ShellTestHelpers.CreateCommandRegistry();
        var checkedCount = 0;
        var wrong = new List<string>();
        foreach (var command in registry.Commands.Where(AssistantVisibleDocument.TargetsDocument))
        {
            if (CommandHelpTable.Find(command.Id) is not { } help)
            {
                continue;
            }

            checkedCount++;
            if (OpenOrActive().IsMatch(help.When))
            {
                wrong.Add(help.Id + ": " + help.When);
            }
        }

        Assert.True(checkedCount >= 100, $"앞에 있는 문서에 쓰는 명령의 설명이 {checkedCount}개뿐이다. 고르는 길이 깨졌다.");
        Assert.True(wrong.Count == 0, "앞에 있는 문서에만 쓰는 명령인데 설명이 「열려 있을 때」·「활성일 때」 라고 한다:" + Environment.NewLine + string.Join(Environment.NewLine, wrong));
    }

    /// <summary>「SQL 편집기 탭이 하나 이상 열려 있을 때」·「…편집기 탭이 열려 있고 …」·「SQL 편집기 탭이 활성일 때」·「MyBatis 문서가 활성이고 …」 같은 말.</summary>
    [GeneratedRegex("탭이 (?:하나 이상 )?열려 있|(?:탭이|문서가|작업 공간이) 활성", RegexOptions.CultureInvariant)]
    private static partial Regex OpenOrActive();
}
