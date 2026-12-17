using Avalonia.Controls;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Wiki;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Settings;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Chat;

/// <summary>위키 칩 메뉴의 업무·주 위키·참고 위키 절(설계 2026-12-15-wiki-query-register 시안 ④, 2c Task 4).</summary>
public class WikiChipScopeMenuTests
{
    private static readonly Guid Conn = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly SqlWikiArea Raw = new(Guid.Parse("a0000000-0000-0000-0000-000000000001"), "원자재", "/areas/raw");
    private static readonly SqlWikiArea Equip = new(Guid.Parse("a0000000-0000-0000-0000-000000000002"), "설비", "/areas/equip");
    private static readonly SqlWikiArea Gone = new(Guid.Parse("a0000000-0000-0000-0000-000000000003"), "품질", "/areas/gone");
    private static readonly AiWikiEntry Team = new(Guid.Parse("e0000000-0000-0000-0000-000000000001"), "팀 위키", "/wikis/team", WikiMode.Index, null, WikiAgentKind.ClaudeCode, null);
    private static readonly AiWikiEntry RawSql = new(Guid.Parse("e0000000-0000-0000-0000-000000000002"), "원자재 · SQL", Raw.SqlFolder, WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, null);

    private static ReferenceWiki Ref(int n) => new(Guid.Parse($"b0000000-0000-0000-0000-00000000000{n}"), "참고" + n, "/refs/r" + n);

    private sealed class FakeScanner : IWikiFolderScanner
    {
        public WikiFolderScan Scan(string folder) => new(folder, [], ["index.md"]);
    }

    private sealed class FakeDialogs : IWikiDialogs
    {
        public string? Folder { get; set; }

        public List<string?> PickTitles { get; } = [];

        public Task<string?> PickFolderAsync(CancellationToken ct, string? title = null)
        {
            PickTitles.Add(title);
            return Task.FromResult(Folder);
        }

        public Task<WikiMethodChoice?> ChooseMethodAsync(WikiMethodRequest request, CancellationToken ct) => Task.FromResult<WikiMethodChoice?>(null);

        public Task<bool> ConfirmAsync(WikiConsentRequest request, CancellationToken ct) => Task.FromResult(false);

        public Task<string?> RenameAsync(WikiRenameRequest request, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<int?> ChooseTimeoutAsync(int currentSeconds, CancellationToken ct) => Task.FromResult<int?>(null);
    }

    private sealed class FakeSetup(Func<SqlWikiSetupRequest, SqlWikiSetupResult?> answer) : IWikiRegisterDialogs
    {
        public List<SqlWikiSetupRequest> Requests { get; } = [];

        public Task<SqlWikiSetupResult?> SetupAsync(SqlWikiSetupRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }

        public Task<WikiRegisterResult?> RegisterAsync(WikiRegisterViewModel model, CancellationToken ct) => Task.FromResult<WikiRegisterResult?>(null);

        public bool IsOpen(SqlEditorViewModel tab) => false;

        public void Message(string text, bool failure)
        {
        }

        public void Notify(SqlEditorViewModel tab, string text, bool failure)
        {
        }

        public Task<string?> PickSqlFolderAsync(TopLevel? owner, CancellationToken ct) => Task.FromResult<string?>(null);

        /// <summary>폴더로 만든 뒤 연 자동 등록 창(업무, 접속, 폴더).</summary>
        public List<(SqlWikiArea Area, Guid? ConnectionId, string? Folder)> Imports { get; } = [];

        public void OpenAutoRegister(SqlWikiArea area, Guid? connectionId, string? folder) => Imports.Add((area, connectionId, folder));

        public Task<IReadOnlyList<string>> PickSqlFilesAsync(TopLevel? owner, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);

        public IReadOnlyList<WikiAutoRegisterTab> OpenSqlTabs() => [];
    }

    private sealed record Rig(SettingsService Settings, FakeDialogs Dialogs, AiChatViewModel Vm, HashSet<string> Folders)
    {
        public AiWikiSettings Wiki => Settings.Current.Ai.Wiki;
    }

