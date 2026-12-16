using System.Text.Json;
using Oranda.App.Features.Localization;
using Oranda.App.Tests.Shell;
using Oranda.Core.Ai.Manual;
using Oranda.Core.Shell;

namespace Oranda.App.Tests.Manual;

/// <summary>
/// 명령 설명표(<c>site/command-help/&lt;영역&gt;.json</c>) 채움 검사. 범위표(<c>site/scope.json</c>)에서 <c>page</c> 가 있는 명령마다
/// 설명 한 줄이 있고, 쪽이 범위표와 같고, <c>section</c> 이 그 쪽에 있고, 그 절의 제목이나 글에 명령 이름(한국어 제목)이 나와야 한다.
/// 설명표에만 있는 id 는 실패다. 영역마다 사례를 따로 두어 한 영역이 비어도 다른 영역은 통과한다.
/// </summary>
public sealed class CommandHelpCoverageTests
{
    [Theory]
    [InlineData("agent")]
    [InlineData("ai")]
    [InlineData("conn")]
    [InlineData("db")]
    [InlineData("edit")]
    [InlineData("exec")]
    [InlineData("file")]
    [InlineData("format")]
    [InlineData("grid")]
    [InlineData("help")]
    [InlineData("journal")]
    [InlineData("monitor")]
    [InlineData("mybatis")]
    [InlineData("nav")]
    [InlineData("plan")]
    [InlineData("plsql")]
    [InlineData("rollback")]
    [InlineData("schema")]
    [InlineData("sqlplus")]
    [InlineData("tableEdit")]
    [InlineData("tools")]
    [InlineData("tuning")]
    [InlineData("txn")]
    [InlineData("view")]
    [InlineData("window")]
    public void Area_has_a_help_line_for_every_command_with_a_page(string area)
    {
        var scope = ScopedCommands().Where(c => Area(c.Key) == area).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
        var lines = CommandHelpTable.All.Where(h => Area(h.Id) == area).ToList();
        var problems = Verify(scope, Titles(), lines, "범위표에 page 가 없거나 지워진 명령");
        Assert.True(problems.Count == 0, $"[{area}] 명령 설명표가 범위표와 맞지 않는다." + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Every_area_in_the_scope_table_is_covered_by_the_theory()
    {
        var covered = typeof(CommandHelpCoverageTests)
            .GetMethod(nameof(Area_has_a_help_line_for_every_command_with_a_page))!
            .GetCustomAttributes(typeof(InlineDataAttribute), false)
            .Cast<InlineDataAttribute>()
            .Select(a => (string)a.GetData(null!).Single()[0])
            .ToHashSet(StringComparer.Ordinal);

        var missing = ScopedCommands().Keys.Select(Area).Distinct(StringComparer.Ordinal).Where(a => !covered.Contains(a)).Order(StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0, "범위표에 있는데 위 Theory 에 사례가 없는 영역: " + string.Join(", ", missing) + " (InlineData 를 더한다)");
    }

    [Fact]
    public void Every_tool_window_with_a_page_has_a_help_line_and_panel_json_has_no_others()
    {
        var tools = ShellTestHelpers.AppContributions.Panels
            .Where(p => p.Kind == ToolPanelKind.Tool && !p.DevBuildOnly)
            .ToDictionary(p => p.Id, p => StringCatalog.Get("ko", p.Title) ?? StringCatalog.Get("ko", "Panel." + p.Id) ?? p.Title, StringComparer.Ordinal);
        var scope = ScopedPanels().Where(p => tools.ContainsKey(p.Key)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        Assert.True(scope.Count >= 15, $"쪽이 배정된 도구 창이 {scope.Count}개뿐이다. 스캔이 깨졌다.");
        var lines = CommandHelpTable.All.Where(h => h.Id.StartsWith("oranda.panel.", StringComparison.Ordinal)).ToList();
        var problems = Verify(scope, tools, lines, "도구 창이 아니거나 범위표에 page 가 없는 창");
        Assert.True(problems.Count == 0, "[panel] 도구 창 설명표가 범위표와 맞지 않는다." + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    /// <summary>범위표 항목마다 설명 줄이 있고, 쪽이 같고, 절이 있고, 절 글에 이름이 나오는지 본다. 설명표에만 있는 id 도 잡는다.</summary>
    private static List<string> Verify(Dictionary<string, string> scope, Dictionary<string, string> titles, List<CommandHelp> lines, string extraIdHint)
    {
        var problems = new List<string>();
        foreach (var id in scope.Keys.Order(StringComparer.Ordinal))
        {
            var line = lines.FirstOrDefault(h => h.Id == id);
            if (line is null)
            {
                problems.Add($"설명 줄 없음 → {id} ({titles.GetValueOrDefault(id)}) 쪽 {scope[id]}");
                continue;
            }

            if (!string.Equals(line.Page, scope[id], StringComparison.Ordinal))
            {
                problems.Add($"쪽이 범위표와 다름 → {id}: 설명표 {line.Page} / 범위표 {scope[id]}");
                continue;
            }

            var section = ManualLibrary.FindSection(line.Page, line.Section);
            if (section is null)
            {
                problems.Add($"절 없음 → {id}: {line.Page} 에 「{line.Section}」 절이 없다");
                continue;
            }

            var title = titles.GetValueOrDefault(id);
            if (string.IsNullOrEmpty(title))
            {
                problems.Add($"이름을 찾지 못함 → {id}");
            }
            else if (!Normalize(line.Section + "\n" + section.Text).Contains(Normalize(title), StringComparison.Ordinal))
            {
                problems.Add($"절 글에 이름이 없음 → {id}: 「{title}」 가 {line.Page} 의 「{line.Section}」 에 나오지 않는다");
            }
        }

        problems.AddRange(lines.Where(h => !scope.ContainsKey(h.Id)).Select(h => $"설명표에만 있는 id({extraIdHint}) → {h.Id}"));
        return problems;
    }

    /// <summary>범위표에서 쪽이 배정된 도구 창(id → 쪽).</summary>
    private static Dictionary<string, string> ScopedPanels()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(ManualSite.RepoRoot, "site", "scope.json")));
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in doc.RootElement.GetProperty("panels").EnumerateArray())
        {
            if (item.TryGetProperty("page", out var page) && page.GetString() is { Length: > 0 } p)
            {
                result[item.GetProperty("id").GetString()!] = p;
            }
        }

        return result;
    }

    /// <summary>명령 id 의 둘째 마디.</summary>
    private static string Area(string id) => id.Split('.')[1];

    /// <summary>범위표에서 쪽이 배정된 명령(id → 쪽). 제외된 명령은 뺀다.</summary>
    private static Dictionary<string, string> ScopedCommands()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(ManualSite.RepoRoot, "site", "scope.json")));
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in doc.RootElement.GetProperty("commands").EnumerateArray())
        {
            if (item.TryGetProperty("page", out var page) && page.GetString() is { Length: > 0 } p)
            {
                result[item.GetProperty("id").GetString()!] = p;
            }
        }

        return result;
    }

    /// <summary>
    /// 실제 명령 등록의 제목. 제목 칸은 글자 표 키이거나(<c>Cmd.&lt;id&gt;</c>) 한국어 글자 그대로다(CommandTitles.json 에 없는 제목이 있다).
    /// </summary>
    private static Dictionary<string, string> Titles() =>
        ShellTestHelpers.AppContributions.Commands
            .Select(c => c.Definition)
            .ToDictionary(
                d => d.Id,
                d => StringCatalog.Get("ko", d.Title) ?? StringCatalog.Get("ko", "Cmd." + d.Id) ?? d.Title,
                StringComparer.Ordinal);

    /// <summary>이름 비교: 공백·「…」·「...」·굵게·코드 표시를 빼고 소문자로.</summary>
    private static string Normalize(string text) =>
        new(text.Replace("...", "").Where(ch => !char.IsWhiteSpace(ch) && ch is not ('…' or '*' or '`')).Select(char.ToLowerInvariant).ToArray());
}
