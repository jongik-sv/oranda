using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Input;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Rollback;
using Oranda.App.Shell;
using Oranda.App.Shell.Keymaps;
using Oranda.App.Tests.Shell;
using Oranda.Core.Ai.Manual;
using Oranda.Core.Shell;

namespace Oranda.App.Tests.Manual;

/// <summary>
/// 공개 설명서의 「명령 전체 목록」 쪽(<c>site/src/content/docs/reference/commands.md</c>)은 손으로 쓰지 않고 이 시험이 만든다.
/// 재료는 등록된 명령(<see cref="ICommandRegistry"/>)과 도구 창, 앱 안 대화의 등급(<see cref="AssistantCommandGrades"/>), 메뉴 위치,
/// 기본 키맵, 명령 설명표(<see cref="CommandHelpTable"/>)뿐이다. 환경 변수 <c>ORANDA_WRITE_COMMAND_REFERENCE=1</c> 이면 파일을 다시 쓰고,
/// 아니면 파일이 지금 만든 글과 같은지 본다. 개발 빌드 전용 창과 범위표에서 뺀(<c>exclude</c>) 항목은 싣지 않는다.
/// </summary>
public sealed partial class CommandReferencePageTests
{
    private const string WriteVariable = "ORANDA_WRITE_COMMAND_REFERENCE";

    private const string PanelsHeading = "도구 창";

    private static readonly string[] Grades = ["바로", "확인 뒤", "직접"];

    private static string PagePath => Path.Combine(ManualSite.DocsDir, "reference", "commands.md");

