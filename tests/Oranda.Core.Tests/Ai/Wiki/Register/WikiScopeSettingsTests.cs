using System.Text.Json;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Serialization;
using Oranda.Core.Settings;

namespace Oranda.Core.Tests.Ai.Wiki.Register;

/// <summary>참고 위키와 접속별 켠 업무·참고 위키(2c).</summary>
public class WikiScopeSettingsTests
{
    private static readonly Guid Conn = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly SqlWikiArea A = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "원자재", "/example/wiki/a");
    private static readonly SqlWikiArea B = new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "생산", "/example/wiki/b");
    private static readonly SqlWikiArea C = new(Guid.Parse("33333333-3333-3333-3333-333333333333"), "품질", "/example/wiki/c");

    private static AiWikiSettings Areas() =>
        new AiWikiSettings().WithArea(A).WithArea(B).WithArea(C).WithAreaFor(Conn, B.Id);

    private static ReferenceWiki Ref(int n) =>
        new(Guid.Parse($"{n}0000000-0000-0000-0000-000000000000"), $"ref{n}", $"/example/ref{n}");

    private static AiWikiSettings RoundTrip(AiWikiSettings wiki)
    {
        var json = JsonSerializer.Serialize(new AppSettings { Ai = new AiSettings { Wiki = wiki } }, OrandaJsonContext.Default.AppSettings);
        return JsonSerializer.Deserialize(json, OrandaJsonContext.Default.AppSettings)!.Ai.Wiki;
    }

    [Fact]
    public void Default_area_is_always_first_and_on()
    {
        var wiki = Areas().WithAreaOn(Conn, C.Id, true);
        Assert.Equal([B, C], wiki.AreasOnFor(Conn));
    }

    [Fact]
    public void Default_area_cannot_be_turned_off()
    {
        var wiki = Areas().WithAreaOn(Conn, C.Id, true).WithAreaOn(Conn, B.Id, false);
        Assert.Equal([B, C], wiki.AreasOnFor(Conn));
    }

    [Fact]
    public void No_connection_uses_empty_key()
    {
        var wiki = Areas().WithAreaOn(null, C.Id, true);
        Assert.Equal([C.Id], wiki.AreasOnByConnection[Guid.Empty]);
    }

    [Fact]
    public void Areas_on_follow_areas_order_skip_unknown_and_have_no_duplicates()
    {
        var wiki = Areas().WithAreaOn(Conn, C.Id, true).WithAreaOn(Conn, A.Id, true).WithAreaOn(Conn, A.Id, true);
        Assert.Equal([B, A, C], wiki.AreasOnFor(Conn));
        Assert.Equal([A.Id, C.Id], wiki.AreasOnByConnection[Conn].OrderBy(x => x));
        Assert.Equal(wiki, wiki.WithAreaOn(Conn, Guid.NewGuid(), true));
        Assert.Equal([B, A, C], wiki.WithAreaOn(Conn, A.Id, false).WithAreaOn(Conn, A.Id, true).AreasOnFor(Conn));
        Assert.Equal([B, C], wiki.WithAreaOn(Conn, A.Id, false).AreasOnFor(Conn));
    }

    [Fact]
    public void Areas_on_ignore_the_last_area_fallback()
    {
        // 다른 접속에서 C 를 등록해 마지막 업무가 C 가 되어도, 정해 둔 업무가 없는 접속·접속 없음의 켠 업무에는 들어가지 않는다.
        var other = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var wiki = Areas() with { LastAreaId = C.Id };
        Assert.Empty(wiki.AreasOnFor(other));
        Assert.Empty(wiki.AreasOnFor(null));
        Assert.Equal([B], wiki.AreasOnFor(Conn));

        // 마지막 업무라도 정해 둔 업무가 아니면 켜고 끌 수 있다.
        var on = wiki.WithAreaOn(other, C.Id, true);
        Assert.Equal([C], on.AreasOnFor(other));
        Assert.Empty(on.WithAreaOn(other, C.Id, false).AreasOnFor(other));
    }

    [Fact]
    public void Without_default_area_only_turned_on_areas_are_returned()
    {
        var wiki = new AiWikiSettings().WithArea(A).WithArea(C).WithAreaOn(Conn, C.Id, true);
        Assert.Equal([C], wiki.AreasOnFor(Conn));
    }

    [Fact]
    public void Fourth_reference_is_not_turned_on()
    {
        var wiki = new AiWikiSettings().WithReference(Ref(1)).WithReference(Ref(2)).WithReference(Ref(3)).WithReference(Ref(4));
        wiki = wiki.WithReferenceOn(Conn, Ref(1).Id, true).WithReferenceOn(Conn, Ref(2).Id, true).WithReferenceOn(Conn, Ref(3).Id, true);
        var again = wiki.WithReferenceOn(Conn, Ref(4).Id, true);
        Assert.Equal(3, again.ReferencesOnFor(Conn).Count);
        Assert.Same(wiki, again);
        Assert.Equal([Ref(1), Ref(2), Ref(3)], again.ReferencesOnFor(Conn));
        Assert.Equal([Ref(1), Ref(3)], wiki.WithReferenceOn(Conn, Ref(2).Id, false).ReferencesOnFor(Conn));
    }

    [Fact]
    public void WithReference_replaces_same_id()
    {
        var wiki = new AiWikiSettings().WithReference(Ref(1)).WithReference(Ref(1) with { Name = "renamed" });
        Assert.Equal("renamed", Assert.Single(wiki.References).Name);
    }

    [Fact]
    public void Removing_reference_clears_it_from_every_connection()
    {
        var other = Guid.NewGuid();
        var wiki = new AiWikiSettings().WithReference(Ref(1)).WithReference(Ref(2))
            .WithReferenceOn(Conn, Ref(1).Id, true).WithReferenceOn(other, Ref(1).Id, true).WithReferenceOn(other, Ref(2).Id, true)
            .WithoutReference(Ref(1).Id);
        Assert.Equal([Ref(2)], wiki.References);
        Assert.Empty(wiki.ReferencesOnFor(Conn));
        Assert.Equal([Ref(2)], wiki.ReferencesOnFor(other));
    }

    [Fact]
    public void Round_trips_new_keys_and_skips_broken_values()
    {
        var wiki = Areas().WithAreaOn(Conn, C.Id, true).WithAreaOn(null, A.Id, true)
            .WithReference(Ref(1)).WithReferenceOn(Conn, Ref(1).Id, true);
        var back = RoundTrip(wiki);
        Assert.Equal(wiki, back);
        Assert.Equal([Ref(1)], back.ReferencesOnFor(Conn));
        Assert.Equal([B, C], back.AreasOnFor(Conn));

        var broken = JsonSerializer.Deserialize(
            """{ "ai": { "wiki": { "areasOnByConnection": {"not-a-guid": ["x"]}, "referencesOnByConnection": {"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa": ["x", 5, "10000000-0000-0000-0000-000000000000"]}, "references": [{"id":"bad"}, 3, {"id":"10000000-0000-0000-0000-000000000000","folder":"/example/r"}] } } }""",
            OrandaJsonContext.Default.AppSettings)!.Ai.Wiki;
        Assert.Empty(broken.AreasOnByConnection);
        Assert.Equal("r", Assert.Single(broken.References).Name);
        Assert.Equal([Guid.Parse("10000000-0000-0000-0000-000000000000")], broken.ReferencesOnByConnection[Conn]);
    }

    [Fact]
    public void Equals_includes_new_fields()
    {
        var baseline = Areas();
        Assert.NotEqual(baseline, baseline.WithReference(Ref(1)));
        Assert.NotEqual(baseline, baseline.WithAreaOn(Conn, C.Id, true));
        var withRef = baseline.WithReference(Ref(1));
        Assert.NotEqual(withRef, withRef.WithReferenceOn(Conn, Ref(1).Id, true));
        Assert.Equal(withRef.WithReferenceOn(Conn, Ref(1).Id, true), withRef.WithReferenceOn(Conn, Ref(1).Id, true));
    }
}
