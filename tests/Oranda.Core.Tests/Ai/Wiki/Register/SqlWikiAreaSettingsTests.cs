using System.Text.Json;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Serialization;
using Oranda.Core.Settings;

namespace Oranda.Core.Tests.Ai.Wiki.Register;

/// <summary>업무 설정(<see cref="AiWikiSettings.Areas"/>).</summary>
public class SqlWikiAreaSettingsTests
{
    private static readonly Guid ConnA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid ConnB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly SqlWikiArea Area1 = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "원자재", "/example/wiki/a");
    private static readonly SqlWikiArea Area2 = new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "생산", "/example/wiki/b");

    private static AiWikiSettings Sample() =>
        new AiWikiSettings().WithArea(Area1).WithArea(Area2).WithAreaFor(ConnA, Area1.Id).WithAreaFor(ConnB, Area2.Id);

    private static T RoundTrip<T>(Func<AppSettings, T> read, AiWikiSettings wiki)
    {
        var json = JsonSerializer.Serialize(new AppSettings { Ai = new AiSettings { Wiki = wiki } }, OrandaJsonContext.Default.AppSettings);
        return read(JsonSerializer.Deserialize(json, OrandaJsonContext.Default.AppSettings)!);
    }

    [Fact]
    public void Old_json_without_areas_reads_empty()
    {
        var back = JsonSerializer.Deserialize("""{ "ai": { "wiki": { "timeoutSeconds": 300 } } }""", OrandaJsonContext.Default.AppSettings)!;
        Assert.Empty(back.Ai.Wiki.Areas);
        Assert.Empty(back.Ai.Wiki.AreaByConnection);
        Assert.Null(back.Ai.Wiki.LastAreaId);
    }

    [Fact]
    public void Areas_round_trip()
    {
        var wiki = Sample();
        var back = RoundTrip(s => s.Ai.Wiki, wiki);
        Assert.Equal(wiki, back);
        Assert.Equal([Area1, Area2], back.Areas);
        Assert.Equal(Area2.Id, back.LastAreaId);
        Assert.Equal(Area1.Id, back.AreaByConnection[ConnA]);
    }

    [Fact]
    public void Changing_only_an_area_breaks_equality()
    {
        var a = Sample();
        var b = a.WithArea(Area1 with { Home = "/example/wiki/other" });
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void AreaFor_prefers_connection_then_last()
    {
        var wiki = new AiWikiSettings().WithArea(Area1).WithArea(Area2).WithAreaFor(ConnA, Area1.Id).WithAreaFor(null, Area2.Id);
        Assert.Equal(Area1, wiki.AreaFor(ConnA));
        Assert.Equal(Area2, wiki.AreaFor(ConnB));
        Assert.Equal(Area2, wiki.AreaFor(null));
    }

    [Fact]
    public void AreaFor_returns_null_for_removed_area()
    {
        var wiki = new AiWikiSettings().WithAreaFor(ConnA, Area1.Id);
        Assert.Null(wiki.AreaFor(ConnA));
        Assert.Null(wiki.AreaFor(null));
    }

    [Fact]
    public void WithAreaFor_replaces_same_id_and_stores_no_connection_under_empty_key()
    {
        var wiki = new AiWikiSettings().WithArea(Area1).WithArea(Area1 with { Name = "새 이름" }).WithAreaFor(Guid.Empty, Area1.Id);
        Assert.Equal("새 이름", Assert.Single(wiki.Areas).Name);
        Assert.Equal(Area1.Id, wiki.AreaByConnection[Guid.Empty]); // 접속 없음의 기본 업무(빈 Guid 키)
        Assert.Equal(Area1.Id, wiki.LastAreaId);
        Assert.Equal(wiki.AreaByConnection, new AiWikiSettings().WithArea(Area1).WithAreaFor(null, Area1.Id).AreaByConnection);
    }

    [Fact]
    public void ExplicitAreaFor_reads_only_the_connection_slot()
    {
        // 접속 A 에 업무 1, 마지막 업무는 2(다른 곳에서 등록): 접속 B·접속 없음에는 정해 둔 업무가 없다.
        var wiki = new AiWikiSettings().WithArea(Area1).WithArea(Area2).WithAreaFor(ConnA, Area1.Id) with { LastAreaId = Area2.Id };
        Assert.Equal(Area1, wiki.ExplicitAreaFor(ConnA));
        Assert.Null(wiki.ExplicitAreaFor(ConnB));
        Assert.Null(wiki.ExplicitAreaFor(null));
        Assert.Equal(Area2, wiki.AreaFor(ConnB)); // 등록할 곳 고르기는 마지막 업무로 대신한다

        var noConnection = wiki.WithAreaFor(null, Area2.Id);
        Assert.Equal(Area2, noConnection.ExplicitAreaFor(null));
        Assert.Equal(Area2, noConnection.ExplicitAreaFor(Guid.Empty));
    }

    [Fact]
    public void No_connection_area_round_trips()
    {
        var wiki = new AiWikiSettings().WithArea(Area1).WithArea(Area2).WithAreaFor(ConnA, Area1.Id).WithAreaFor(null, Area2.Id);
        var back = RoundTrip(s => s.Ai.Wiki, wiki);
        Assert.Equal(wiki, back);
        Assert.Equal(Area2, back.ExplicitAreaFor(null));
        Assert.Equal(Area1, back.ExplicitAreaFor(ConnA));
    }

    [Fact]
    public void SqlFolder_is_home_plus_SQL()
    {
        var area = new SqlWikiArea(Guid.NewGuid(), "원자재", "/Volumes/Data/wiki/원자재");
        Assert.Equal(Path.Combine("/Volumes/Data/wiki/원자재", "SQL"), area.SqlFolder);
    }

    [Fact]
    public void Register_model_is_kept_and_a_name_that_could_be_an_option_is_dropped()
    {
        var wiki = new AiWikiSettings { RegisterModel = " claude-sonnet-5-5 " };
        Assert.Equal("claude-sonnet-5-5", RoundTrip(s => s.Ai.Wiki, wiki).RegisterModel);
        Assert.NotEqual(new AiWikiSettings(), wiki);

        Assert.Null(new AiWikiSettings { RegisterModel = "--verbose" }.RegisterModel);
        Assert.Null(RoundTrip(s => s.Ai.Wiki, new AiWikiSettings()).RegisterModel);
    }
}