    [Fact]
    public void Reference_page_is_the_text_built_from_the_code()
    {
        var built = Build();
        if (Environment.GetEnvironmentVariable(WriteVariable) == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PagePath)!);
            File.WriteAllText(PagePath, built, new UTF8Encoding(false));
            return;
        }

        Assert.True(File.Exists(PagePath), $"{PagePath} 가 없다. {WriteVariable}=1 로 이 시험을 한 번 돌려 만든다.");
        var actual = File.ReadAllText(PagePath).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.True(
            string.Equals(built, actual, StringComparison.Ordinal),
            $"명령 전체 목록 쪽이 코드와 다르다. {WriteVariable}=1 로 이 시험을 다시 돌려 파일을 고친 뒤 python3 tools/manual-index/gen.py 를 돌린다. 손으로 고치지 않는다.");
    }

    [Fact]
    public void Every_link_of_the_page_reaches_a_section_that_exists()
    {
        var problems = new List<string>();
        var links = SectionLink().Matches(Build()).ToList();
        Assert.True(links.Count >= 300, $"쪽의 절 링크가 {links.Count}개뿐이다. 만드는 길이 깨졌다.");
        foreach (var link in links)
        {
            var page = link.Groups["page"].Value;
            var anchor = link.Groups["anchor"].Value;
            if (ManualLibrary.FindPage(page) is not { } found)
            {
                problems.Add($"없는 쪽 → {page}");
            }
            else if (!found.Sections.Any(s => string.Equals(s.Anchor, anchor, StringComparison.Ordinal)))
            {
                problems.Add($"{page} 에 없는 앵커 → #{anchor}");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Distinct().Order(StringComparer.Ordinal)));
    }

    [Fact]
    public void Page_keeps_the_table_whole_and_lists_each_command_once()
    {
        var built = Build();
        var rows = built.Split('\n').Where(l => l.StartsWith("| ", StringComparison.Ordinal) && !l.StartsWith("| 명령 |", StringComparison.Ordinal) && !l.StartsWith("|---", StringComparison.Ordinal)).ToList();
        Assert.True(rows.Count >= 300, $"표 줄이 {rows.Count}개뿐이다.");
        Assert.All(rows, row => Assert.Equal(7, UnescapedBars().Count(row)));
        Assert.DoesNotContain(rows, row => row.Contains('<', StringComparison.Ordinal));

        var ids = Rows().Select(r => r.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(ids.Count, rows.Count);
        Assert.DoesNotContain("oranda.panel.extensionTest", ids);
        Assert.Contains("oranda.file.newSqlEditor", ids);
        Assert.Contains("oranda.panel.binds", ids);
    }

    [Fact]
    public void Grade_column_follows_the_chat_grades()
    {
        var rows = Rows();
        Assert.Equal("바로", rows.Single(r => r.Id == "oranda.panel.binds").Grade);
        Assert.Equal("직접", rows.Single(r => r.Id == "oranda.txn.commit").Grade);
        Assert.All(rows, r => Assert.Contains(r.Grade, Grades));
    }

    /// <summary>
    /// 변경 일지가 고른 묶음을 넘겨야 열리는 명령. 등급은 「바로」지만 대화에서는 늘 거절하고 어디서 하는지만 말한다(<see cref="AssistantIdleCommands"/>).
    /// 쪽에는 대화에서 실제로 일어나는 대로 「직접」으로 적는다.
    /// </summary>
    internal static readonly string[] RefusedInChat = [RollbackCommandIds.ComparePoint, RollbackCommandIds.OpenScript];

    [Fact]
    public void Commands_the_chat_always_refuses_are_listed_as_done_by_hand()
    {
        var rows = Rows();
        Assert.All(RefusedInChat, id => Assert.Equal("직접", rows.Single(r => r.Id == id).Grade));
    }

    /// <summary>표의 한 줄.</summary>
    private sealed record Entry(string Id, string Category, string Title, CommandHelp Help, string? MenuPath, string? Shortcut, string Grade);

    /// <summary>쪽 전체 글. 줄 끝은 <c>\n</c>.</summary>
    private static string Build()
    {
        var sb = new StringBuilder();
        sb.Append("---\n");
        sb.Append("title: 명령 전체 목록\n");
        sb.Append("description: 메뉴와 명령 팔레트의 모든 명령을 범주별로 모아, 메뉴 위치, 기본 단축키, 하는 일, 쓸 수 있을 때, AI 대화에서 되는 정도를 한 표로 안내합니다.\n");
        sb.Append("sidebar:\n  order: 1\n---\n\n");
        sb.Append("메뉴 막대와 명령 팔레트(`Ctrl+Shift+P`)에서 고르는 명령 전체의 목록입니다. 범주마다 표가 하나씩 있고, 이름을 누르면 그 명령을 설명한 쪽으로 갑니다. 이 쪽은 앱의 명령 목록에서 만들어서 앱 버전과 늘 같습니다.\n\n");
        sb.Append("- **메뉴 위치**: 메뉴 막대의 자리입니다. 메뉴 막대에 없는 명령은 「메뉴에 없음」으로 적습니다. 그런 명령은 명령 팔레트나 오른쪽 클릭 메뉴, 단추에서 씁니다. [단축키를 정해서](../../settings/shortcuts/#단축키-바꾸기) 쓰는 것도 있습니다.\n");
        sb.Append("- **기본 단축키**: 처음 키맵의 키입니다. Windows 키를 먼저 쓰고, macOS 가 다르면 뒤에 따로 씁니다. 키맵을 바꿨으면 달라질 수 있습니다. [단축키와 명령 팔레트](../../settings/shortcuts/)를 보세요.\n");
        sb.Append("- **쓸 수 있을 때**: 이 명령을 쓰는 데 필요한 조건입니다. 조건이 안 맞으면 메뉴에서 회색이거나 메뉴에 보이지 않고, AI 도 실행하지 못합니다.\n");
        sb.Append("- **AI 대화**: [AI 대화](../../ai/chat/#말로-메뉴-실행하고-설정-바꾸기)에서 말로 시킬 때의 정도입니다. 「바로」는 AI 가 곧바로 실행합니다. 「확인 뒤」는 대화에 카드가 나오고 사람이 「실행」을 눌러야 실행합니다. 「직접」은 AI 가 실행하지 않습니다. 사람이 어디에서 하는지만 알려 줍니다.\n\n");

        foreach (var group in Rows().GroupBy(r => r.Category))
        {
            sb.Append("## ").Append(group.Key).Append("\n\n");
            sb.Append("| 명령 | 메뉴 위치 | 기본 단축키 | 하는 일 | 쓸 수 있을 때 | AI 대화 |\n");
            sb.Append("|---|---|---|---|---|---|\n");
            foreach (var row in group)
            {
                var name = Cell(row.Title);
                if (ManualLibrary.FindSection(row.Help.Page, row.Help.Section) is { } section)
                {
                    name = "[" + name + "](../../" + row.Help.Page + "/#" + section.Anchor + ")";
                }

                sb.Append("| ").Append(name)
                    .Append(" | ").Append(row.MenuPath is { Length: > 0 } ? Cell(row.MenuPath) : "메뉴에 없음")
                    .Append(" | ").Append(row.Shortcut ?? "")
                    .Append(" | ").Append(Cell(row.Help.What))
                    .Append(" | ").Append(Cell(row.Help.When))
                    .Append(" | ").Append(row.Grade)
                    .Append(" |\n");
            }

            sb.Append('\n');
        }

        return sb.ToString().TrimEnd('\n') + "\n";
    }

    /// <summary>등록된 명령과 도구 창 가운데 쪽에 싣는 것(범주 순서, 범주 안은 id 순).</summary>
    private static List<Entry> Rows()
    {
        var text = new BaseTitleText(new ShellText(language: "ko"));
        var excluded = Excluded();
        var shortcuts = Shortcuts();
        var registry = ShellTestHelpers.CreateCommandRegistry();
        var result = new List<Entry>();
        var missing = new List<string>();

        foreach (var category in Enum.GetValues<CommandCategory>())
        {
            foreach (var command in registry.Commands.Where(c => c.Category == category && !excluded.Contains(c.Id)).OrderBy(c => c.Id, StringComparer.Ordinal))
            {
                if (CommandHelpTable.Find(command.Id) is not { } help)
                {
                    missing.Add(command.Id);
                    continue;
                }

                result.Add(new Entry(command.Id, text.CategoryName(category), text.Title(command), help, AssistantMenuCommands.MenuPath(command, text), shortcuts.GetValueOrDefault(command.Id), GradeText(command.Id)));
            }
        }

        foreach (var panel in ShellTestHelpers.AppContributions.Panels
            .Where(p => p is { Kind: ToolPanelKind.Tool, DevBuildOnly: false } && !excluded.Contains(p.Id))
            .OrderBy(p => p.Id, StringComparer.Ordinal))
        {
            if (CommandHelpTable.Find(panel.Id) is not { } help)
            {
                missing.Add(panel.Id);
                continue;
            }

            result.Add(new Entry(panel.Id, PanelsHeading, text.Title(panel), help, AssistantToolWindows.MenuPath(panel, text), shortcuts.GetValueOrDefault(panel.Id), GradeText(panel.Id)));
        }

        Assert.True(missing.Count == 0, "명령 설명표에 줄이 없어 목록에 싣지 못한 항목: " + string.Join(", ", missing));
        return result;
    }

    private static string GradeText(string id) => AssistantCommandGrades.Grade(id) switch
    {
        _ when RefusedInChat.Contains(id) => "직접",
        AssistantCommandGrade.Now => "바로",
        AssistantCommandGrade.Confirm => "확인 뒤",
        _ => "직접",
    };

    /// <summary>표 칸 하나로: 줄바꿈은 공백으로, <c>|</c> 는 <c>\|</c> 로, <c>&lt;</c> 는 <c>&amp;lt;</c> 로 바꾼다.</summary>
    private static string Cell(string text) =>
        text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' ')
            .Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal);

    /// <summary>범위표에서 뺀 명령·창의 id.</summary>
    private static HashSet<string> Excluded()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(ManualSite.RepoRoot, "site", "scope.json")));
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kind in new[] { "commands", "panels" })
        {
            foreach (var item in doc.RootElement.GetProperty(kind).EnumerateArray())
            {
                if (item.TryGetProperty("exclude", out _))
                {
                    result.Add(item.GetProperty("id").GetString()!);
                }
            }
        }

        return result;
    }

    /// <summary>처음 키맵의 키(명령 id → 칸에 쓸 글). Windows 키를 먼저, macOS 가 다르면 뒤에.</summary>
    private static Dictionary<string, string> Shortcuts()
    {
        var keymap = KeymapLoader.LoadPreset("default");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var command in keymap.Bindings.Select(b => b.Command).Distinct(StringComparer.Ordinal))
        {
            var windows = KeyList(keymap, command, mac: false);
            var mac = KeyList(keymap, command, mac: true);
            result[command] = windows == mac ? windows : windows + " · macOS " + mac;
        }

        return result;
    }

    private static string KeyList(Keymap keymap, string command, bool mac) =>
        string.Join(", ", keymap.Bindings
            .Where(b => b.Command == command)
            .SelectMany(b => b.KeysFor(mac))
            .Distinct(StringComparer.Ordinal)
            .Select(k => "`" + string.Join(' ', KeyChord.Parse(k, mac).Select(g => Gesture(g, mac))) + "`"));

    /// <summary>이웃 쪽(settings/shortcuts)의 표기: Windows 는 Ctrl·Alt·Shift, macOS 는 Cmd·Ctrl·Option·Shift 순. 시험을 도는 컴퓨터와 상관없다.</summary>
    private static string Gesture(KeyGesture gesture, bool mac)
    {
        var parts = new List<string>();
        var modifiers = gesture.KeyModifiers;
        if (mac && modifiers.HasFlag(KeyModifiers.Meta))
        {
            parts.Add("Cmd");
        }

        if (modifiers.HasFlag(KeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (modifiers.HasFlag(KeyModifiers.Alt))
        {
            parts.Add(mac ? "Option" : "Alt");
        }

        if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (!mac && modifiers.HasFlag(KeyModifiers.Meta))
        {
            parts.Add("Win");
        }

        var key = KeyBindingTable.Display(new KeyGesture(gesture.Key));
        parts.Add(key == "Escape" ? "Esc" : key);
        return string.Join('+', parts);
    }

    [GeneratedRegex(@"\]\(\.\./\.\./(?<page>[a-z0-9/-]+)/#(?<anchor>[^)\s]+)\)")]
    private static partial Regex SectionLink();

    [GeneratedRegex(@"(?<!\\)\|")]
    private static partial Regex UnescapedBars();

    /// <summary>명령 제목을 설명서 글자로: 「행 3개 삭제」처럼 지금 상태에 따라 바뀌는 제목(<see cref="ShellText.TitleOverride"/>)이 아니라 기본 제목을 쓴다.</summary>
    private sealed class BaseTitleText(IShellText inner) : IShellText
    {
        public string Language => inner.Language;

        public event EventHandler? LanguageChanged
        {
            add { }
            remove { }
        }

        public void SetLanguage(string language) => throw new NotSupportedException();

        public string Lookup(string key) => inner.Lookup(key);

        public string? TryLookup(string key) => inner.TryLookup(key);

        public string LookupIn(string language, string key) => inner.LookupIn(language, key);

        public string Title(CommandDefinition command) => inner.TryLookup("Cmd." + command.Id) ?? inner.Lookup(command.Title);

        public string Title(ToolPanelDefinition panel) => inner.Title(panel);

        public string CategoryName(CommandCategory category) => inner.CategoryName(category);
    }
}
