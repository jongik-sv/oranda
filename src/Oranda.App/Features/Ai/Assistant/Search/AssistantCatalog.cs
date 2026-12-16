using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.Assistant.Settings;
using Oranda.App.Features.Localization;
using Oranda.Core.Ai.Manual;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Ai.Assistant.Search;

/// <summary>검색에 걸린 메뉴 명령이나 도구 창.</summary>
/// <param name="Id">정식 id.</param>
/// <param name="Help">설명표의 한 줄. 도움말에 쪽이 없는 명령은 null.</param>
internal sealed record CatalogCommand(string Id, CommandHelp? Help);

/// <summary>
/// <c>search_oranda</c> 가 찾는 것: 등록된 메뉴 명령과 「보기 &gt; 도구 창」의 창, 대화가 바꿀 수 있는 설정, 매뉴얼의 절.
/// 종류마다 색인이 따로라 낱말의 희귀함도 종류 안에서 센다. 지금 쓸 수 있는지·지금 값은 모른다(<see cref="SearchOrandaHandler"/> 가 붙인다).
/// <para>
/// 명령은 레지스트리에 있는 것만 넣는다: 제목 표(<c>CommandTitles.json</c>)에는 명령이 없는 제목도 있다.
/// 이름은 화면 언어와 상관없이 한국어와 영어를 모두 넣는다. 만든 뒤에는 읽기만 하므로 스레드에 안전하다.
/// </para>
/// </summary>
internal sealed class AssistantCatalog
{
    /// <summary>개발 빌드에서만 켜지는 활성 조건. 이런 명령은 쓰는 사람에게 없는 것이다(도구 창의 <see cref="ToolPanelDefinition.DevBuildOnly"/> 와 같다).</summary>
    private const string DevBuildKey = "devBuild";

    private static readonly Lazy<TextSearchIndex<SettingEntry>> SettingIndex = new(() => new TextSearchIndex<SettingEntry>(SettingCatalog.All.Select(Document)));

    private static readonly Lazy<TextSearchIndex<ManualSection>> ManualIndex = new(() =>
    {
        var words = WordsOfSections();
        return new TextSearchIndex<ManualSection>(ManualLibrary.Pages.SelectMany(p => p.Sections.Select(s => Document(p, s, words))));
    });

    private readonly TextSearchIndex<CatalogCommand> _commands;

    public AssistantCatalog(IEnumerable<CommandDefinition> commands, IEnumerable<ToolPanelDefinition> panels)
    {
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(panels);
        _commands = new TextSearchIndex<CatalogCommand>(
            commands.Where(c => c.Enablement != DevBuildKey).Select(c => Document(c.Id, c.Title))
                .Concat(panels.Select(p => Document(p.Id, p.Title))));
    }

    /// <summary>명령과 도구 창을 맞는 순으로.</summary>
    public IReadOnlyList<CatalogCommand> Commands(string query, int limit) => Items(_commands.Search(query, limit));

    /// <summary>설정을 맞는 순으로.</summary>
    public static IReadOnlyList<SettingEntry> Settings(string query, int limit) => Items(SettingIndex.Value.Search(query, limit));

    /// <summary>매뉴얼의 절을 맞는 순으로.</summary>
    public static IReadOnlyList<ManualSection> Manual(string query, int limit) => Items(ManualIndex.Value.Search(query, limit));

    private static List<T> Items<T>(IReadOnlyList<(T Item, double Score)> hits) => [.. hits.Select(h => h.Item)];

    private static SearchDocument<CatalogCommand> Document(string id, string title)
    {
        var help = CommandHelpTable.Find(id);
        return new SearchDocument<CatalogCommand>(
            new CatalogCommand(id, help),
            TitlesOf(id) is { Count: > 0 } titles ? titles : [title], // 특성에 글자를 바로 적은 제목
            help?.Words ?? [],
            help is null ? string.Empty : help.What + "\n" + help.Section);
    }

    private static SearchDocument<SettingEntry> Document(SettingEntry entry) => new(
        entry,
        [entry.Label, .. InBothLanguages(entry.LabelKey)],
        [.. entry.Words, .. (entry.Choices ?? []).SelectMany(c => c.Words.Append(c.Label))],
        entry.Tab);

    private static SearchDocument<ManualSection> Document(ManualPage page, ManualSection section, ILookup<(string Page, string Heading), string> words) => new(
        section,
        [section.Heading],
        section.Level == 1
            ? [page.Description]
            : [page.Title, .. section.Parent is { } parent ? [parent] : Array.Empty<string>(), .. words[(page.Page, section.Heading)]],
        OwnText(page, section));

    /// <summary>절마다 그 절이 설명하는 명령·설정의 이름과 흔히 쓰는 말. 매뉴얼은 「Lock 모니터」라고만 적지만 사용자는 「락」이라고 묻는다.</summary>
    private static ILookup<(string Page, string Heading), string> WordsOfSections() =>
        CommandHelpTable.All.SelectMany(h => TitlesOf(h.Id).Concat(h.Words).Select(word => (Place: (h.Page, h.Section), Word: word)))
            .Concat(SettingCatalog.All.SelectMany(e => e.Words.Prepend(e.Label).Concat(InBothLanguages(e.LabelKey)).Select(word => (Place: (e.Page, e.Section), Word: word))))
            .ToLookup(x => x.Place, x => x.Word);

    /// <summary>아래 h3 의 글을 뺀 절의 글(<see cref="ManualSection.Text"/> 의 h2 글에는 h3 글도 든다). h3 는 따로 찾힌다.</summary>
    internal static string OwnText(ManualPage page, ManualSection section)
    {
        if (section.Level != 2 || page.Sections.SkipWhile(s => !ReferenceEquals(s, section)).Skip(1).FirstOrDefault() is not { Level: 3 } child)
        {
            return section.Text;
        }

        var start = ("\n" + section.Text).IndexOf("\n### " + child.Heading, StringComparison.Ordinal);
        return start < 0 ? section.Text : section.Text[..start].TrimEnd();
    }

    /// <summary>명령이나 도구 창의 한국어·영어 이름.</summary>
    private static List<string> TitlesOf(string id) =>
        InBothLanguages((id.StartsWith(AssistantToolWindows.IdPrefix, StringComparison.Ordinal) ? "Panel." : "Cmd.") + id);

    private static List<string> InBothLanguages(string? key) =>
        key is null ? [] : [.. StringCatalog.Languages.Select(l => StringCatalog.Get(l, key)).OfType<string>()];
}