    /// <summary>업무 셋(원자재 = 접속의 기본 업무, 설비, 폴더가 없는 품질), 주 위키 「팀 위키」, 원자재 SQL 위키 항목.</summary>
    private static Rig Make(Func<AiWikiSettings, AiWikiSettings>? change = null)
    {
        var wiki = new AiWikiSettings { Entries = [Team, RawSql], Areas = [Raw, Equip, Gone] }.WithAreaFor(Conn, Raw.Id);
        wiki = change?.Invoke(wiki) ?? wiki;
        var store = new InMemorySettingsStore { Current = new AppSettings { Ai = new AiSettings { Wiki = wiki } } };
        var settings = new SettingsService(store);
        settings.LoadAsync().GetAwaiter().GetResult();
        var dialogs = new FakeDialogs();
        var folders = new HashSet<string>(StringComparer.Ordinal) { Raw.SqlFolder, Equip.SqlFolder, Team.Folder, "/refs/r1", "/refs/r2", "/refs/r3", "/refs/r4", "/refs/new-ref" };
        var vm = new AiChatViewModel { SettingsProvider = () => settings.Current.Ai };
        vm.WikiDirectoryExists = folders.Contains;
        vm.Wiki = new WikiAttachFlow(new FakeScanner(), settings, dialogs);
        vm.ConnectionIdProvider = () => Conn;
        vm.RefreshWiki();
        return new Rig(settings, dialogs, vm, folders);
    }

    private static WikiMenuChoice Area(IReadOnlyList<WikiMenuChoice> menu, SqlWikiArea area) => menu.Single(c => c.Action == WikiMenuAction.AreaToggle && c.Id == area.Id);

    private static WikiMenuChoice Reference(IReadOnlyList<WikiMenuChoice> menu, Guid id) => menu.Single(c => c.Action == WikiMenuAction.ReferenceToggle && c.Id == id);

    [Fact]
    public void Menu_lists_area_section_main_section_reference_section_in_order()
    {
        var rig = Make(w => w.WithReference(Ref(1)).WithActive(Conn, Team.Id));
        var menu = rig.Vm.BuildWikiMenu();

        Assert.Equal(
            [
                WikiMenuAction.Header, WikiMenuAction.AreaToggle, WikiMenuAction.AreaToggle, WikiMenuAction.AreaToggle, WikiMenuAction.AreaAdd, WikiMenuAction.MyQueries, WikiMenuAction.ManageAreas, WikiMenuAction.Separator,
                WikiMenuAction.Header, WikiMenuAction.Select, WikiMenuAction.None, WikiMenuAction.Select, WikiMenuAction.Separator,
                WikiMenuAction.Attach, WikiMenuAction.SwitchMode, WikiMenuAction.Rename, WikiMenuAction.Remove, WikiMenuAction.Separator,
                WikiMenuAction.Header, WikiMenuAction.ReferenceToggle, WikiMenuAction.ReferenceAdd, WikiMenuAction.Separator,
                WikiMenuAction.Timeout,
            ],
            menu.Select(c => c.Action));
        var headers = menu.Where(c => c.Action == WikiMenuAction.Header).ToList();
        Assert.Equal(["업무 (내 SQL 위키 · 쓰기는 기본 업무에만)", "주 위키 · SQL 생성 기준", "참고 위키 (읽기만)"], headers.Select(h => h.Header));
        Assert.All(headers, h => Assert.False(h.IsEnabled));

        // 기본 업무가 맨 앞, 그 뒤 업무 목록 순서. 툴팁은 SQL 폴더.
        Assert.Equal(["원자재", "설비", "품질"], menu.Where(c => c.Action == WikiMenuAction.AreaToggle).Select(c => c.Header));
        Assert.Equal(Equip.SqlFolder, Area(menu, Equip).Tip);
        Assert.Equal("업무 추가…", menu.Single(c => c.Action == WikiMenuAction.AreaAdd).Header);

        // 주 위키: 팀 위키(체크) · 위키 없이 · 내 SQL 위키만(기본 업무의 SQL 위키로 켬).
        Assert.True(menu[9].IsChecked);
        Assert.Equal("팀 위키", menu[9].Header);
        Assert.Equal("내 SQL 위키만", menu[11].Header);
        Assert.Equal(RawSql.Id, menu[11].Id);
        Assert.True(menu[11].IsEnabled);
        Assert.False(menu[11].IsChecked);

        Assert.Equal("참고1", Reference(menu, Ref(1).Id).Header);
        Assert.False(Reference(menu, Ref(1).Id).IsChecked); // 참고 위키는 처음엔 꺼져 있다
        Assert.Equal("참고 위키 추가…", menu.Single(c => c.Action == WikiMenuAction.ReferenceAdd).Header);
        Assert.Equal(WikiMenuAction.Timeout, menu[^1].Action);
    }

