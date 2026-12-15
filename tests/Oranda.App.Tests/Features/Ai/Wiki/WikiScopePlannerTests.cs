using Oranda.App.Features.Ai.Wiki;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Language.Ai.Wiki;

namespace Oranda.App.Tests.Features.Ai.Wiki;

/// <summary>위키 질문의 실행 범위(설계 2026-12-15-wiki-query-register §4): 실행 폴더·읽기로 더하는 폴더·프롬프트의 개인·참고 위키 목록.</summary>
public class WikiScopePlannerTests
{
    private static readonly Guid Connection = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly SqlWikiArea Order = new(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001"), "주문", "/wikis/order");

    private static readonly SqlWikiArea Stock = new(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002"), "재고", "/wikis/stock");

    private static readonly SqlWikiArea Ship = new(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000003"), "출하", "/wikis/ship");

    private static readonly AiWikiEntry Team = new(
        Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), "팀 위키", "/wikis/team", WikiMode.Skill, "nl2sql", WikiAgentKind.ClaudeCode, "hash-1");

    private static readonly AiWikiEntry OrderEntry = new(
        Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002"), "주문 SQL", Order.SqlFolder, WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, "hash-2");

    private static readonly AiWikiEntry StockEntry = new(
        Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003"), "재고 SQL", Stock.SqlFolder, WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, "hash-3");

    private static readonly ReferenceWiki RefA = new(Guid.Parse("cccccccc-0000-0000-0000-000000000001"), "참고 A", "/refs/a");

    private static readonly ReferenceWiki RefB = new(Guid.Parse("cccccccc-0000-0000-0000-000000000002"), "참고 B", "/refs/b");

    private static readonly ReferenceWiki RefC = new(Guid.Parse("cccccccc-0000-0000-0000-000000000003"), "참고 C", "/refs/c");

    private static readonly ReferenceWiki RefD = new(Guid.Parse("cccccccc-0000-0000-0000-000000000004"), "참고 D", "/refs/d");

    /// <summary>업무 셋·참고 넷·위키 항목 셋, 접속의 기본 업무 = 주문.</summary>
    private static AiWikiSettings Settings(AiWikiEntry? active) =>
        new AiWikiSettings { Entries = [Team, OrderEntry, StockEntry], Areas = [Order, Stock, Ship], References = [RefA, RefB, RefC, RefD] }
            .WithActive(Connection, active?.Id)
            .WithAreaFor(Connection, Order.Id);

    private static Func<string, bool> Existing(params string[] folders) => f => folders.Any(x => WikiNames.SameFolder(x, f));

    private static readonly Func<string, bool> All = _ => true;

    [Fact]
    public void Main_wiki_runs_and_personal_areas_are_added_read_only()
    {
        var wiki = Settings(Team).WithAreaOn(Connection, Stock.Id, on: true);

        var plan = WikiScopePlanner.Plan(wiki, Connection, All);

        Assert.NotNull(plan);
        Assert.Equal(Team, plan.Run);
        Assert.Equal([Order.SqlFolder, Stock.SqlFolder], plan.ReadDirectories);
        Assert.Equal([new WikiPromptWiki("주문", Order.SqlFolder, IsDefault: true), new WikiPromptWiki("재고", Stock.SqlFolder)], plan.Personal);
        Assert.Empty(plan.References);
        Assert.Equal(Order, plan.DefaultArea);
    }

    [Fact]
    public void Registering_into_another_area_on_one_connection_does_not_change_another_connections_scope()
    {
        // 접속 A 에서 기본으로 삼지 않고 재고에 등록했다(마지막 업무 = 재고). 접속 B(정해 둔 업무 없음)와 접속 A 의 질문 범위는 그대로다.
        var connectionB = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var before = Settings(Team).WithActive(connectionB, Team.Id);
        var after = before with { LastAreaId = Stock.Id };

        var planB = WikiScopePlanner.Plan(after, connectionB, All);
        Assert.NotNull(planB);
        Assert.Empty(planB.Personal);
        Assert.Empty(planB.ReadDirectories);
        Assert.Null(planB.DefaultArea);
        Assert.Empty(after.AreasOnFor(connectionB));
        Assert.Equal(before.AreasOnFor(connectionB), after.AreasOnFor(connectionB));

        var planA = WikiScopePlanner.Plan(after, Connection, All);
        Assert.Equal(Order, planA?.DefaultArea);
        Assert.Equal([Order.SqlFolder], planA?.ReadDirectories);
    }

    [Fact]
    public void Wiki_off_returns_null_even_with_areas()
    {
        var wiki = Settings(active: null).WithAreaOn(Connection, Stock.Id, on: true).WithReferenceOn(Connection, RefA.Id, on: true); // 칩에서 「없음」

        Assert.Null(WikiScopePlanner.Plan(wiki, Connection, All)); // 기본 업무 SQL 위키로 대신 돌지 않는다: 일반 대화
        Assert.Null(WikiScopePlanner.Plan(wiki, connectionId: null, All));
    }

    [Fact]
    public void Missing_area_folder_is_left_out()
    {
        var wiki = Settings(Team).WithAreaOn(Connection, Stock.Id, on: true).WithAreaOn(Connection, Ship.Id, on: true);

        var plan = WikiScopePlanner.Plan(wiki, Connection, Existing(Order.SqlFolder, Ship.SqlFolder));

        Assert.NotNull(plan);
        Assert.Equal([Order.SqlFolder, Ship.SqlFolder], plan.ReadDirectories);
        Assert.Equal(["주문", "출하"], plan.Personal.Select(p => p.Name));

        // 기본 업무 폴더가 없어도 기본 업무 자체는 알려 준다(점검이 따로 본다).
        Assert.Equal(Order, WikiScopePlanner.Plan(Settings(Team), Connection, Existing())?.DefaultArea);
    }

    [Fact]
    public void Same_folder_is_added_once()
    {
        var sameAsOrder = new ReferenceWiki(Guid.Parse("cccccccc-0000-0000-0000-000000000009"), "주문 사본", Order.SqlFolder + "/");
        var sameAsTeam = new ReferenceWiki(Guid.Parse("cccccccc-0000-0000-0000-00000000000a"), "팀 사본", Team.Folder);
        var wiki = Settings(Team) with { References = [sameAsOrder, sameAsTeam, RefA] };
        wiki = wiki.WithReferenceOn(Connection, sameAsOrder.Id, on: true).WithReferenceOn(Connection, sameAsTeam.Id, on: true).WithReferenceOn(Connection, RefA.Id, on: true);

        var plan = WikiScopePlanner.Plan(wiki, Connection, All);

        Assert.NotNull(plan);
        Assert.Equal([Order.SqlFolder, RefA.Folder], plan.ReadDirectories); // 주문 사본은 한 번, 실행 폴더와 같은 것은 빠진다
    }

    [Fact]
    public void Area_entry_active_runs_personal_only()
    {
        // 「내 SQL 위키만」: 기본 업무(주문) SQL 위키를 골랐다. 주 위키가 아니고 그 폴더에서 돈다.
        var wiki = Settings(OrderEntry).WithAreaOn(Connection, Stock.Id, on: true);

        Assert.True(WikiScopePlanner.IsAreaEntry(wiki, OrderEntry));
        Assert.True(WikiScopePlanner.IsAreaEntry(wiki, StockEntry));
        Assert.False(WikiScopePlanner.IsAreaEntry(wiki, Team));

        var plan = WikiScopePlanner.Plan(wiki, Connection, All);

        Assert.NotNull(plan);
        Assert.Equal(OrderEntry, plan.Run);
        Assert.Equal([Stock.SqlFolder], plan.ReadDirectories); // 실행 폴더(주문 SQL)는 더하지 않는다
        Assert.Equal([new WikiPromptWiki("주문", Order.SqlFolder, IsDefault: true), new WikiPromptWiki("재고", Stock.SqlFolder)], plan.Personal);
        Assert.Equal(Order, plan.DefaultArea);

        // 다른 업무(재고)의 SQL 위키를 골랐으면 그 업무가 기본이다(접속의 업무 = 주문은 켠 업무로 읽기만 더한다).
        var other = WikiScopePlanner.Plan(Settings(StockEntry), Connection, All);

        Assert.NotNull(other);
        Assert.Equal(StockEntry, other.Run);
        Assert.Equal([Order.SqlFolder], other.ReadDirectories);
        Assert.Equal([new WikiPromptWiki("재고", Stock.SqlFolder, IsDefault: true), new WikiPromptWiki("주문", Order.SqlFolder)], other.Personal);
        Assert.Equal(Stock, other.DefaultArea);
    }

    [Fact]
    public void Area_entry_active_with_missing_folder_returns_null()
    {
        var wiki = Settings(OrderEntry).WithAreaOn(Connection, Stock.Id, on: true);

        Assert.Null(WikiScopePlanner.Plan(wiki, Connection, Existing(Stock.SqlFolder, Team.Folder))); // 고른 업무 SQL 폴더가 없다: 다른 업무로 대신 돌지 않는다
    }

    [Fact]
    public void References_on_and_existing_are_added_after_areas()
    {
        var wiki = Settings(Team).WithAreaOn(Connection, Stock.Id, on: true);
        wiki = wiki with { ReferencesOnByConnection = new Dictionary<Guid, IReadOnlyList<Guid>> { [Connection] = [RefC.Id, RefA.Id, RefB.Id, RefD.Id] } }; // 손으로 고친 설정: 넷

        var plan = WikiScopePlanner.Plan(wiki, Connection, Existing(Order.SqlFolder, Stock.SqlFolder, RefB.Folder, RefC.Folder, RefD.Folder));

        Assert.NotNull(plan);
        Assert.Equal([new WikiPromptWiki("참고 B", RefB.Folder), new WikiPromptWiki("참고 C", RefC.Folder), new WikiPromptWiki("참고 D", RefD.Folder)], plan.References); // 없는 A 는 빼고 목록 순서로 셋까지
        Assert.Equal([Order.SqlFolder, Stock.SqlFolder, RefB.Folder, RefC.Folder, RefD.Folder], plan.ReadDirectories);

        var capped = WikiScopePlanner.Plan(wiki, Connection, All);
        Assert.NotNull(capped);
        Assert.Equal(["참고 A", "참고 B", "참고 C"], capped.References.Select(r => r.Name)); // 셋까지
    }
}
