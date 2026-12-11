using Oranda.Language.Ai.Wiki;

namespace Oranda.Language.Tests.Ai;

/// <summary>위키 질문의 실행 의도(사용자 결정 2026-12-11): 좁게 본다 — 조회해·실행해·돌려·뽑아·보여줘만, SQL 글을 달라거나 실행을 막는 글은 아니다.</summary>
public sealed class WikiRunIntentTests
{
    [Theory]
    [InlineData("10번 부서 사원 조회해줘")]
    [InlineData("EMP 조회 해 줘")]
    [InlineData("지난달 입사자 조회해서 보여줘")]
    [InlineData("이 쿼리 실행해줘")]
    [InlineData("DEPT 한번 돌려 줘")]
    [InlineData("부서별 인원 뽑아줘")]
    [InlineData("부서별 인원 보여주세요")]
    public void Run_words_ask_to_run(string question)
    {
        Assert.True(WikiRunIntent.AsksToRun(question));
    }

    [Theory]
    [InlineData("조회 조건 설명해줘")]
    [InlineData("부서별 사원 수 쿼리 만들어줘")]
    [InlineData("부서별 사원 수")]
    [InlineData("SQL 보여줘")]
    [InlineData("부서별 인원 쿼리 뽑아줘")]
    [InlineData("실행하지 말고 조회해줘")]
    [InlineData("실행은 말고 SQL 만")]
    [InlineData("EMP 실행계획 보여줘")]
    [InlineData("")]
    [InlineData(null)]
    public void Other_questions_do_not_ask_to_run(string? question)
    {
        Assert.False(WikiRunIntent.AsksToRun(question));
    }
}