    [Fact]
    public async Task Default_area_is_checked_and_cannot_be_unchecked()
    {
        var rig = Make();
        var raw = Area(rig.Vm.BuildWikiMenu(), Raw);

        Assert.True(raw.IsChecked);
        Assert.Equal("기본", raw.Hint);
        Assert.False(raw.IsEnabled);

        var before = rig.Wiki;
        await rig.Vm.RunWikiMenuAsync(raw);
        Assert.Equal(before.AreasOnByConnection, rig.Wiki.AreasOnByConnection);
        Assert.Equal([Raw], rig.Wiki.AreasOnFor(Conn));
        Assert.True(Area(rig.Vm.BuildWikiMenu(), Raw).IsChecked);
    }

    [Fact]
    public void Missing_area_is_disabled_with_not_found_hint()
    {
        var rig = Make(w => w.WithReference(new ReferenceWiki(Guid.NewGuid(), "사라진 참고", "/refs/missing")));
        var menu = rig.Vm.BuildWikiMenu();

        var gone = Area(menu, Gone);
        Assert.Equal("찾을 수 없음", gone.Hint);
        Assert.False(gone.IsEnabled);
        Assert.Equal(Gone.SqlFolder, gone.Tip);

        var equip = Area(menu, Equip);
        Assert.True(equip.IsEnabled);
        Assert.Null(equip.Hint);
        Assert.False(equip.IsChecked);

        var missingRef = menu.Single(c => c.Action == WikiMenuAction.ReferenceToggle);
        Assert.Equal("찾을 수 없음", missingRef.Hint);
        Assert.False(missingRef.IsEnabled);
        Assert.Equal("/refs/missing", missingRef.Tip);
    }

    [Fact]
    public async Task Missing_area_that_is_on_can_be_turned_off()
    {
        // 품질은 켜 둔 뒤 폴더가 사라졌다: 「찾을 수 없음」 이지만 켬 자리를 비울 수 있게 누를 수 있다.
        var rig = Make(w => w.WithAreaOn(Conn, Gone.Id, true));
        var gone = Area(rig.Vm.BuildWikiMenu(), Gone);
        Assert.True(gone.IsChecked);
        Assert.Equal("찾을 수 없음", gone.Hint);
        Assert.True(gone.IsEnabled);

        await rig.Vm.RunWikiMenuAsync(gone);

        Assert.Equal([Raw], rig.Wiki.AreasOnFor(Conn));
        var off = Area(rig.Vm.BuildWikiMenu(), Gone);
        Assert.False(off.IsChecked);
        Assert.False(off.IsEnabled); // 꺼지면 다시 켤 수 없다(폴더가 없다)

        // 기본 업무는 폴더가 없어도 켜진 채 누를 수 없다.
        var defaultGone = Area(Make(w => w.WithAreaFor(Conn, Gone.Id)).Vm.BuildWikiMenu(), Gone);
        Assert.True(defaultGone.IsChecked);
        Assert.False(defaultGone.IsEnabled);
    }

    [Fact]
    public void Default_row_and_my_sql_only_follow_the_connection_area_not_the_last_area()
    {
        // 다른 접속에서 설비에 등록해 마지막 업무가 설비가 되었다. 정해 둔 업무가 없는 접속은 「기본」 줄이 없고 점검도 하지 않는다.
        // 「내 SQL 위키만」 은 마지막 업무(설비)를 쓰려 하지만 설비 SQL 위키 항목이 없어 누를 수 없다.
        var other = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var rig = Make(w => w with { LastAreaId = Equip.Id });
        rig.Vm.ConnectionIdProvider = () => other;
        rig.Vm.RefreshWiki();
        var menu = rig.Vm.BuildWikiMenu();

        Assert.DoesNotContain(menu, c => c.Action == WikiMenuAction.AreaToggle && (c.Hint?.StartsWith("기본", StringComparison.Ordinal) ?? false));
        Assert.True(Area(menu, Equip).IsEnabled);
        Assert.False(Area(menu, Equip).IsChecked);
        Assert.False(menu.Single(c => c.Header == "내 SQL 위키만").IsEnabled);
        Assert.False(new WikiLintFlow(rig.Settings, directoryExists: rig.Folders.Contains).CanRun(rig.Wiki, other));
    }

