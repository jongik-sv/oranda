using System.Reflection;
using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant.Search;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Manual;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;
using Oranda.Core.Connection;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary><c>read_manual</c>(설계 2026-12-16 ai-menu-help §3.1): 절·쪽 읽기, 자르기, 없는 쪽과 없는 절.</summary>
public class ReadManualHandlerTests
{
    private const string LongPage = "transfer/data-copy"; // 매뉴얼에서 가장 긴 쪽(약 6만 자)
    private const string RepeatedPage = "tools/monitor"; // 같은 제목의 절이 둘씩 있는 쪽

    [Fact]
    public async Task A_section_comes_with_its_text_title_url_and_the_sections_of_the_page()
    {
        var page = ManualLibrary.FindPage("plan/execution-plan")!;
        var section = page.Sections.First(s => s.Level == 2);

        var result = await ReadAsync(page.Page, section.Heading);

        Assert.Equal(page.Page, (string?)result["page"]);
        Assert.Equal(page.Title, (string?)result["title"]);
        Assert.Equal(section.Heading, (string?)result["section"]);
        Assert.Equal(section.Url, (string?)result["url"]); // 절로 바로 가는 공개 주소
        Assert.Equal(section.Text, (string?)result["text"]);
        Assert.False((bool)result["truncated"]!);
        Assert.Equal(page.Sections.Where(s => s.Level > 1).Select(s => s.Heading), Headings(result));
    }

