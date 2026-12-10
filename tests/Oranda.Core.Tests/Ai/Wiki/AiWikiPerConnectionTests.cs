using System.Text.Json;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Serialization;
using Oranda.Core.Settings;

namespace Oranda.Core.Tests.Ai.Wiki;

/// <summary>접속마다 위키를 고른다(<see cref="AiWikiSettings.ByConnection"/>).</summary>
public class AiWikiPerConnectionTests
{
    private static readonly Guid WikiA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid WikiB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Dev = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Test = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private static AiWikiSettings Two() => new()
    {
        Entries =
        [
            new AiWikiEntry(WikiA, "a", "/example/a", WikiMode.Skill, "wiki-sql", WikiAgentKind.ClaudeCode, "h"),
            new AiWikiEntry(WikiB, "b", "/example/b", WikiMode.Index, null, WikiAgentKind.ClaudeCode, "h"),
        ],
    };

    [Fact]
    public void Each_connection_keeps_its_own_wiki_and_no_connection_uses_active_id()
    {
        var wiki = Two().WithActive(Dev, WikiA).WithActive(Test, WikiB).WithActive(null, WikiB);

        Assert.Equal(WikiA, wiki.ActiveFor(Dev)!.Id);
        Assert.Equal(WikiB, wiki.ActiveFor(Test)!.Id);
        Assert.Equal(WikiB, wiki.ActiveFor(null)!.Id);
        Assert.Null(wiki.ActiveFor(Guid.NewGuid()));
        Assert.Null(wiki.WithActive(Dev, null).ActiveFor(Dev));
    }

    [Fact]
    public void Removing_a_wiki_clears_every_choice_of_it()
    {
        var wiki = Two().WithActive(Dev, WikiA).WithActive(Test, WikiB).WithActive(null, WikiA).WithoutEntry(WikiA);

        Assert.Single(wiki.Entries);
        Assert.Null(wiki.ActiveFor(Dev));
        Assert.Null(wiki.ActiveId);
        Assert.Equal(WikiB, wiki.ActiveFor(Test)!.Id);
    }

    [Fact]
    public void Map_round_trips_and_bad_cells_are_dropped()
    {
        var settings = new AppSettings { Ai = new AiSettings { Wiki = Two().WithActive(Dev, WikiA) } };
        var json = JsonSerializer.Serialize(settings, OrandaJsonContext.Default.AppSettings);
        var back = JsonSerializer.Deserialize(json, OrandaJsonContext.Default.AppSettings)!;
        Assert.Equal(settings.Ai.Wiki, back.Ai.Wiki);

        var bad = JsonSerializer.Deserialize(
            """{ "ai": { "wiki": { "byConnection": { "x": "y", "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb": 3, "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa": "11111111-1111-1111-1111-111111111111", "cccccccc-cccc-cccc-cccc-cccccccccccc": { "k": 1 } } } } }""",
            OrandaJsonContext.Default.AppSettings)!;
        Assert.Equal(WikiA, Assert.Single(bad.Ai.Wiki.ByConnection).Value);
    }
}
