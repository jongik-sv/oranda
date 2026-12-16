using System.Text.Json;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Serialization;
using Oranda.Core.Settings;

namespace Oranda.Core.Tests.Ai.Wiki;

/// <summary>위키 이름·같은 위키 규칙(설계 결정 16: 위키 이름, 같은 폴더 여러 항목).</summary>
public class WikiNamesTests
{
    private const string Folder = "/example/llm-wiki";

    private static AiWikiEntry Entry(string name, string folder = Folder, WikiMode mode = WikiMode.Skill, string? skill = "sql", string? index = null) =>
        new(Guid.NewGuid(), name, folder, mode, mode == WikiMode.Skill ? skill : null, WikiAgentKind.ClaudeCode, "h", index);

    [Theory]
    [InlineData(WikiMode.Skill, "nl2sql", null, "llm-wiki · nl2sql")]
    [InlineData(WikiMode.Index, null, "modules/m47/index.md", "llm-wiki · m47 index")]
    [InlineData(WikiMode.Index, null, "index.md", "llm-wiki · index")]
    [InlineData(WikiMode.Index, null, null, "llm-wiki · index")]
    public void Default_name_is_folder_and_method(WikiMode mode, string? skill, string? index, string expected) =>
        Assert.Equal(expected, WikiNames.Default(Folder + "/", mode, skill, index));

    [Fact]
    public void Default_name_is_clipped_and_unique_appends_a_number()
    {
        var longName = WikiNames.Default("/example/" + new string('w', 80), WikiMode.Skill, "sql", null);
        Assert.Equal(WikiNames.MaxLength, longName.Length);

        var entries = new[] { Entry("llm-wiki · sql"), Entry("LLM-WIKI · SQL 2") };
        Assert.Equal("llm-wiki · sql 3", WikiNames.Unique("llm-wiki · sql", entries, null));
        Assert.Equal("llm-wiki · sql", WikiNames.Unique("llm-wiki · sql", entries, entries[0].Id));
        Assert.Equal(WikiNames.MaxLength, WikiNames.Unique(longName, [Entry(longName)], null).Length);
    }

    [Fact]
    public void Names_are_trimmed_bounded_and_unique_ignoring_case()
    {
        Assert.Equal("팀 위키", WikiNames.Clean("  팀 위키 "));
        Assert.Null(WikiNames.Clean("   "));
        Assert.False(WikiNames.IsValid(" "));
        Assert.True(WikiNames.IsValid(new string('a', 60)));
        Assert.False(WikiNames.IsValid(new string('a', 61)));

        var team = Entry("Team Wiki");
        Assert.True(WikiNames.IsTaken(" team wiki ", [team], null));
        Assert.False(WikiNames.IsTaken("team wiki", [team], team.Id));
    }

    [Fact]
    public void Same_method_needs_folder_mode_skill_agent_and_index_file()
    {
        var skill = Entry("a");
        Assert.True(WikiNames.SameMethod(skill, Folder + "/", WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, null));
        Assert.False(WikiNames.SameMethod(skill, Folder, WikiMode.Skill, "nl2sql", WikiAgentKind.ClaudeCode, null));
        Assert.False(WikiNames.SameMethod(skill, Folder, WikiMode.Skill, "sql", WikiAgentKind.Codex, null));
        Assert.False(WikiNames.SameMethod(skill, "/example/other", WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, null));
        Assert.False(WikiNames.SameMethod(skill, Folder, WikiMode.Index, null, WikiAgentKind.ClaudeCode, "index.md"));

        // 옛 항목(index 파일 없음)은 맨 위 index.md 와 같다.
        var old = Entry("b", mode: WikiMode.Index, index: null);
        Assert.True(WikiNames.SameMethod(old, Folder, WikiMode.Index, null, WikiAgentKind.ClaudeCode, "index.md"));
        Assert.False(WikiNames.SameMethod(old, Folder, WikiMode.Index, null, WikiAgentKind.ClaudeCode, "modules/a/index.md"));
        Assert.True(WikiNames.SameMethod(Entry("c", mode: WikiMode.Index, index: "modules/a/index.md"), Folder, WikiMode.Index, null, WikiAgentKind.ClaudeCode, "modules/a/index.md"));
    }

    [Fact]
    public void Two_entries_of_one_folder_round_trip_with_their_names_and_removing_one_keeps_the_other()
    {
        var skill = new AiWikiEntry(Guid.NewGuid(), "llm-wiki · nl2sql", Folder, WikiMode.Skill, "nl2sql", WikiAgentKind.ClaudeCode, "h1");
        var index = new AiWikiEntry(Guid.NewGuid(), "내 색인", Folder, WikiMode.Index, null, WikiAgentKind.ClaudeCode, "h2", "modules/a/index.md");
        var connection = Guid.NewGuid();
        var wiki = new AiWikiSettings { Entries = [skill, index], ActiveId = index.Id, ByConnection = new Dictionary<Guid, Guid> { [connection] = index.Id } };

        var json = JsonSerializer.Serialize(new AppSettings { Ai = new AiSettings { Wiki = wiki } }, OrandaJsonContext.Default.AppSettings);
        var back = JsonSerializer.Deserialize(json, OrandaJsonContext.Default.AppSettings)!.Ai.Wiki;

        Assert.Equal(wiki, back);
        Assert.Equal(["llm-wiki · nl2sql", "내 색인"], back.Entries.Select(e => e.Name));

        var removed = back.WithoutEntry(index.Id);
        Assert.Equal(skill, Assert.Single(removed.Entries));
        Assert.Null(removed.ActiveId);
        Assert.Empty(removed.ByConnection);
    }

    [Fact]
    public void Overlaps_sees_the_same_nested_and_linked_folders()
    {
        var root = Path.Combine(Path.GetTempPath(), "oranda-overlap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "영업", "SQL"));
        try
        {
            string At(params string[] parts) => Path.Combine([root, .. parts]);
            Assert.True(WikiNames.Overlaps(At("영업"), At("영업") + Path.DirectorySeparatorChar));
            Assert.True(WikiNames.Overlaps(At("영업", "SQL"), At("영업")));
            Assert.True(WikiNames.Overlaps(At("영업"), At("영업", "아직 없음", "SQL")));
            Assert.True(WikiNames.Overlaps(At("영업".Normalize(System.Text.NormalizationForm.FormD)), At("영업")));
            Assert.True(WikiNames.Overlaps(Path.GetPathRoot(root)!, At("영업", "SQL"))); // 드라이브 맨 위
            Assert.False(WikiNames.Overlaps(At("영업"), At("영업 2", "SQL")));
            Assert.False(WikiNames.Overlaps(At("영업", "SQL"), At("영업", "SQL2")));
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateSymbolicLink(At("링크"), At("영업"));
                Assert.True(WikiNames.Overlaps(At("링크", "SQL"), At("영업")));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
