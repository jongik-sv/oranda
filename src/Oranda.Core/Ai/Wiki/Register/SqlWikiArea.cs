namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>쿼리를 모아 두는 업무 하나(설정 <c>ai.wiki.areas</c>).</summary>
/// <param name="Id">id.</param>
/// <param name="Name">업무 이름(예: 원자재).</param>
/// <param name="Home">업무 홈 폴더 절대 경로. 사용자가 고른다.</param>
public sealed record SqlWikiArea(Guid Id, string Name, string Home)
{
    /// <summary>개인 위키 폴더(<c>&lt;Home&gt;/SQL</c>).</summary>
    public string SqlFolder => Path.Combine(Home, SqlWikiLayout.FolderName);
}
