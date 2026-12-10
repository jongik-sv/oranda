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
                new AiWikiEntry(SecondId, "notes", "/example/notes", WikiMode.Index, null, WikiAgentKind.Codex, null),
            ],
            ActiveId = SecondId,
            TimeoutSeconds = 300,
        };

        var json = JsonSerializer.Serialize(new AppSettings { Ai = new AiSettings { Wiki = wiki } }, OrandaJsonContext.Default.AppSettings);
        var back = Read(json).Ai.Wiki;

        Assert.Contains("\"timeoutSeconds\": 300", json, StringComparison.Ordinal);
        Assert.Contains("\"mode\": \"Skill\"", json, StringComparison.Ordinal);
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

    [Fact]
    public void Settings_with_different_wiki_values_are_not_equal()
    {
        var a = new AiSettings();
        var b = a with { Wiki = new AiWikiSettings { TimeoutSeconds = 60 } };

        Assert.NotEqual(a, b);
        Assert.Equal(b, b with { });
    }
}
