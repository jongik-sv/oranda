using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.Core.Tests.Ai.Wiki.Register;

public class WikiAreaChangeTests
{
    private static readonly Guid ConnA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly SqlWikiArea Area1 = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "원자재", "/example/wiki/a");
    private static readonly SqlWikiArea Area2 = new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "생산", "/example/wiki/b");

    private static AiWikiEntry EntryFor(SqlWikiArea a, string? name = null) =>
        new(Guid.NewGuid(), name ?? a.Name + " · SQL", a.SqlFolder, WikiMode.Index, null, WikiAgentKind.ClaudeCode, "hash");

    private static (AiWikiSettings S, AiWikiEntry E1, AiWikiEntry E2) Sample()
    {
        var e1 = EntryFor(Area1);
        var e2 = EntryFor(Area2);
        var s = new AiWikiSettings { Entries = [e1, e2], ActiveId = e1.Id, ByConnection = new Dictionary<Guid, Guid> { [ConnA] = e1.Id } }
            .WithArea(Area1).WithArea(Area2).WithAreaFor(ConnA, Area1.Id).WithAreaOn(ConnA, Area2.Id, true).WithAreaFor(null, Area1.Id);
        return (s, e1, e2);
    }

    [Fact]
    public void WithoutArea_removes_area_entry_and_references()
    {
        var (s, e1, e2) = Sample();
        var r = s.WithoutArea(Area1.Id);
        Assert.Equal([Area2.Id], r.Areas.Select(a => a.Id));
        Assert.Equal([e2.Id], r.Entries.Select(e => e.Id));
        Assert.Null(r.ActiveId);
        Assert.DoesNotContain(e1.Id, r.ByConnection.Values);
        Assert.DoesNotContain(Area1.Id, r.AreaByConnection.Values);
        Assert.Null(r.LastAreaId);
        Assert.Equal([Area2.Id], r.AreasOnByConnection[ConnA]);
    }

    [Fact]
    public void WithoutArea_clears_areas_on_entry()
    {
        var (s, _, _) = Sample();
        var r = s.WithoutArea(Area2.Id);
        Assert.False(r.AreasOnByConnection.ContainsKey(ConnA));
        Assert.Equal(Area1.Id, r.LastAreaId);
    }

    [Fact]
    public void WithoutArea_unknown_id_changes_nothing()
    {
        var (s, _, _) = Sample();
        Assert.Equal(s, s.WithoutArea(Guid.NewGuid()));
    }

    [Fact]
    public void WithAreaChanged_rename_keeps_folder_and_consent()
    {
        var (s, e1, _) = Sample();
        var r = s.WithAreaChanged(Area1 with { Name = "자재" });
        Assert.Equal("자재", r.Areas.First(a => a.Id == Area1.Id).Name);
        var entry = r.Entries.First(e => e.Id == e1.Id);
        Assert.Equal("자재 · SQL", entry.Name);
        Assert.Equal(e1.Folder, entry.Folder);
        Assert.Equal("hash", entry.ConsentHash);
    }

    [Fact]
    public void WithAreaChanged_home_change_moves_entry_and_clears_consent()
    {
        var (s, e1, e2) = Sample();
        var moved = Area1 with { Home = "/example/wiki/new" };
        var r = s.WithAreaChanged(moved);
        var entry = r.Entries.First(e => e.Id == e1.Id);
        Assert.Equal(moved.SqlFolder, entry.Folder);
        Assert.Null(entry.ConsentHash);
        Assert.Equal("원자재 · SQL", entry.Name);
        Assert.Equal(e2, r.Entries.First(e => e.Id == e2.Id));
    }

    [Fact]
    public void WithAreaChanged_keeps_user_renamed_entry_name()
    {
        var e1 = EntryFor(Area1, "내 이름");
        var s = new AiWikiSettings { Entries = [e1] }.WithArea(Area1);
        var r = s.WithAreaChanged(Area1 with { Name = "자재", Home = "/example/wiki/new" });
        Assert.Equal("내 이름", r.Entries[0].Name);
        Assert.Equal(Path.Combine("/example/wiki/new", "SQL"), r.Entries[0].Folder);
    }

    [Fact]
    public void WithAreaChanged_unknown_id_changes_nothing()
    {
        var (s, _, _) = Sample();
        Assert.Equal(s, s.WithAreaChanged(new SqlWikiArea(Guid.NewGuid(), "x", "/y")));
    }
}