    [Fact]
    public async Task A_whole_page_has_every_h2_once_under_its_heading()
    {
        var page = ManualLibrary.Pages.First(p =>
            p.Sections.Sum(s => s.Level == 3 ? 0 : s.Text.Length) < 8_000 && p.Sections.Any(s => s.Level == 3) && p.Sections.Count(s => s.Level == 2) > 1);

        var result = await ReadAsync(page.Page, null);

        var text = (string)result["text"]!;
        Assert.Null(result["section"]);
        Assert.Equal(page.Url, (string?)result["url"]);
        Assert.All(page.Sections.Where(s => s.Level == 2), s => Assert.Contains("## " + s.Heading + "\n", text, StringComparison.Ordinal));
        var h3 = page.Sections.First(s => s.Level == 3 && s.Text.Length > 20);
        Assert.Equal(text.IndexOf(h3.Text, StringComparison.Ordinal), text.LastIndexOf(h3.Text, StringComparison.Ordinal)); // h3 글이 두 번 나오지 않는다
        Assert.Contains(h3.Text, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Text_is_cut_at_12000_characters_and_marked()
    {
        var result = await ReadAsync(LongPage, null);

        Assert.True((bool)result["truncated"]!);
        Assert.Equal(12_000, ((string)result["text"]!).Length);
        Assert.NotEmpty(Headings(result)); // 절 하나를 골라 다시 읽을 수 있다
    }

    [Theory]
    [InlineData("/plan/execution-plan/")]
    [InlineData("  plan/execution-plan ")]
    [InlineData("https://jongik-sv.github.io/oranda/plan/execution-plan/")]
    public async Task A_page_may_be_written_as_a_path_or_a_link(string page)
    {
        Assert.Equal("plan/execution-plan", (string?)(await ReadAsync(page, null))["page"]);
    }

    [Fact]
    public async Task A_link_to_a_section_or_an_anchor_finds_the_section()
    {
        var section = ManualLibrary.FindPage("plan/execution-plan")!.Sections.First(s => s.Level == 2 && s.Anchor.Contains('-', StringComparison.Ordinal));

        Assert.Equal(section.Heading, (string?)(await ReadAsync(section.Url, null))["section"]);
        Assert.Equal(section.Heading, (string?)(await ReadAsync(section.Page, "#" + section.Anchor))["section"]);
        Assert.Equal(section.Heading, (string?)(await ReadAsync(section.Page, " " + section.Heading + " "))["section"]);
    }

    /// <summary>「오른쪽 탭」 은 세션 모니터와 Lock 모니터에 하나씩 있다. 첫 절만 주면 다른 창의 글을 그 창의 글로 답한다.</summary>
    [Fact]
    public async Task A_title_that_occurs_more_than_once_gives_every_section_with_its_parent_and_url()
    {
        var page = ManualLibrary.FindPage(RepeatedPage)!;
        var sections = page.Sections.Where(s => s.Heading == "오른쪽 탭").ToList();
        Assert.Equal(2, sections.Count);

        var result = await ReadAsync(RepeatedPage, "오른쪽 탭");

        var text = (string)result["text"]!;
        Assert.Equal("오른쪽 탭", (string?)result["section"]);
        Assert.Equal(page.Url, (string?)result["url"]); // 어느 절인지 모르는 주소 대신 쪽 주소. 절 주소는 글마다 있다
        Assert.All(sections, s => Assert.Contains($"## {s.Parent} > {s.Heading}\n{s.Url}\n\n{s.Text}", text, StringComparison.Ordinal));
        Assert.Equal(["세션 모니터 > 오른쪽 탭", "Lock 모니터 > 오른쪽 탭"], Headings(result).Where(h => h.EndsWith("오른쪽 탭", StringComparison.Ordinal)));
        Assert.Contains("2 sections", (string?)result["note"], StringComparison.Ordinal);
        Assert.False((bool)result["truncated"]!);
    }

    [Theory]
    [InlineData(RepeatedPage, "Lock 모니터 > 오른쪽 탭")]
    [InlineData(RepeatedPage, "#오른쪽-탭-1")]
    [InlineData(RepeatedPage, "오른쪽-탭-1")]
    [InlineData("https://jongik-sv.github.io/oranda/tools/monitor/#오른쪽-탭-1", null)]
    [InlineData("https://jongik-sv.github.io/oranda/tools/monitor/#%EC%98%A4%EB%A5%B8%EC%AA%BD-%ED%83%AD-1", null)]
    public async Task One_of_the_repeated_sections_can_be_asked_for(string page, string? section)
    {
        var expected = ManualLibrary.FindPage(RepeatedPage)!.Sections.Single(s => s is { Heading: "오른쪽 탭", Parent: "Lock 모니터" });

        var result = await ReadAsync(page, section);

        Assert.Equal(expected.Url, (string?)result["url"]);
        Assert.Equal(expected.Text, (string?)result["text"]);
        Assert.Equal("Lock 모니터 > 오른쪽 탭", (string?)result["section"]);
        Assert.Null(result["note"]);
    }

    /// <summary>한 절이 길어도 다른 절이 빠지지 않는다.</summary>
    [Fact]
    public void Long_repeated_sections_share_the_limit()
    {
        var page = ManualLibrary.Parse("a/b", $"---\ntitle: t\n---\n## 가\n### 절\n{new string('x', 20_000)}\n## 나\n### 절\n{new string('y', 100)}\n## 다\n### 절\n{new string('z', 20_000)}\n");

        var (text, truncated) = ReadManualHandler.Join(ManualLibrary.FindSections(page, "절"));

        Assert.True(truncated);
        Assert.InRange(text.Length, 11_000, ReadManualHandler.MaxTextChars);
        Assert.Contains("## 가 > 절", text, StringComparison.Ordinal);
        Assert.Contains(new string('y', 100), text, StringComparison.Ordinal); // 짧은 절은 온전하다
        Assert.InRange(text.Count(c => c == 'z'), 7_000, 8_000); // 앞 절이 남긴 몫을 쓴다
    }

    [Fact]
    public async Task A_missing_page_is_manual_not_found_with_three_similar_pages()
    {
        var output = await CallAsync("plan/실행-계획-보기", null);

        Assert.Equal(AgentErrorCodes.ManualNotFound, output.ErrorCode);
        Assert.True(output.AppWritten); // 글이 그대로 AI 에게 간다
        Assert.Contains("plan/execution-plan", output.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(3, ManualLibrary.Pages.Count(p => output.ErrorMessage!.Contains("\"" + p.Page + "\"", StringComparison.Ordinal)));
        Assert.True(output.ErrorMessage!.Length <= 300); // 게이트가 300자에서 자른다
    }

    [Fact]
    public async Task A_long_or_meaningless_page_name_is_still_a_short_error()
    {
        var output = await CallAsync(new string('x', 500), null);

        Assert.Equal(AgentErrorCodes.ManualNotFound, output.ErrorCode);
        Assert.True(output.ErrorMessage!.Length <= 300);
        Assert.Contains("search_oranda", output.ErrorMessage, StringComparison.Ordinal); // 비슷한 쪽이 없으면 찾으라고 한다
    }

    /// <summary>절 목록은 오류 글(게이트가 300자에서 자른다)에 다 들어가지 않으므로 결과로 준다.</summary>
    [Fact]
    public async Task A_missing_section_gives_every_section_of_that_page()
    {
        var page = ManualLibrary.FindPage(LongPage)!;

        var result = await ReadAsync(LongPage, "없는 절");

        Assert.Equal("없는 절", (string?)result["missing_section"]);
        Assert.Null(result["section"]);
        Assert.Equal(string.Empty, (string?)result["text"]); // 다른 절의 글을 그 절인 것처럼 주지 않는다
        Assert.Equal(page.Sections.Where(s => s.Level > 1).Select(s => s.Heading), Headings(result));
        Assert.True(string.Join(", ", Headings(result)).Length > 300);
    }

    [Fact]
    public async Task The_gate_gives_the_section_list_and_the_page_names_uncut()
    {
        var gate = AssistantTestGate.Create(new CountingDatabase(), [new ReadManualHandler()]);
        using var session = new AgentSession(new AgentRunScope("run-1", new ConnectionProfile(string.Empty, string.Empty, string.Empty, AiAccess: AiAccessLevel.Off),
            new AiContext(null, null, AiAccessLevel.Off)) { Assistant = true });

        var missingSection = await gate.CallToolAsync(session, AssistantToolNames.ReadManual, new JsonObject { ["page"] = LongPage, ["section"] = "없는 절" }, CancellationToken.None);
        var missingPage = await gate.CallToolAsync(session, AssistantToolNames.ReadManual, new JsonObject { ["page"] = "plan/실행-계획-보기" }, CancellationToken.None);

        Assert.Equal(AiToolJudgement.Allowed, missingSection.Judgement);
        Assert.Contains(ManualLibrary.FindPage(LongPage)!.Sections[^1].Heading, missingSection.Result.Text, StringComparison.Ordinal);
        Assert.Equal((AiToolJudgement.Denied, AgentErrorCodes.ManualNotFound), (missingPage.Judgement, missingPage.Note));
        Assert.Contains("plan/execution-plan", missingPage.Result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_handler_is_registered_for_the_gate()
    {
        var service = typeof(ReadManualHandler).GetCustomAttribute<OrandaServiceAttribute>();

        Assert.Equal(typeof(IAssistantToolHandler), service?.ServiceType);
        Assert.Equal(AssistantToolNames.ReadManual, new ReadManualHandler().ToolName);
    }

    private static IEnumerable<string> Headings(JsonObject result) => result["sections"]!.AsArray().Select(s => (string)s!);

    private static async Task<JsonObject> ReadAsync(string page, string? section)
    {
        var output = await CallAsync(page, section);
        Assert.Null(output.ErrorMessage);
        return output.Result!.AsObject();
    }

    private static async Task<AgentToolOutput> CallAsync(string page, string? section)
    {
        using var session = new AgentSession(new AgentRunScope("run-1", new ConnectionProfile("x", "u", "h/s"), new AiContext(null, null, AiAccessLevel.Off)) { Assistant = true });
        var args = new JsonObject { [AssistantFields.Page] = page };
        if (section is not null)
        {
            args[AssistantFields.Section] = section;
        }

        return await new ReadManualHandler().ExecuteAsync(new AssistantToolInvocation(session, args), CancellationToken.None);
    }
}
