using Oranda.Core.Ai.Manual;

namespace Oranda.Core.Tests.Ai.Manual;

/// <summary>LLM 없는 도움말 검색(<see cref="TextSearchIndex{T}"/>): 두 글자 조각·낱말 점수, 이름 4 : 흔히 쓰는 말 3 : 본문 1.</summary>
public sealed class TextSearchIndexTests
{
    private static SearchDocument<string> Doc(string item, string title, string[]? words = null, string body = "") =>
        new(item, [title], words ?? [], body);

    [Fact]
    public void Casual_request_finds_the_command_whose_name_shares_the_words_first()
    {
        var index = new TextSearchIndex<string>([
            Doc("작게", "글자 작게"),
            Doc("크게", "글자 크게"),
            Doc("결과", "결과 창"),
        ]);

        var hits = index.Search("글자 좀 크게 해줘", 5);

        Assert.Equal("크게", hits[0].Item);
        Assert.Equal("작게", hits[1].Item);
        Assert.DoesNotContain(hits, h => h.Item == "결과");
        Assert.All(hits, h => Assert.True(h.Score > 0));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("?!. ,")]
    public void Empty_or_symbol_only_query_gives_nothing(string query)
    {
        var index = new TextSearchIndex<string>([Doc("a", "글자 크게")]);
        Assert.Empty(index.Search(query, 5));
    }

    [Fact]
    public void Single_character_word_in_a_name_is_found()
    {
        var index = new TextSearchIndex<string>([Doc("락", "락"), Doc("다른", "결과 창")]);
        var hits = index.Search("락", 5);
        Assert.Equal("락", Assert.Single(hits).Item);
    }

    [Fact]
    public void Name_outweighs_common_words_which_outweigh_body()
    {
        var index = new TextSearchIndex<string>([
            Doc("본문", "가나", body: "zeta"),
            Doc("말", "가나", words: ["zeta"]),
            Doc("이름", "zeta"),
        ]);

        var hits = index.Search("zeta", 5);

        Assert.Equal(["이름", "말", "본문"], hits.Select(h => h.Item));
        Assert.Equal(4, hits[0].Score / hits[2].Score, 6);
        Assert.Equal(3, hits[1].Score / hits[2].Score, 6);
    }

    [Fact]
    public void Rare_piece_weighs_more_than_common_piece()
    {
        var index = new TextSearchIndex<string>([
            Doc("흔함1", "공통 가"), Doc("흔함2", "공통 나"), Doc("흔함3", "공통 다"), Doc("희귀", "공통 락"),
        ]);

        var hits = index.Search("공통 락", 4);

        Assert.Equal("희귀", hits[0].Item);
    }

    [Fact]
    public void Equal_scores_keep_insertion_order_and_limit_applies()
    {
        var index = new TextSearchIndex<string>([Doc("b", "same"), Doc("a", "same"), Doc("c", "same")]);
        Assert.Equal(["b", "a"], index.Search("same", 2).Select(h => h.Item));
    }

    [Fact]
    public void Search_is_case_insensitive_and_limit_zero_is_empty()
    {
        var index = new TextSearchIndex<string>([Doc("x", "Lock Monitor")]);
        Assert.Single(index.Search("LOCK", 5));
        Assert.Empty(index.Search("lock", 0));
    }
}