    [Fact]
    public async Task My_sql_only_adopts_the_last_area_on_a_connection_without_its_own_area()
    {
        // 접속 A 에서 원자재를 정해 등록했다(마지막 업무 = 원자재). 접속 B 는 정해 둔 업무가 없다: 「내 SQL 위키만」 은 원자재로 켤 수 있다.
        var b = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var rig = Make();
        rig.Vm.ConnectionIdProvider = () => b;
        rig.Vm.RefreshWiki();
        Assert.Null(rig.Wiki.ExplicitAreaFor(b));

        var mine = rig.Vm.BuildWikiMenu().Single(c => c.Header == "내 SQL 위키만");
        Assert.True(mine.IsEnabled);
        Assert.Equal(RawSql.Id, mine.Id);
        Assert.Equal(Raw.Id, mine.AdoptAreaId);
        Assert.Equal("원자재 업무로 정합니다", mine.Hint);

        await rig.Vm.RunWikiMenuAsync(mine);

        Assert.Equal(Raw, rig.Wiki.ExplicitAreaFor(b)); // 사용자가 누른 것이라 B 의 기본 업무로 적는다
        Assert.Equal(RawSql.Id, rig.Wiki.ActiveFor(b)?.Id);
        var plan = WikiScopePlanner.Plan(rig.Wiki, b, rig.Folders.Contains);
        Assert.NotNull(plan);
        Assert.Equal(Raw.SqlFolder, plan.Run.Folder);
        Assert.Equal(Raw, plan.DefaultArea);
        Assert.Equal("업무: 원자재 ▾", rig.Vm.WikiChipText);
        var after = rig.Vm.BuildWikiMenu().Single(c => c.Header == "내 SQL 위키만");
        Assert.True(after.IsChecked);
        Assert.Null(after.AdoptAreaId); // 이제 정해 둔 업무다
        Assert.Null(after.Hint);

        // 업무가 하나도 없으면 누를 수 없다.
        var none = Make(_ => new AiWikiSettings { Entries = [Team] });
        none.Vm.ConnectionIdProvider = () => b;
        none.Vm.RefreshWiki();
        var noArea = none.Vm.BuildWikiMenu().Single(c => c.Header == "내 SQL 위키만");
        Assert.False(noArea.IsEnabled);
        Assert.Null(noArea.AdoptAreaId);
    }

    [Fact]
    public void My_sql_only_picks_the_consented_entry_of_the_area_folder()
    {
        // 원자재 SQL 폴더에 위키 항목이 둘(앞 것은 확인 전, 뒤 것은 확인함): 확인한 항목으로 켠다.
        var consented = RawSql with { Id = Guid.Parse("e0000000-0000-0000-0000-000000000009"), Name = "원자재 · SQL 2", Mode = WikiMode.Index, SkillName = null, ConsentHash = "hash" };
        var rig = Make(w => w with { Entries = [Team, RawSql, consented] });

        Assert.Equal(consented.Id, rig.Vm.BuildWikiMenu().Single(c => c.Header == "내 SQL 위키만").Id);
        Assert.Equal(consented, WikiAiGate.EntryFor(rig.Wiki, Raw));
        Assert.Equal(RawSql, WikiAiGate.EntryFor(rig.Wiki with { Entries = [Team, RawSql, consented with { ConsentHash = null }] }, Raw)); // 둘 다 확인 전이면 첫 것
        Assert.Null(WikiAiGate.EntryFor(rig.Wiki, Equip));
    }

    [Fact]
    public void Area_entries_are_not_listed_as_main_wikis()
    {
        var rig = Make();
        var main = rig.Vm.BuildWikiMenu().Where(c => c.Action == WikiMenuAction.Select).ToList();

        Assert.DoesNotContain(main, c => c.Header == RawSql.Name);
        Assert.Equal(["팀 위키", "내 SQL 위키만"], main.Select(c => c.Header));
    }

