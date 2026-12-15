using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Language.Ai.Wiki;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>위키 질문 한 차례의 실행 범위(설계 2026-12-15-wiki-query-register §4).</summary>
/// <param name="Run">실행할 위키 항목(작업 폴더·방식·동의): 칩에서 고른 주 위키(팀) 또는 업무 SQL 위키(「내 SQL 위키만」).</param>
/// <param name="ReadDirectories">읽기만 더 여는 폴더(<c>--add-dir</c>): 켠 업무 SQL 폴더(실행 폴더 빼고) + 켠 참고 위키. 같은 폴더는 한 번, 순서 유지.</param>
/// <param name="Personal">프롬프트에 싣는 켠 업무(폴더가 있는 것, 기본 업무에 <see cref="WikiPromptWiki.IsDefault"/>).</param>
/// <param name="References">프롬프트에 싣는 켠 참고 위키(폴더가 있는 것, 많아야 <see cref="AiWikiSettings.MaxReferencesOn"/> 개).</param>
/// <param name="DefaultArea">
/// 기본 업무: 업무 SQL 위키를 골랐으면 그 업무, 아니면 접속에 정해 둔 업무(<see cref="AiWikiSettings.ExplicitAreaFor"/>, 폴더가 없어도). 없으면 null.
/// </param>
public sealed record WikiScopePlan(
    AiWikiEntry Run,
    IReadOnlyList<string> ReadDirectories,
    IReadOnlyList<WikiPromptWiki> Personal,
    IReadOnlyList<WikiPromptWiki> References,
    SqlWikiArea? DefaultArea);

/// <summary>
/// 위키 질문의 실행 폴더·더 여는 읽기 폴더·프롬프트의 개인·참고 위키 목록을 정한다(순수 함수, 설계 2026-12-15-wiki-query-register §4).
/// 칩에서 고른 위키 폴더(주 위키 또는 업무 SQL 위키)에서 돌고, 고른 위키가 없으면 위키 없이 간다. 개인·참고 위키는 읽기로만 더한다.
/// </summary>
public static class WikiScopePlanner
{
    /// <summary>
    /// 이 접속(null = 접속 없음)의 실행 범위. 칩에서 고른 위키(<see cref="AiWikiSettings.ActiveFor"/>)가 없으면 null(「없음」 = 위키 없이 일반 대화, 업무가 있어도 대신 돌지 않는다).
    /// 고른 위키가 업무 SQL 위키(<see cref="IsAreaEntry"/>)면 「내 SQL 위키만」: 그 폴더가 있을 때만 거기서 돌고 그 업무가 기본 업무다. 폴더가 없으면 null.
    /// 그 밖의 위키는 주 위키(팀)로 그 폴더에서 돌고 기본 업무는 접속에 정해 둔 업무(<see cref="AiWikiSettings.ExplicitAreaFor"/>, 마지막 업무로 대신하지 않는다)다.
    /// </summary>
    /// <param name="wiki">위키 설정.</param>
    /// <param name="connectionId">접속 id. null 이면 접속 없음.</param>
    /// <param name="directoryExists">폴더가 있는가(앱은 <see cref="Directory.Exists(string)"/>, 시험은 가짜).</param>
    public static WikiScopePlan? Plan(AiWikiSettings wiki, Guid? connectionId, Func<string, bool> directoryExists)
    {
        ArgumentNullException.ThrowIfNull(wiki);
        ArgumentNullException.ThrowIfNull(directoryExists);

        if (wiki.ActiveFor(connectionId) is not { } run)
        {
            return null;
        }

        var defaultArea = wiki.ExplicitAreaFor(connectionId);
        if (AreaOf(wiki, run) is { } own)
        {
            if (!directoryExists(own.SqlFolder))
            {
                return null; // 고른 업무 SQL 폴더가 없다: 다른 곳에서 대신 돌지 않는다
            }

            defaultArea = own;
        }

        var areas = wiki.AreasOnFor(connectionId).Where(a => a.Id != defaultArea?.Id).Prepend(defaultArea).OfType<SqlWikiArea>().Where(a => directoryExists(a.SqlFolder)).ToList();
        var references = wiki.ReferencesOnFor(connectionId).Where(r => directoryExists(r.Folder)).Take(AiWikiSettings.MaxReferencesOn).ToList();

        var read = new List<string>();
        foreach (var folder in areas.Select(a => a.SqlFolder).Concat(references.Select(r => r.Folder)))
        {
            if (!WikiNames.SameFolder(folder, run.Folder) && !read.Any(f => WikiNames.SameFolder(f, folder)))
            {
                read.Add(folder);
            }
        }

        return new WikiScopePlan(
            run,
            read,
            [.. areas.Select(a => new WikiPromptWiki(a.Name, a.SqlFolder, a.Id == defaultArea?.Id))],
            [.. references.Select(r => new WikiPromptWiki(r.Name, r.Folder))],
            defaultArea);
    }

    /// <summary>이 위키 항목이 어느 업무의 SQL 위키(<see cref="SqlWikiArea.SqlFolder"/>)인가.</summary>
    public static bool IsAreaEntry(AiWikiSettings wiki, AiWikiEntry entry)
    {
        ArgumentNullException.ThrowIfNull(wiki);
        ArgumentNullException.ThrowIfNull(entry);
        return AreaOf(wiki, entry) is not null;
    }

    /// <summary>이 위키 항목이 SQL 위키인 업무(<see cref="AiWikiSettings.Areas"/> 의 첫 것). 업무 SQL 위키가 아니면 null.</summary>
    private static SqlWikiArea? AreaOf(AiWikiSettings wiki, AiWikiEntry entry) => wiki.Areas.FirstOrDefault(a => WikiNames.SameFolder(entry.Folder, a.SqlFolder));
}
