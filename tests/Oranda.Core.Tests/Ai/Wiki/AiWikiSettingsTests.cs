using System.Text.Json;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Serialization;
using Oranda.Core.Settings;

namespace Oranda.Core.Tests.Ai.Wiki;

/// <summary>위키 설정 칸(<see cref="AiSettings.Wiki"/>)의 왕복과 옛 파일·모르는 값 내성.</summary>
public class AiWikiSettingsTests
{
    private static readonly Guid FirstId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid SecondId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static AppSettings Read(string json) => JsonSerializer.Deserialize(json, OrandaJsonContext.Default.AppSettings)!;

    private static string Wrap(string wiki) => $$"""{ "ai": { "model": "haiku", "wiki": {{wiki}} } }""";

    [Fact]
    public void An_old_file_without_the_key_gets_defaults()
    {
        var wiki = Read("""{ "ai": { "driver": "ClaudeCode" } }""").Ai.Wiki;

        Assert.Equal(new AiWikiSettings(), wiki);
        Assert.Equal(AiWikiSettings.DefaultTimeoutSeconds, wiki.TimeoutSeconds);
    }

    [Fact]
    public void Wiki_round_trips_through_the_settings_file()
    {
        var wiki = new AiWikiSettings
        {
            Entries =
            [
                new AiWikiEntry(FirstId, "team wiki", "/example/wiki", WikiMode.Skill, "wiki-sql", WikiAgentKind.ClaudeCode, "abc123"),
                new AiWikiEntry(SecondId, "notes", "/example/notes", WikiMode.Index, null, WikiAgentKind.Codex, null, "modules/a/index.md"),
            ],
            ActiveId = SecondId,
            TimeoutSeconds = 300,
        };

        var json = JsonSerializer.Serialize(new AppSettings { Ai = new AiSettings { Wiki = wiki } }, OrandaJsonContext.Default.AppSettings);
        var back = Read(json).Ai.Wiki;

        Assert.Contains("\"timeoutSeconds\": 300", json, StringComparison.Ordinal);
        Assert.Contains("\"mode\": \"Skill\"", json, StringComparison.Ordinal);
        Assert.Contains("\"indexPath\": \"modules/a/index.md\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"active\"", json, StringComparison.Ordinal);
        Assert.Equal(wiki, back);
        Assert.Equal("notes", back.Active?.Name);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("3")]
    [InlineData("[1]")]
    [InlineData("\"wiki\"")]
    [InlineData("""{ "entries": 3, "activeId": 7, "timeoutSeconds": "fast", "other": { "deep": [1] } }""")]
    public void Unreadable_values_fall_back_without_breaking_the_file(string wiki)
    {
        var settings = Read(Wrap(wiki));

        Assert.Equal("haiku", settings.Ai.Model);
        Assert.Equal(new AiWikiSettings(), settings.Ai.Wiki);
    }

    [Fact]
    public void Bad_entries_are_skipped_and_the_rest_kept()
    {
        var wiki = Read(Wrap($$"""
            {
              "entries": [
                3,
                { "id": "not-a-guid", "folder": "/example/a", "mode": "Skill" },
                { "id": "00000000-0000-0000-0000-000000000000", "folder": "/example/a", "mode": "Skill" },
                { "id": "{{FirstId}}", "folder": "", "mode": "Skill" },
                { "id": "{{FirstId}}", "folder": "/example/a", "mode": "Robot" },
                { "id": "{{FirstId}}", "folder": "/example/a", "mode": 0 },
                { "id": "{{FirstId}}", "folder": "/example/a", "mode": "Skill", "agent": "Robot" },
                { "id": "{{FirstId}}", "folder": "/example/wiki/", "mode": "index", "extra": { "x": [1] } },
                { "id": "{{FirstId}}", "folder": "/example/dup", "mode": "Skill" },
                { "id": "{{SecondId}}", "name": "second", "folder": "/example/b", "mode": "Skill", "skillName": "wiki-sql", "agent": "Codex", "consentHash": "ff" }
              ],
              "activeId": "{{SecondId}}"
            }
            """)).Ai.Wiki;

        Assert.Equal(2, wiki.Entries.Count);
        var first = wiki.Entries[0];
        Assert.Equal(FirstId, first.Id);
        Assert.Equal("wiki", first.Name); // 이름이 없으면 폴더 이름
        Assert.Equal(WikiMode.Index, first.Mode);
        Assert.Equal(WikiAgentKind.ClaudeCode, first.Agent); // agent 가 없으면 Claude Code
        Assert.Null(first.ConsentHash);
        Assert.Equal(new AiWikiEntry(SecondId, "second", "/example/b", WikiMode.Skill, "wiki-sql", WikiAgentKind.Codex, "ff"), wiki.Entries[1]);
        Assert.Equal(SecondId, wiki.ActiveId);
    }

