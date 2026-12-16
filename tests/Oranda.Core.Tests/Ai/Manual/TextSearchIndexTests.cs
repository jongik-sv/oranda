using Oranda.Core.Ai.Manual;

namespace Oranda.Core.Tests.Ai.Manual;

/// <summary>LLM 없는 도움말 검색(<see cref="TextSearchIndex{T}"/>): 두 글자 조각·낱말 점수, 이름 &gt; 흔히 쓰는 말 &gt; 본문, 본문 길이, 부탁하는 말과 조사.</summary>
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
        Assert.True(hits[0].Score > hits[1].Score && hits[1].Score > hits[2].Score);
    }

    [Fact]
    public void A_word_in_a_short_text_weighs_more_than_in_a_long_one()
    {
        var index = new TextSearchIndex<string>([
            Doc("긴 글", "가", body: "zeta " + string.Join(' ', Enumerable.Range(0, 200).Select(i => "filler" + i))),
            Doc("짧은 글", "나", body: "zeta filler"),
        ]);

        Assert.Equal(["짧은 글", "긴 글"], index.Search("zeta", 5).Select(h => h.Item));
    }

    /// <summary>한 낱말이 이름·말·본문에 모두 나오는 문서보다, 물은 낱말 둘이 하나씩 다 나오는 문서가 앞선다.</summary>
    [Fact]
    public void Two_matching_words_beat_one_word_that_is_everywhere()
    {
        var index = new TextSearchIndex<string>([
            Doc("한 낱말", "alpha", words: ["alpha"], body: "alpha"),
            Doc("두 낱말", "가", words: ["alpha", "omega"]),
            Doc("다른 것", "omega"),
        ]);

        Assert.Equal("두 낱말", index.Search("alpha omega", 5)[0].Item);
    }

    /// <summary>온 낱말이 같은 것이 조각만 같은 것보다 앞선다.</summary>
    [Fact]
    public void A_whole_word_weighs_more_than_its_pieces()
    {
        var index = new TextSearchIndex<string>([Doc("조각", "abx xbc"), Doc("낱말", "abc zzzz")]);

        var hits = index.Search("abc", 5);

        Assert.Equal("낱말", hits[0].Item);
        Assert.True(hits[0].Score > 2 * hits[1].Score);
    }

    /// <summary>「보여줘」「어떻게」는 무엇을 찾는지 말하지 않는다. 그 말이 본문에 있는 문서가 올라오지 않는다.</summary>
    [Theory]
    [InlineData("락 좀 보여줘")]
    [InlineData("락 어떻게 해")]
    [InlineData("show me the 락 please")]
    public void Words_that_only_ask_are_ignored(string query)
    {
        var index = new TextSearchIndex<string>([
            Doc("부탁", "창", body: "이렇게 보여줘 어떻게 좀 해 show me the please"),
            Doc("락", "락"),
        ]);

        Assert.Equal("락", Assert.Single(index.Search(query, 5)).Item);
    }

    [Fact]
    public void A_query_of_only_asking_words_is_still_searched()
    {
        var index = new TextSearchIndex<string>([Doc("a", "방법 모음"), Doc("b", "결과 창")]);
        Assert.Equal("a", Assert.Single(index.Search("방법", 5)).Item);
    }

    /// <summary>「접속은」의 조사가 드문 낱말로 세어지면 「접속은」이 든 긴 글이 이름이 「접속」인 문서를 이긴다.</summary>
    [Fact]
    public void A_particle_does_not_make_a_word_rare()
    {
        var index = new TextSearchIndex<string>([
            Doc("글", "커밋", body: "접속은"),
            Doc("이름", "처음 접속"),
            Doc("다른1", "접속 목록"), Doc("다른2", "접속 추가"), Doc("다른3", "접속 정리"),
        ]);

        Assert.Equal("이름", index.Search("처음 접속은", 5)[0].Item);
        Assert.Equal("글", index.Search("접속은", 5)[^1].Item);
    }

    /// <summary>조사처럼 끝나지만 뗀 꼴이 색인에 없으면 그대로 찾는다.</summary>
    [Fact]
    public void A_word_that_only_looks_like_it_has_a_particle_is_kept()
    {
        var index = new TextSearchIndex<string>([Doc("레이아웃", "기본 그대로"), Doc("다른", "결과 창")]);
        Assert.Equal("레이아웃", Assert.Single(index.Search("그대로", 5)).Item);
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
