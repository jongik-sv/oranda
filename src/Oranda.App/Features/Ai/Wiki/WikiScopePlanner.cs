using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Language.Ai.Wiki;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>위키 질문 한 차례의 실행 범위(설계 2026-12-15-wiki-query-register §4).</summary>
/// <param name="Run">실행할 위키 항목(작업 폴더·방식·동의). 주 위키(팀), 없으면 기본 업무 SQL 위키 항목.</param>
/// <param name="ReadDirectories">읽기만 더 여는 폴더(<c>--add-dir</c>): 켠 업무 SQL 폴더(실행 폴더 빼고) + 켠 참고 위키. 같은 폴더는 한 번, 순서 유지.</param>
/// <param name="Personal">프롬프트에 싣는 켠 업무(폴더가 있는 것, 기본 업무에 <see cref="WikiPromptWiki.IsDefault"/>).</param>
/// <param name="References">프롬프트에 싣는 켠 참고 위키(폴더가 있는 것, 많아야 <see cref="AiWikiSettings.MaxReferencesOn"/> 개).</param>
/// <param name="DefaultArea">이 접속의 기본 업무(<see cref="AiWikiSettings.AreaFor"/>, 폴더가 없어도). 없으면 null.</param>
public sealed record WikiScopePlan(
    AiWikiEntry Run,
    IReadOnlyList<string> ReadDirectories,
    IReadOnlyList<WikiPromptWiki> Personal,
    IReadOnlyList<WikiPromptWiki> References,
    SqlWikiArea? DefaultArea);

/// <summary>
/// 위키 질문의 실행 폴더·더 여는 읽기 폴더·프롬프트의 개인·참고 위키 목록을 정한다(순수 함수, 설계 2026-12-15-wiki-query-register §4).
/// 주 위키(팀)가 켜져 있으면 그 폴더에서, 없으면 기본 업무 SQL 위키 폴더에서 돈다. 개인·참고 위키는 읽기로만 더한다.
/// </summary>
public static class WikiScopePlanner
{
    /// <summary>이 접속(null = 접속 없음)의 실행 범위. 주 위키도 기본 업무 SQL 위키 항목도 없으면 null(위키 없이 일반 대화).</summary>
    /// <param name="wiki">위키 설정.</param>
    /// <param name="connectionId">접속 id. null 이면 접속 없음.</param>
    /// <param name="directoryExists">폴더가 있는가(앱은 <see cref="Directory.Exists(string)"/>, 시험은 가짜).</param>
    public static WikiScopePlan? Plan(AiWikiSettings wiki, Guid? connectionId, Func<string, bool> directoryExists)
    {
        ArgumentNullException.ThrowIfNull(wiki);
        ArgumentNullException.ThrowIfNull(directoryExists);

        var defaultArea = wiki.AreaFor(connectionId);
        var main = wiki.ActiveFor(connectionId) is { } active && !IsAreaEntry(wiki, active) ? active : null; // 업무 SQL 위키를 골랐으면 주 위키가 아니다
        var run = main ?? DefaultAreaEntry(wiki, defaultArea, directoryExists);
        if (run is null)
        {
            return null;
        }

        var areas = wiki.AreasOnFor(connectionId).Where(a => directoryExists(a.SqlFolder)).ToList();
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
        return wiki.Areas.Any(a => WikiNames.SameFolder(entry.Folder, a.SqlFolder));
    }

    /// <summary>기본 업무 SQL 폴더의 위키 항목(<see cref="AiWikiSettings.Entries"/> 의 첫 것). 기본 업무가 없거나 폴더가 없으면(질문 범위에서 빠진다) null.</summary>
    private static AiWikiEntry? DefaultAreaEntry(AiWikiSettings wiki, SqlWikiArea? area, Func<string, bool> directoryExists) =>
        area is not null && directoryExists(area.SqlFolder) ? wiki.Entries.FirstOrDefault(e => WikiNames.SameFolder(e.Folder, area.SqlFolder)) : null;
}