    [Theory]
    [InlineData("5", 30)]
    [InlineData("30", 30)]
    [InlineData("600", 600)]
    [InlineData("99999", 1800)]
    [InlineData("-1", 30)]
    [InlineData("1.5", AiWikiSettings.DefaultTimeoutSeconds)]
    [InlineData("\"fast\"", AiWikiSettings.DefaultTimeoutSeconds)]
    [InlineData("null", AiWikiSettings.DefaultTimeoutSeconds)]
    [InlineData("1e12", AiWikiSettings.DefaultTimeoutSeconds)]
    public void Timeout_is_clamped_or_defaulted(string value, int expected)
    {
        var wiki = Read(Wrap($$"""{ "timeoutSeconds": {{value}} }""")).Ai.Wiki;

        Assert.Equal(expected, wiki.TimeoutSeconds);
    }

    // ---- 사용자 제보 2026-12-11: 기본값 180 → 600초, 옛 판이 적은 180 은 새 기본값으로 ----

    [Fact]
    public void The_default_is_ten_minutes()
    {
        Assert.Equal(600, AiWikiSettings.DefaultTimeoutSeconds);
        Assert.Equal(600, new AiWikiSettings().TimeoutSeconds);
    }

    [Fact]
    public void An_old_file_with_the_old_default_180_reads_as_the_new_default()
    {
        // 옛 판은 이 섹션을 쓸 때마다 timeoutSeconds 를 적었다(표시 없음): 180 은 옛 기본값이다.
        Assert.Equal(600, Read(Wrap("""{ "timeoutSeconds": 180 }""")).Ai.Wiki.TimeoutSeconds);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(300)]
    [InlineData(1200)]
    [InlineData(1800)]
    public void An_old_file_keeps_values_other_than_180(int seconds)
    {
        Assert.Equal(seconds, Read(Wrap($$"""{ "timeoutSeconds": {{seconds}} }""")).Ai.Wiki.TimeoutSeconds);
    }

    [Theory]
    [InlineData("""{ "timeoutSeconds": 180, "timeoutVersion": 2 }""")]
    [InlineData("""{ "timeoutVersion": 2, "timeoutSeconds": 180 }""")]
    public void A_new_file_keeps_a_chosen_three_minutes(string wiki)
    {
        Assert.Equal(180, Read(Wrap(wiki)).Ai.Wiki.TimeoutSeconds);
    }

    [Fact]
    public void Writing_marks_the_value_so_three_minutes_round_trips()
    {
        var json = JsonSerializer.Serialize(new AppSettings { Ai = new AiSettings { Wiki = new AiWikiSettings { TimeoutSeconds = 180 } } }, OrandaJsonContext.Default.AppSettings);

        Assert.Contains("\"timeoutSeconds\": 180", json, StringComparison.Ordinal);
        Assert.Contains("\"timeoutVersion\": 2", json, StringComparison.Ordinal);
        Assert.Equal(180, Read(json).Ai.Wiki.TimeoutSeconds);
    }

    [Theory]
    [InlineData("""{ "timeoutSeconds": 5, "timeoutVersion": 2 }""", 30)]
    [InlineData("""{ "timeoutSeconds": 99999, "timeoutVersion": 2 }""", 1800)]
    [InlineData("""{ "timeoutSeconds": 180, "timeoutVersion": "x" }""", 600)]
    public void The_marker_does_not_change_the_clamp(string wiki, int expected)
    {
        Assert.Equal(expected, Read(Wrap(wiki)).Ai.Wiki.TimeoutSeconds);
    }