    [Fact]
    public async Task Toggling_area_saves_areas_on_for_connection()
    {
        var rig = Make();
        await rig.Vm.RunWikiMenuAsync(Area(rig.Vm.BuildWikiMenu(), Equip));

        Assert.Equal([Raw, Equip], rig.Wiki.AreasOnFor(Conn));
        Assert.Empty(rig.Wiki.AreasOnFor(Guid.NewGuid()).Where(a => a.Id == Equip.Id)); // 다른 접속은 그대로
        Assert.True(Area(rig.Vm.BuildWikiMenu(), Equip).IsChecked);

        await rig.Vm.RunWikiMenuAsync(Area(rig.Vm.BuildWikiMenu(), Equip));
        Assert.Equal([Raw], rig.Wiki.AreasOnFor(Conn));
    }

    [Fact]
    public async Task Fourth_reference_shows_limit_notice_and_stays_off()
    {
        var rig = Make(w => w.WithReference(Ref(1)).WithReference(Ref(2)).WithReference(Ref(3)).WithReference(Ref(4))
            .WithReferenceOn(Conn, Ref(1).Id, true).WithReferenceOn(Conn, Ref(2).Id, true).WithReferenceOn(Conn, Ref(3).Id, true));

        await rig.Vm.RunWikiMenuAsync(Reference(rig.Vm.BuildWikiMenu(), Ref(4).Id));

        Assert.Equal([Ref(1), Ref(2), Ref(3)], rig.Wiki.ReferencesOnFor(Conn));
        Assert.False(Reference(rig.Vm.BuildWikiMenu(), Ref(4).Id).IsChecked);
        Assert.Equal("참고 위키는 3개까지 켤 수 있습니다", Assert.IsType<ChatAssistantEntry>(rig.Vm.Entries[^1]).Text);

        // 하나를 끄면 켤 수 있다.
        await rig.Vm.RunWikiMenuAsync(Reference(rig.Vm.BuildWikiMenu(), Ref(1).Id));
        await rig.Vm.RunWikiMenuAsync(Reference(rig.Vm.BuildWikiMenu(), Ref(4).Id));
        Assert.Equal([Ref(2), Ref(3), Ref(4)], rig.Wiki.ReferencesOnFor(Conn));
    }

    [Fact]
    public async Task Adding_reference_picks_folder_and_turns_it_on()
    {
        var rig = Make();
        rig.Dialogs.Folder = "/refs/new-ref";

        await rig.Vm.RunWikiMenuAsync(rig.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.ReferenceAdd));

        Assert.Equal("참고 위키 폴더 고르기…", Assert.Single(rig.Dialogs.PickTitles));
        var added = Assert.Single(rig.Wiki.References);
        Assert.Equal("new-ref", added.Name);
        Assert.Equal("/refs/new-ref", added.Folder);
        Assert.Equal([added], rig.Wiki.ReferencesOnFor(Conn));
        Assert.True(Reference(rig.Vm.BuildWikiMenu(), added.Id).IsChecked);

        // 같은 폴더를 다시 고르면 새로 만들지 않는다.
        await rig.Vm.RunWikiMenuAsync(rig.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.ReferenceAdd));
        Assert.Single(rig.Wiki.References);

