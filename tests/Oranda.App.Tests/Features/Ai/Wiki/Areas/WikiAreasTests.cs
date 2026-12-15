using Avalonia.Controls;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Wiki;
using Oranda.App.Features.Ai.Wiki.Areas;
using Oranda.App.Features.Localization;
using Oranda.App.Shell;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Settings;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Wiki.Areas;

/// <summary>「업무 관리」 창: 목록 상태·이름 바꾸기·홈 바꾸기·빼기·참고 위키. 임시 홈과 메모리 설정 저장소만 쓴다.</summary>
[Collection("UiLanguage")]
[ResetUiLanguage]
public sealed class WikiAreasTests : IDisposable
{
    private static readonly Guid Conn = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private static readonly string[] ControlNames = ["AreaList", "ReferenceList", "AddAreaButton", "RenameAreaButton", "ChangeHomeButton", "RemoveAreaButton", "OpenAreaButton", "AddReferenceButton", "RenameReferenceButton", "RemoveReferenceButton", "OpenReferenceButton", "NoticeText"];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "oranda-areas-" + Guid.NewGuid().ToString("N"));

    public WikiAreasTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public async Task Lists_areas_with_status_and_default_mark()
    {
        var rig = await MakeAsync();
        Assert.Equal(3, rig.Vm.Areas.Count);
        var ready = rig.Vm.Areas.Single(a => a.Id == rig.Ready.Id);
        Assert.Equal("준비됨", ready.Status);
        Assert.True(ready.IsDefault);
        Assert.Equal("이 접속의 기본", ready.DefaultText);
        Assert.Equal("찾을 수 없음", rig.Vm.Areas.Single(a => a.Id == rig.Gone.Id).Status);
        var bare = rig.Vm.Areas.Single(a => a.Id == rig.Bare.Id);
        Assert.Equal("SQL 위키 없음", bare.Status);
        Assert.False(bare.IsDefault);
        Assert.Equal("", bare.DefaultText);
        Assert.Equal(["있음", "찾을 수 없음"], rig.Vm.References.Select(r => r.Status));
    }

    [Fact]
    public async Task Rename_area_follows_the_wiki_entry_and_rejects_duplicates()
    {
        var rig = await MakeAsync();
        rig.Vm.SelectedArea = rig.Vm.Areas.Single(a => a.Id == rig.Ready.Id);

        rig.Vm.AskName = (_, _, _) => Task.FromResult<string?>("  RETURNS  ");
        await rig.Vm.RenameAreaCommand.ExecuteAsync(null);
        var wiki = rig.Settings.Current.Ai.Wiki;
        Assert.Equal("RETURNS", wiki.Areas.Single(a => a.Id == rig.Ready.Id).Name);
        Assert.Equal("RETURNS · SQL", wiki.Entries.Single().Name);
        Assert.Equal("RETURNS", rig.Vm.Areas.Single(a => a.Id == rig.Ready.Id).Name);

        rig.Vm.AskName = (_, _, _) => Task.FromResult<string?>("ghost"); // 다른 업무와 대소문자만 다르게 겹침
        await rig.Vm.RenameAreaCommand.ExecuteAsync(null);
        Assert.Equal("RETURNS", rig.Settings.Current.Ai.Wiki.Areas.Single(a => a.Id == rig.Ready.Id).Name);
        Assert.Contains("이미 있습니다", rig.Vm.Notice);
        Assert.True(rig.Vm.HasNotice);

        rig.Vm.AskName = (_, _, _) => Task.FromResult<string?>(new string('x', 41));
        await rig.Vm.RenameAreaCommand.ExecuteAsync(null);
        Assert.Contains("40", rig.Vm.Notice);

        rig.Vm.AskName = (_, _, _) => Task.FromResult<string?>("   ");
        await rig.Vm.RenameAreaCommand.ExecuteAsync(null);
        Assert.Equal("이름을 적으세요.", rig.Vm.Notice);
        Assert.Equal("RETURNS", rig.Settings.Current.Ai.Wiki.Areas.Single(a => a.Id == rig.Ready.Id).Name);
    }

    [Fact]
    public async Task Change_home_rejects_a_folder_without_a_ready_sql_wiki()
    {
        var rig = await MakeAsync();
        rig.Vm.SelectedArea = rig.Vm.Areas.Single(a => a.Id == rig.Gone.Id);
        var empty = Path.Combine(_root, "empty");
        Directory.CreateDirectory(empty);
        rig.Vm.PickHome = _ => Task.FromResult<string?>(empty);

        await rig.Vm.ChangeHomeCommand.ExecuteAsync(null);

        Assert.Equal("그 폴더에 SQL 위키가 없습니다", rig.Vm.Notice);
        Assert.Equal(rig.Gone.Home, rig.Settings.Current.Ai.Wiki.Areas.Single(a => a.Id == rig.Gone.Id).Home);
    }

    [Fact]
    public async Task Change_home_rejects_a_home_another_area_uses()
    {
        var rig = await MakeAsync();
        rig.Vm.SelectedArea = rig.Vm.Areas.Single(a => a.Id == rig.Gone.Id);
        rig.Vm.PickHome = _ => Task.FromResult<string?>(rig.Ready.Home);

        await rig.Vm.ChangeHomeCommand.ExecuteAsync(null);

        Assert.Equal("다른 업무가 이미 이 홈을 씁니다", rig.Vm.Notice);
        Assert.Equal(rig.Gone.Home, rig.Settings.Current.Ai.Wiki.Areas.Single(a => a.Id == rig.Gone.Id).Home);
    }

    [Fact]
    public async Task Change_home_rejects_a_home_a_plain_wiki_entry_uses()
    {
        var rig = await MakeAsync();
        var taken = NewHome("taken");
        var wiki = rig.Settings.Current.Ai.Wiki;
        await rig.Settings.UpdateAsync(s => s with { Ai = s.Ai with { Wiki = wiki with { Entries = [.. wiki.Entries, new AiWikiEntry(Guid.NewGuid(), "팀 위키", Path.Combine(taken, "SQL"), WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, null)] } } });
        rig.Vm.SelectedArea = rig.Vm.Areas.Single(a => a.Id == rig.Gone.Id);
        rig.Vm.PickHome = _ => Task.FromResult<string?>(taken);

        await rig.Vm.ChangeHomeCommand.ExecuteAsync(null);

        Assert.Equal("다른 업무가 이미 이 홈을 씁니다", rig.Vm.Notice);
        Assert.Equal(rig.Gone.Home, rig.Settings.Current.Ai.Wiki.Areas.Single(a => a.Id == rig.Gone.Id).Home);
    }

    [Fact]
    public async Task Change_home_accepts_a_picked_sql_folder_and_normalizes()
    {
        var rig = await MakeAsync();
        var moved = NewHome("moved2");
        rig.Vm.SelectedArea = rig.Vm.Areas.Single(a => a.Id == rig.Ready.Id);
        rig.Vm.PickHome = _ => Task.FromResult<string?>(Path.Combine(moved, "SQL") + Path.DirectorySeparatorChar);

        await rig.Vm.ChangeHomeCommand.ExecuteAsync(null);

        Assert.Equal(Path.GetFullPath(moved), rig.Settings.Current.Ai.Wiki.Areas.Single(a => a.Id == rig.Ready.Id).Home);
    }

    [Fact]
    public async Task Save_failure_is_shown_as_a_notice_not_thrown()
    {
        var rig = await MakeAsync();
        rig.Store.Throw = true;
        rig.Vm.SelectedArea = rig.Vm.Areas.Single(a => a.Id == rig.Ready.Id);
        rig.Vm.Confirm = _ => Task.FromResult(true);

        await rig.Vm.RemoveAreaCommand.ExecuteAsync(null);

        Assert.Contains("disk full", rig.Vm.Notice);
    }

    [Fact]
    public async Task Adding_a_reference_over_the_limit_says_so()
    {
        var rig = await MakeAsync();
        rig.Vm.AddReference = (_, _) => Task.FromResult<WikiReferenceAdded?>(new WikiReferenceAdded(new ReferenceWiki(Guid.NewGuid(), "x", _root), false));
        await rig.Vm.AddReferenceCommand.ExecuteAsync(null);
        Assert.Equal("참고 위키는 3개까지 켤 수 있습니다", rig.Vm.Notice);
    }

    [Fact]
    public void Rename_dialog_uses_its_own_title_and_limit()
    {
        var vm = new WikiNameDialogViewModel(new WikiRenameRequest(Guid.NewGuid(), "a", [], "업무 이름 바꾸기", 40));
        Assert.Equal("업무 이름 바꾸기", vm.Title);
        Assert.Equal(40, vm.MaxLength);
        vm.Name = new string('x', 41);
        Assert.True(vm.HasNameError);
        Assert.Equal("위키 이름 바꾸기", new WikiNameDialogViewModel(new WikiRenameRequest(Guid.NewGuid(), "a", [])).Title);
    }

    [Fact]
    public async Task Change_home_moves_the_wiki_entry_folder_and_clears_consent()
    {
        var rig = await MakeAsync();
        var moved = NewHome("moved");
        rig.Vm.SelectedArea = rig.Vm.Areas.Single(a => a.Id == rig.Ready.Id);
        rig.Vm.PickHome = _ => Task.FromResult<string?>(moved);

        await rig.Vm.ChangeHomeCommand.ExecuteAsync(null);

        var wiki = rig.Settings.Current.Ai.Wiki;
        Assert.Equal(moved, wiki.Areas.Single(a => a.Id == rig.Ready.Id).Home);
        var entry = wiki.Entries.Single();
        Assert.Equal(Path.Combine(moved, "SQL"), entry.Folder);
        Assert.Null(entry.ConsentHash);
        Assert.Equal("준비됨", rig.Vm.Areas.Single(a => a.Id == rig.Ready.Id).Status);
    }

    [Fact]
    public async Task Remove_area_asks_first_and_cleans_connection_cells()
    {
        var rig = await MakeAsync();
        rig.Vm.SelectedArea = rig.Vm.Areas.Single(a => a.Id == rig.Ready.Id);
        string? asked = null;
        rig.Vm.Confirm = m => { asked = m; return Task.FromResult(false); };

        await rig.Vm.RemoveAreaCommand.ExecuteAsync(null);
        Assert.Contains("파일은 지우지 않습니다", asked);
        Assert.Equal(3, rig.Settings.Current.Ai.Wiki.Areas.Count); // 거절이면 그대로

        rig.Vm.Confirm = _ => Task.FromResult(true);
        await rig.Vm.RemoveAreaCommand.ExecuteAsync(null);
        var wiki = rig.Settings.Current.Ai.Wiki;
        Assert.DoesNotContain(wiki.Areas, a => a.Id == rig.Ready.Id);
        Assert.Empty(wiki.Entries);
        Assert.Null(wiki.ExplicitAreaFor(Conn));
        Assert.Empty(wiki.AreasOnFor(Conn));
        Assert.Null(wiki.LastAreaId);
        Assert.True(Directory.Exists(rig.Ready.SqlFolder)); // 파일은 그대로
        Assert.DoesNotContain(rig.Vm.Areas, a => a.Id == rig.Ready.Id);
    }

    [Fact]
    public async Task Reference_rename_and_remove()
    {
        var rig = await MakeAsync();
        var reference = rig.Settings.Current.Ai.Wiki.References[0];
        rig.Vm.SelectedReference = rig.Vm.References[0];
        rig.Vm.AskName = (_, _, _) => Task.FromResult<string?>("Team");
        await rig.Vm.RenameReferenceCommand.ExecuteAsync(null);
        Assert.Equal("Team", rig.Settings.Current.Ai.Wiki.References.Single(r => r.Id == reference.Id).Name);

        rig.Vm.SelectedReference = rig.Vm.References.Single(r => r.Id == reference.Id);
        rig.Vm.Confirm = _ => Task.FromResult(false);
        await rig.Vm.RemoveReferenceCommand.ExecuteAsync(null);
        Assert.Equal(2, rig.Settings.Current.Ai.Wiki.References.Count);

        rig.Vm.Confirm = _ => Task.FromResult(true);
        await rig.Vm.RemoveReferenceCommand.ExecuteAsync(null);
        Assert.DoesNotContain(rig.Settings.Current.Ai.Wiki.References, r => r.Id == reference.Id);
        Assert.Single(rig.Vm.References);
    }

    [Fact]
    public async Task Open_folder_uses_the_injected_opener_and_reports_failure()
    {
        var rig = await MakeAsync();
        string? opened = null;
        rig.Vm.OpenFolder = p => { opened = p; return true; };
        rig.Vm.SelectedArea = rig.Vm.Areas.Single(a => a.Id == rig.Ready.Id);
        rig.Vm.OpenAreaFolderCommand.Execute(null);
        Assert.Equal(rig.Ready.Home, opened);

        rig.Vm.OpenFolder = _ => false;
        rig.Vm.OpenAreaFolderCommand.Execute(null);
        Assert.Equal("폴더를 열 수 없습니다.", rig.Vm.Notice);
    }

    [Fact]
    public async Task Buttons_need_a_selection_and_the_menu_has_a_manage_entry()
    {
        var rig = await MakeAsync();
        Assert.False(rig.Vm.RenameAreaCommand.CanExecute(null));
        rig.Vm.SelectedArea = rig.Vm.Areas[0];
        Assert.True(rig.Vm.RenameAreaCommand.CanExecute(null));

        var chat = new AiChatViewModel { SettingsProvider = () => rig.Settings.Current.Ai };
        var choice = chat.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.ManageAreas);
        Assert.Equal("업무 관리…", choice.Header);
        Assert.False(choice.IsEnabled); // 창을 잇지 않았다(「업무 추가…」 와 같이)

        chat.OpenWikiAreas = _ => Task.CompletedTask;
        Assert.True(chat.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.ManageAreas).IsEnabled);
    }

    [Fact]
    public Task Window_renders_headless_in_english() => HeadlessHost.Run(async () =>
    {
        var rig = await MakeAsync();
        LiteralTranslator.Install(new ShellText(language: "en"));
        await rig.Vm.Refresh();
        var window = new WikiAreasWindow { DataContext = rig.Vm };
        window.Show();
        await Task.Yield();
        HeadlessHost.Settle(window);

        foreach (var name in ControlNames)
        {
            Assert.NotNull(window.FindControl<Control>(name));
        }

        Assert.Equal(3, window.FindControl<ListBox>("AreaList")!.ItemCount);
        Assert.Equal("Manage Areas", window.Title);
        Assert.Equal("Add area…", window.FindControl<Button>("AddAreaButton")!.Content);
        Assert.Equal("Change home…", window.FindControl<Button>("ChangeHomeButton")!.Content);
        Assert.Equal("Ready", rig.Vm.Areas.Single(a => a.Id == rig.Ready.Id).Status);
        Assert.Equal("Default for this connection", rig.Vm.Areas.Single(a => a.Id == rig.Ready.Id).DefaultText);
        Assert.Equal("Manage Areas…", WikiText.L(WikiText.MenuManageAreas)); // 명령 제목(CommandTitles-en)과 같다
        Assert.Equal("Found", rig.Vm.References.First().Status);
        window.Close();
    });

    private string NewHome(string name)
    {
        var home = Path.Combine(_root, name);
        SqlWikiScaffold.Create(new SqlWikiSetup(name, home, WikiAgentKind.ClaudeCode, WikiMode.Skill, "oracle", ["m26"], null, 600, null), new DateOnly(2026, 12, 15));
        return home;
    }

    private sealed class ThrowingStore : Oranda.Core.Storage.ISettingsStore
    {
        private readonly InMemorySettingsStore _inner = new();

        public bool Throw { get; set; }

        public AppSettings Current { get => _inner.Current; set => _inner.Current = value; }

        public Task<Oranda.Core.Storage.StoredDocument<AppSettings>> LoadAsync(CancellationToken ct) => _inner.LoadAsync(ct);

        public Task SaveAsync(AppSettings settings, CancellationToken ct) => Throw ? Task.FromException(new IOException("disk full")) : _inner.SaveAsync(settings, ct);
    }

    private sealed record Rig(WikiAreasViewModel Vm, SettingsService Settings, SqlWikiArea Ready, SqlWikiArea Gone, SqlWikiArea Bare, ThrowingStore Store);

    private async Task<Rig> MakeAsync()
    {
        var ready = new SqlWikiArea(Guid.NewGuid(), "반품", NewHome("ready"));
        var gone = new SqlWikiArea(Guid.NewGuid(), "Ghost", Path.Combine(_root, "gone"));
        var bareHome = Path.Combine(_root, "bare");
        Directory.CreateDirectory(bareHome);
        var bare = new SqlWikiArea(Guid.NewGuid(), "ghost2", bareHome);
        var present = Path.Combine(_root, "team");
        Directory.CreateDirectory(present);
        var wiki = new AiWikiSettings().WithArea(ready).WithArea(gone).WithArea(bare)
            .WithAreaFor(Conn, ready.Id).WithAreaOn(Conn, ready.Id, true)
            .WithReference(new ReferenceWiki(Guid.NewGuid(), "팀", present))
            .WithReference(new ReferenceWiki(Guid.NewGuid(), "옛", Path.Combine(_root, "old")));
        wiki = wiki with { Entries = [new AiWikiEntry(Guid.NewGuid(), "반품 · SQL", ready.SqlFolder, WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, "hash")] };
        wiki = wiki with { LastAreaId = ready.Id };
        var store = new ThrowingStore { Current = new AppSettings { Ai = new AiSettings { Wiki = wiki } } };
        var settings = new SettingsService(store);
        await settings.LoadAsync();
        var vm = new WikiAreasViewModel(settings) { ConnectionId = () => Conn };
        await vm.Refresh(); // 폴더 살피기(백그라운드)까지
        return new Rig(vm, settings, ready, gone, bare, store);
    }

    [Fact]
    public async Task Short_labels_use_prefixed_english_keys_that_do_not_leak_to_other_screens()
    {
        Assert.Empty(WikiAreasLabels.Keys.Where(k => !LiteralTranslator.Table.ContainsKey(k)));
        Assert.Empty(Oranda.App.Features.Ai.Wiki.Library.LibraryLabels.Keys.Where(k => !LiteralTranslator.Table.ContainsKey(k)));
        foreach (var bare in new[] { "있음", "개인", "올림", "개념", "준비됨", "질문", "등록일" })
        {
            Assert.False(LiteralTranslator.Table.ContainsKey(bare), bare); // 전역 번역기가 다른 화면(예: 시점 비교 그리드 「있음」)을 바꾸지 않게
        }

        var rig = await MakeAsync();
        Assert.Equal("있음", rig.Vm.References.First().Status);
        Assert.Equal("준비됨", rig.Vm.Areas.Single(a => a.Id == rig.Ready.Id).Status);
    }

    [Fact]
    public Task Refresh_shows_names_at_once_and_folder_states_after_the_background_probe() => HeadlessHost.Run(async () =>
    {
        // 화면 스레드에서 돈다(앱과 같이): 살피기 결과는 화면 스레드로 돌아와 그린다
        var rig = await MakeAsync();
        await rig.Settings.UpdateAsync(s => s with { Ai = s.Ai with { Wiki = s.Ai.Wiki.WithAreaChanged(rig.Ready with { Name = "반품 2" }) } }, default);

        var refresh = rig.Vm.Refresh();

        Assert.Equal("반품 2", rig.Vm.Areas.Single(a => a.Id == rig.Ready.Id).Name); // 이름은 바로
        await refresh;
        Assert.Equal("준비됨", rig.Vm.Areas.Single(a => a.Id == rig.Ready.Id).Status);
        Assert.Same(refresh, rig.Vm.RefreshTask);
    });
}
