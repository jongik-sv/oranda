using Oranda.Core.Ai.A2ui;

namespace Oranda.Core.Tests.Ai.A2ui;

/// <summary>
/// 답 글에서 A2UI 블록 나누기. <see cref="Official"/> 은 공식 적합성 사례(<c>a2ui-project/a2ui</c>,
/// <c>agent/direct_json/response_parser.yaml</c> 의 unwrap, Apache-2.0)를 옮긴 것이다.
/// </summary>
public sealed class A2uiSplitterTests
{
    private const string Delete = "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]";

    public static TheoryData<string, string, A2uiPart[]> Official => new()
    {
        { "text_before_between_and_after_blocks", "Here is the first surface.\n<a2ui-json>[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]</a2ui-json>\nAnd here is the second.\n<a2ui-json>[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s2\"}}]</a2ui-json>\nThat is everything.", [new A2uiPart("Here is the first surface.", null), new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]"), new A2uiPart("And here is the second.", null), new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s2\"}}]"), new A2uiPart("That is everything.", null)] },
        { "block_with_no_surrounding_text", "<a2ui-json>[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]</a2ui-json>", [new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]")] },
        { "response_without_tags_is_one_text_part", "No interface this turn, just an answer.", [new A2uiPart("No interface this turn, just an answer.", null)] },
        { "empty_response_has_no_parts", "", [] },
        { "unterminated_block_is_not_final", "Here it comes.\n<a2ui-json>[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}", [new A2uiPart("Here it comes.", null), new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}", Closed: false)] },
        { "close_tag_inside_a_string_does_not_end_the_block", "<a2ui-json>[{\"version\": \"1.0\", \"updateComponents\": {\"surfaceId\": \"s1\", \"components\": [{\"id\": \"root\", \"component\": \"Text\", \"text\": \"</a2ui-json>\"}]}}]</a2ui-json>", [new A2uiPart(null, "[{\"version\": \"1.0\", \"updateComponents\": {\"surfaceId\": \"s1\", \"components\": [{\"id\": \"root\", \"component\": \"Text\", \"text\": \"</a2ui-json>\"}]}}]")] },
        { "markdown_fence_inside_block_stripped", "<a2ui-json>\n```json\n[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]\n```\n</a2ui-json>", [new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]")] },
        { "inline_code_tags_stripped", "`<a2ui-json>`\n[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]\n`</a2ui-json>`", [new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]")] },
        { "inline_code_around_block_stripped", "`<a2ui-json>\n[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]\n</a2ui-json>`", [new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]")] },
        { "fenced_open_with_close_tag", "Here is the surface.\n```json\n[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]\n</a2ui-json>\n```", [new A2uiPart("Here is the surface.", null), new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]")] },
        { "closed_fence_before_close_tag", "Here is the surface.\n```json\n[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]\n```\n</a2ui-json>", [new A2uiPart("Here is the surface.", null), new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]")] },
        { "bare_payload_with_close_tag", "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]\n</a2ui-json>", [new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]")] },
        { "prose_before_bare_payload_with_close_tag", "Here is the surface.\n[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]\n</a2ui-json>", [new A2uiPart("Here is the surface.", null), new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]")] },
        { "close_tag_in_prose_stays_text", "Close every block with </a2ui-json> when you are done.", [new A2uiPart("Close every block with </a2ui-json> when you are done.", null)] },
        { "stray_close_tag_in_prose_then_recovered_payload", "Remember to close with </a2ui-json> at the end.\n[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]\n</a2ui-json>", [new A2uiPart("Remember to close with </a2ui-json> at the end.", null), new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]")] },
        { "prose_with_punctuation_before_payload_with_close_tag", "Sure (here is the layout [v1] where x = 1):\n[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]\n</a2ui-json>", [new A2uiPart("Sure (here is the layout [v1] where x = 1):", null), new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]")] },
        { "close_tag_inside_string_without_open_tag", "[{\"version\": \"1.0\", \"updateComponents\": {\"surfaceId\": \"s1\", \"components\": [{\"id\": \"root\", \"component\": \"Text\", \"text\": \"</a2ui-json>\"}]}}]\n</a2ui-json>", [new A2uiPart(null, "[{\"version\": \"1.0\", \"updateComponents\": {\"surfaceId\": \"s1\", \"components\": [{\"id\": \"root\", \"component\": \"Text\", \"text\": \"</a2ui-json>\"}]}}]")] },
        { "inline_backticks_in_prose_before_payload_with_close_tag", "Do not wrap the block in ``` fences.\n[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]\n</a2ui-json>", [new A2uiPart("Do not wrap the block in ``` fences.", null), new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]")] },
        { "close_tag_after_comment_marker_in_string", "<a2ui-json>[{\"version\": \"1.0\", \"updateComponents\": {\"surfaceId\": \"s1\", \"components\": [{\"id\": \"root\", \"component\": \"Text\", \"text\": \"https://example.com -- note\"}]}}]</a2ui-json>\nTrailing text.", [new A2uiPart(null, "[{\"version\": \"1.0\", \"updateComponents\": {\"surfaceId\": \"s1\", \"components\": [{\"id\": \"root\", \"component\": \"Text\", \"text\": \"https://example.com -- note\"}]}}]"), new A2uiPart("Trailing text.", null)] },
        { "backtick_in_text_kept", "Use `Text` for labels.\n<a2ui-json>\n[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]\n</a2ui-json>", [new A2uiPart("Use `Text` for labels.", null), new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]")] },
        { "attributes_on_open_tag_tolerated", "<a2ui-json version=\"v1.0\">[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]</a2ui-json>", [new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]")] },
        { "whitespace_only_text_run_dropped", "<a2ui-json>[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]</a2ui-json>\n\n<a2ui-json>[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s2\"}}]</a2ui-json>", [new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s1\"}}]"), new A2uiPart(null, "[{\"version\": \"1.0\", \"deleteSurface\": {\"surfaceId\": \"s2\"}}]")] },
    };

    [Theory]
    [MemberData(nameof(Official))]
    public void Official_unwrap_cases(string name, string input, A2uiPart[] expected)
    {
        Assert.NotEmpty(name);
        Assert.Equal(expected, A2uiSplitter.Split(input));
    }

    [Theory]
    [MemberData(nameof(Official))]
    public void The_answer_splits_the_same_way_when_it_arrives_one_character_at_a_time(string name, string input, A2uiPart[] expected)
    {
        Assert.NotEmpty(name);
        var splitter = new A2uiSplitter();
        foreach (var c in input)
        {
            splitter.Append(c.ToString());
        }

        splitter.Complete();
        Assert.Equal(expected, splitter.Parts);
    }

    [Fact]
    public void A_block_is_open_until_its_close_tag_arrives()
    {
        var splitter = new A2uiSplitter();
        splitter.Append("고르세요.\n<a2ui-js");
        Assert.Equal([new A2uiPart("고르세요.", null)], splitter.Parts); // 반쯤 온 태그는 보이지 않는다
        splitter.Append("on>\n[{\"version\"");
        Assert.Equal([new A2uiPart("고르세요.", null), new A2uiPart(null, "[{\"version\"", Closed: false)], splitter.Parts);
        splitter.Append(": \"1.0\"}]</a2ui-");
        Assert.False(splitter.Parts[^1].Closed);
        splitter.Append("json>\n끝");
        Assert.Equal([new A2uiPart("고르세요.", null), new A2uiPart(null, "[{\"version\": \"1.0\"}]"), new A2uiPart("끝", null)], splitter.Parts);
    }

    [Theory]
    [InlineData("A2UI 는 <a2ui-json> 태그로 화면을 보냅니다. 다음 글")]
    [InlineData("`<a2ui-json>` 블록 안에 JSON 을 넣습니다.")]
    [InlineData("태그 이름은 <a2ui-json>")]
    [InlineData("<a2ui-jsonp> 는 다른 태그입니다 [1]")]
    public void A_tag_only_mentioned_in_prose_stays_text(string text)
    {
        Assert.Equal([new A2uiPart(text, null)], A2uiSplitter.Split(text));
        var splitter = new A2uiSplitter();
        foreach (var c in text + " 그리고 더 씁니다")
        {
            splitter.Append(c.ToString());
        }

        Assert.Equal([new A2uiPart(text + " 그리고 더 씁니다", null)], splitter.Parts);
    }

    [Fact]
    public void Broken_quotes_do_not_swallow_the_rest_of_the_answer()
    {
        var parts = A2uiSplitter.Split("<a2ui-json>[{\"version: 1}]</a2ui-json> 뒤 글");
        Assert.Equal([new A2uiPart(null, "[{\"version: 1}]"), new A2uiPart("뒤 글", null)], parts);
    }

    [Fact]
    public void A_code_example_in_the_answer_is_not_taken_for_a_block()
    {
        const string Text = "예:\n```json\n{\"a\": 1}\n```\n이 JSON 은 설명입니다.";
        Assert.False(A2uiSplitter.MayHaveBlock(Text));
        Assert.Equal([new A2uiPart(Text, null)], A2uiSplitter.Split(Text));
        Assert.Equal(
            [new A2uiPart(Text, null), new A2uiPart(null, Delete)],
            A2uiSplitter.Split(Text + "\n" + Delete + "\n</a2ui-json>"));
    }
}