        // 3개가 차 있으면 더하기만 하고 켜지 않고 알린다.
        var full = Make(w => w.WithReference(Ref(1)).WithReference(Ref(2)).WithReference(Ref(3))
            .WithReferenceOn(Conn, Ref(1).Id, true).WithReferenceOn(Conn, Ref(2).Id, true).WithReferenceOn(Conn, Ref(3).Id, true));
        full.Dialogs.Folder = "/refs/new-ref";
        await full.Vm.RunWikiMenuAsync(full.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.ReferenceAdd));
        Assert.Equal(4, full.Wiki.References.Count);
        Assert.Equal(3, full.Wiki.ReferencesOnFor(Conn).Count);
        Assert.Equal("참고 위키는 3개까지 켤 수 있습니다", Assert.IsType<ChatAssistantEntry>(full.Vm.Entries[^1]).Text);

        // 취소하면 아무것도 바꾸지 않는다.
        var cancel = Make();
        await cancel.Vm.RunWikiMenuAsync(cancel.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.ReferenceAdd));
        Assert.Empty(cancel.Wiki.References);
    }

    [Fact]
    public async Task Chip_text_shows_main_wiki_and_areas()
    {
        // 위키 없이: 업무가 있어도 칩은 그대로.
        var rig = Make();
        Assert.Equal("위키 ▾", rig.Vm.WikiChipText);
        Assert.False(rig.Vm.HasActiveWiki);

        // 주 위키 + 기본 업무(+ 켠 업무).
        await rig.Vm.RunWikiMenuAsync(rig.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.Select && c.Id == Team.Id));
        Assert.Equal("위키: 팀 위키 · 업무: 원자재 ▾", rig.Vm.WikiChipText);
        await rig.Vm.RunWikiMenuAsync(Area(rig.Vm.BuildWikiMenu(), Equip));
        Assert.Equal("위키: 팀 위키 · 업무: 원자재 + 설비 ▾", rig.Vm.WikiChipText);

        // 내 SQL 위키만: 업무만.
        var mine = rig.Vm.BuildWikiMenu().Single(c => c.Header == "내 SQL 위키만");
        await rig.Vm.RunWikiMenuAsync(mine);
        Assert.Equal(RawSql.Id, rig.Wiki.ActiveFor(Conn)?.Id);
        Assert.Equal("업무: 원자재 + 설비 ▾", rig.Vm.WikiChipText);
        Assert.True(rig.Vm.HasActiveWiki);
        Assert.Equal(RawSql.Id, rig.Vm.ActiveWiki?.Id);
        var menu = rig.Vm.BuildWikiMenu();
        Assert.True(menu.Single(c => c.Header == "내 SQL 위키만").IsChecked);
        Assert.False(menu.Single(c => c.Action == WikiMenuAction.None).IsChecked);

        // 업무가 없으면 지금과 같다.
        var plain = Make(w => new AiWikiSettings { Entries = [Team] }.WithActive(Conn, Team.Id));
        Assert.Equal("위키: 팀 위키 ▾", plain.Vm.WikiChipText);
        var noArea = plain.Vm.BuildWikiMenu().Single(c => c.Header == "내 SQL 위키만");
        Assert.False(noArea.IsEnabled);
    }

    [Fact]
    public void Chip_values_reuse_the_plan_made_at_refresh()
    {
        var rig = Make(w => w.WithActive(Conn, Team.Id).WithAreaOn(Conn, Equip.Id, true));
        var probes = 0;
        rig.Vm.WikiDirectoryExists = f =>
        {
            probes++;
            return rig.Folders.Contains(f);
        };
        rig.Vm.RefreshWiki();
        var afterRefresh = probes;
        Assert.True(afterRefresh > 0);

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal("위키: 팀 위키 · 업무: 원자재 + 설비 ▾", rig.Vm.WikiChipText);
            Assert.Equal(Team.Folder, rig.Vm.WikiChipTip);
            Assert.Equal(Team.Id, rig.Vm.ActiveWiki?.Id);
            Assert.True(rig.Vm.HasActiveWiki);
        }

        Assert.Equal(afterRefresh, probes); // 칩 글·툴팁·켜짐은 폴더를 다시 살피지 않는다

        rig.Folders.Remove(Equip.SqlFolder);
        rig.Vm.RefreshWiki();
        Assert.Equal("위키: 팀 위키 · 업무: 원자재 ▾", rig.Vm.WikiChipText); // 다시 그리면 새 계산
    }

    [Fact]
    public async Task Adding_area_opens_setup_even_with_a_default_area_and_turns_it_on()
    {
        // 기본 업무가 있으면 「기본 업무로 쓰기」 를 꺼 둔 채 준비 창을 열고, 사용자가 그대로 두면 기본은 그대로이며 새 업무를 켠다.
        var rig = Make();
        var added = new SqlWikiArea(Guid.NewGuid(), "생산", "/areas/prod");
        var setup = new FakeSetup(request => new SqlWikiSetupResult(added, request.DefaultForConnection, []));
        rig.Vm.AddWikiArea = new WikiRegisterFlow(rig.Settings, setup, new FakeScanner()).AddAreaAsync;

        await rig.Vm.RunWikiMenuAsync(rig.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.AreaAdd));

        var request = Assert.Single(setup.Requests); // 기본 업무가 있어도 준비 창을 연다
        Assert.Equal(Conn, request.ConnectionId);
        Assert.False(request.DefaultForConnection);
        Assert.Contains(rig.Wiki.Areas, a => a.Id == added.Id);
        Assert.Equal(Raw.Id, rig.Wiki.AreaFor(Conn)?.Id);
        Assert.Equal([Raw.Id, added.Id], rig.Wiki.AreasOnFor(Conn).Select(a => a.Id));

        // 첫 업무면 처음부터 「기본 업무로 쓰기」 가 켜져 있어 기본 업무가 된다(레벨 1 동작).
        var first = Make(_ => new AiWikiSettings { Entries = [Team] });
        var firstSetup = new FakeSetup(request => new SqlWikiSetupResult(added, request.DefaultForConnection, []));
        first.Vm.AddWikiArea = new WikiRegisterFlow(first.Settings, firstSetup, new FakeScanner()).AddAreaAsync;
        await first.Vm.RunWikiMenuAsync(first.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.AreaAdd));
        Assert.True(Assert.Single(firstSetup.Requests).DefaultForConnection);
        Assert.Equal(added.Id, first.Wiki.AreaFor(Conn)?.Id);
        Assert.Equal([added.Id], first.Wiki.AreasOnFor(Conn).Select(a => a.Id));

        // 마지막 업무만 있고 이 접속에 정해 둔 업무가 없으면(칩에 「기본」 줄이 없다) 처음부터 켜져 있다.
        var lastOnly = Make(w => new AiWikiSettings { Entries = [Team], Areas = [Raw], LastAreaId = Raw.Id });
        var lastOnlySetup = new FakeSetup(request => new SqlWikiSetupResult(added, request.DefaultForConnection, []));
        lastOnly.Vm.AddWikiArea = new WikiRegisterFlow(lastOnly.Settings, lastOnlySetup, new FakeScanner()).AddAreaAsync;
        await lastOnly.Vm.RunWikiMenuAsync(lastOnly.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.AreaAdd));
        Assert.True(Assert.Single(lastOnlySetup.Requests).DefaultForConnection);
        Assert.Equal(added.Id, lastOnly.Wiki.ExplicitAreaFor(Conn)?.Id);

        // 준비 창의 「기본 업무로 쓰기」 처음 값은 요청을 따른다.
        Assert.False(new SqlWikiSetupViewModel(request, rig.Wiki, new FakeDialogs(), new Wiki.Register.WikiRegisterCommandTests.FakeGit()).DefaultForConnection);
        Assert.True(new SqlWikiSetupViewModel(request with { DefaultForConnection = true }, rig.Wiki, new FakeDialogs(), new Wiki.Register.WikiRegisterCommandTests.FakeGit()).DefaultForConnection);
    }

    [Fact]
    public Task Flyout_renders_headers_and_disabled_items() => HeadlessHost.Run(async () =>
    {
        var rig = Make(w => w.WithActive(Conn, Team.Id));
        rig.Vm.AddWikiArea = (_, _) => Task.FromResult<SqlWikiArea?>(null);
        rig.Vm.OpenMyQueries = _ => Task.CompletedTask;
        rig.Vm.OpenWikiAreas = _ => Task.CompletedTask; // 꺼진 줄은 머리 셋과 폴더 없는 업무뿐이게
        var window = new Window { Width = 440, Height = 600, Content = new AiChatView { DataContext = rig.Vm } };
        window.Show();
        await Task.Yield();
        var view = (AiChatView)window.Content!;

        var flyout = AiChatView.BuildWikiFlyout(rig.Vm);
        flyout.ShowAt(view.FindControl<Button>("WikiChip")!);
        await Task.Yield();

        var items = flyout.Items.ToList();
        var first = Assert.IsType<MenuItem>(items[0]);
        Assert.False(first.IsEnabled); // 머리 항목은 누를 수 없다
        Assert.Equal(MenuItemToggleType.None, first.ToggleType);

        var menuItems = items.OfType<MenuItem>().ToList();
        Assert.Equal(3, menuItems.Count(m => !m.IsEnabled && m.ToggleType == MenuItemToggleType.None)); // 머리 셋
        var raw = menuItems.Single(m => m.ToggleType == MenuItemToggleType.CheckBox && m.IsChecked && !m.IsEnabled && ToolTip.GetTip(m) as string == Raw.SqlFolder);
        Assert.NotNull(raw);
        Assert.Contains(menuItems, m => !m.IsEnabled && ToolTip.GetTip(m) as string == Gone.SqlFolder);
        Assert.True(ToolTip.GetShowOnDisabled(menuItems.First(m => ToolTip.GetTip(m) as string == Gone.SqlFolder)));
        Assert.Contains(menuItems, m => m.IsEnabled && ToolTip.GetTip(m) as string == Equip.SqlFolder);

        flyout.Hide();
        window.Close();
    });
}
