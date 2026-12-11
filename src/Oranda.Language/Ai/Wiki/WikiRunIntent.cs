using System.Text.RegularExpressions;

namespace Oranda.Language.Ai.Wiki;

/// <summary>
/// 위키에 보낸 질문이 「돌려서 결과를 보여 달라」 는 뜻인지(사용자 결정 2026-12-11). 참이고 답이 조회 한 문장이면 새 탭에서 바로 실행한다.
/// 일부러 좁게 본다: 조회해·실행해·돌려·뽑아·보여줘 같은 낱말만 보고, 「실행하지 말고」·「SQL 보여줘」·「쿼리 뽑아줘」 처럼
/// 실행을 막거나 SQL 글만 달라는 글은 실행으로 보지 않는다. 조회 조건·만들어줘 같은 글도 아니다.
/// </summary>
public static partial class WikiRunIntent
{
    /// <summary>질문이 실행(조회)을 바라면 참.</summary>
    public static bool AsksToRun(string? question)
    {
        if (string.IsNullOrWhiteSpace(question))
        {
            return false;
        }

        var t = Spaces().Replace(question, string.Empty).ToLowerInvariant(); // 띄어쓰기 차이(「조회 해 줘」)를 없앤다
        if (DoNotRun().IsMatch(t))
        {
            return false;
        }

        if (StrongRun().IsMatch(t))
        {
            return true;
        }

        // 보여줘·뽑아 는 SQL 글 자체를 달라는 뜻일 수 있다(「쿼리 보여줘」): SQL 을 가리키는 말이 있으면 실행으로 보지 않는다.
        return WeakRun().IsMatch(t) && !SqlWords().IsMatch(t);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>실행을 막는 글: 「실행하지 말고」·「돌리지 마」·「실행은 말고」·「실행 없이」.</summary>
    [GeneratedRegex(@"실행하지|조회하지마|조회하지말|돌리지|(실행|조회)(은|는)?말고|(실행|조회)없이")]
    private static partial Regex DoNotRun();

    /// <summary>바로 돌려 달라는 글: 조회해·실행해·돌려(줘·봐·주세요).</summary>
    [GeneratedRegex(@"조회해|실행해|돌려(줘|주|봐)")]
    private static partial Regex StrongRun();

    /// <summary>결과를 보여 달라는 글일 수도 있는 것: 보여줘·보여주세요·뽑아(줘·봐).</summary>
    [GeneratedRegex(@"보여(줘|주)|뽑아(줘|주|봐)")]
    private static partial Regex WeakRun();

    /// <summary>SQL 글(이나 실행 계획)을 가리키는 말.</summary>
    [GeneratedRegex(@"쿼리|sql|문장|구문|스크립트|실행계획|플랜")]
    private static partial Regex SqlWords();
}