    [Theory]
    [InlineData(30, 600)]
    [InlineData(180, 600)]
    [InlineData(600, 1200)]
    [InlineData(1200, 1800)]
    [InlineData(1800, 1800)]
    public void Doubling_is_at_least_ten_minutes_and_at_most_thirty(int seconds, int expected)
    {
        Assert.Equal(expected, AiWikiSettings.Doubled(seconds));
    }

    [Fact]
    public void Settings_with_different_wiki_values_are_not_equal()
    {
        var a = new AiSettings();
        var b = a with { Wiki = new AiWikiSettings { TimeoutSeconds = 60 } };

        Assert.NotEqual(a, b);
        Assert.Equal(b, b with { });
    }

    [Theory]
    [InlineData("\"modules/a/index.md\"", "modules/a/index.md")]
    [InlineData("\"modules\\\\a\\\\index.md\"", "modules/a/index.md")]
    [InlineData("\"index.md\"", "index.md")]
    [InlineData("\"/example/wiki/index.md\"", null)]
    [InlineData("\"\\\\host\\\\share\\\\index.md\"", null)]
    [InlineData("\"C:/wiki/index.md\"", null)]
    [InlineData("\"../other/index.md\"", null)]
    [InlineData("\"modules/../../index.md\"", null)]
    [InlineData("\"modules//index.md\"", null)]
    [InlineData("\"\"", null)]
    [InlineData("3", null)]
    [InlineData("[\"index.md\"]", null)]
    public void Index_path_is_read_only_when_relative_and_inside_the_wiki(string value, string? expected)
    {
        var wiki = Read(Wrap($$"""
            { "entries": [ { "id": "{{FirstId}}", "folder": "/example/wiki", "mode": "Index", "indexPath": {{value}}, "consentHash": "h" } ] }
            """)).Ai.Wiki;

        var entry = Assert.Single(wiki.Entries); // 나쁜 경로여도 항목은 남는다
        Assert.Equal(expected, entry.IndexPath);
        Assert.Equal("h", entry.ConsentHash);
    }

    [Fact]
    public void Index_path_of_a_skill_entry_is_ignored_and_old_entries_have_none()
    {
        var wiki = Read(Wrap($$"""
            { "entries": [
              { "id": "{{FirstId}}", "folder": "/example/wiki", "mode": "Skill", "skillName": "sql", "indexPath": "modules/a/index.md" },
              { "id": "{{SecondId}}", "folder": "/example/notes", "mode": "Index" }
            ] }
            """)).Ai.Wiki;

        Assert.Null(wiki.Entries[0].IndexPath);
        Assert.Null(wiki.Entries[1].IndexPath);
        Assert.DoesNotContain("indexPath", JsonSerializer.Serialize(new AppSettings { Ai = new AiSettings { Wiki = wiki } }, OrandaJsonContext.Default.AppSettings), StringComparison.Ordinal);
    }

    [Fact]
    public void Fingerprint_includes_a_nested_index_path_only_in_index_mode()
    {
        const string folder = "/example/wiki";
        var skill = new WikiSkill("sql", "", folder + "/.claude/skills/sql/SKILL.md", WikiAgentKind.ClaudeCode, [], "h1");
        var top = WikiConsent.Fingerprint(folder, WikiMode.Index, null);

        // 맨 위 index.md 는 옛 지문과 같다(이미 확인한 위키를 다시 묻지 않는다).
        Assert.Equal(top, WikiConsent.Fingerprint(folder, WikiMode.Index, null, "index.md"));
        Assert.Equal(top, WikiConsent.Fingerprint(folder, WikiMode.Index, null, "Index.MD"));
        var a = WikiConsent.Fingerprint(folder, WikiMode.Index, null, "modules/a/index.md");
        var b = WikiConsent.Fingerprint(folder, WikiMode.Index, null, "modules/b/index.md");
        Assert.NotEqual(top, a);
        Assert.NotEqual(a, b);

        var skillHash = WikiConsent.Fingerprint(folder, WikiMode.Skill, skill);
        Assert.Equal(skillHash, WikiConsent.Fingerprint(folder, WikiMode.Skill, skill, "modules/a/index.md"));
    }
}
