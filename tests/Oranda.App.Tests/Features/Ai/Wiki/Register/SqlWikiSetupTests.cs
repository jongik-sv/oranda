using Avalonia.Controls;
using Avalonia.LogicalTree;
using Oranda.App.Features.Ai.Wiki;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Settings;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Wiki.Register;

/// <summary>SQL 위키 준비 창(⓪-1 준비 · ⓪-2 설정)과 업무 준비 흐름. 실제 git 은 부르지 않는다(가짜), 폴더는 임시 폴더.</summary>
public sealed class SqlWikiSetupTests : IDisposable
{
    private static readonly Guid Conn = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private static readonly string[] ControlNames = ["AreaNameBox", "HomeBox", "BrowseButton", "NextButton", "RulesBox", "ConnectRadio", "CreateRadio", "FinishButton"];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "oranda-setup-" + Guid.NewGuid().ToString("N"));

    public SqlWikiSetupTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private sealed class FakeGit : ILocalGit
    {
        public List<string> Inits { get; } = [];

        public bool InitOk { get; set; } = true;

        public Task<GitOutcome> InitAsync(string folder, CancellationToken ct)
        {
            Inits.Add(folder);
            return Task.FromResult(new GitOutcome(InitOk, InitOk ? "" : "git 없음"));
        }

        public Task<GitOutcome> CommitAllAsync(string folder, string message, string author, CancellationToken ct) => Task.FromResult(new GitOutcome(true, ""));

        public Task<GitOutcome> ResetHardAsync(string folder, CancellationToken ct) => Task.FromResult(new GitOutcome(true, ""));

        public Task<bool> IsRepositoryAsync(string folder) => Task.FromResult(true);

        public Task<GitOutcome> RestoreAsync(string folder, string relativePath, CancellationToken ct) => Task.FromResult(new GitOutcome(true, ""));

        public Task<string?> UserNameAsync(CancellationToken ct) => Task.FromResult<string?>("tester");
    }

    /// <summary>폴더 고르기만 쓰는 가짜 위키 창. 확인 창이 뜨면 센다(만든 위키는 다시 묻지 않아야 한다).</summary>
    private sealed class FakeWikiDialogs : IWikiDialogs
    {
        public string? Folder { get; set; }

        public int Confirms { get; private set; }

        public string? PickedTitle { get; private set; }

        public Task<string?> PickFolderAsync(CancellationToken ct, string? title = null)
        {
            PickedTitle = title;
            return Task.FromResult(Folder);
        }

        public Task<WikiMethodChoice?> ChooseMethodAsync(WikiMethodRequest request, CancellationToken ct) => Task.FromResult<WikiMethodChoice?>(null);

        public Task<bool> ConfirmAsync(WikiConsentRequest request, CancellationToken ct)
        {
            Confirms++;
            return Task.FromResult(false);
        }

        public Task<string?> RenameAsync(WikiRenameRequest request, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<int?> ChooseTimeoutAsync(int currentSeconds, CancellationToken ct) => Task.FromResult<int?>(null);
    }

    /// <summary>진짜 창 모델을 만들어 <see cref="Drive"/> 로 조작한 뒤 그 결과를 돌려주는 가짜 준비 창.</summary>
    private sealed class FakeRegisterDialogs(Func<SqlWikiSetupRequest, SqlWikiSetupViewModel> make) : IWikiRegisterDialogs
    {
        public List<SqlWikiSetupRequest> Requests { get; } = [];

        public Func<SqlWikiSetupViewModel, Task> Drive { get; set; } = _ => Task.CompletedTask;

        public async Task<SqlWikiSetupResult?> SetupAsync(SqlWikiSetupRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            var vm = make(request);
            await Drive(vm);
            return vm.Result;
        }

        public Task<WikiRegisterResult?> RegisterAsync(WikiRegisterViewModel model, CancellationToken ct) => Task.FromResult<WikiRegisterResult?>(null);

        public bool IsOpen(Oranda.App.Features.SqlEditor.SqlEditorViewModel tab) => false;

        public void Message(string text, bool failure)
        {
        }

        public void Notify(Oranda.App.Features.SqlEditor.SqlEditorViewModel tab, string text, bool failure)
        {
        }

        public Task<IReadOnlyList<string>> PickSqlFilesAsync(Avalonia.Controls.TopLevel? owner, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);

        public IReadOnlyList<WikiAutoRegisterTab> OpenSqlTabs() => [];
    }

    private sealed record Rig(SettingsService Settings, FakeGit Git, FakeWikiDialogs Folders, FakeRegisterDialogs Dialogs, WikiRegisterFlow Flow)
    {
        public AiWikiSettings Wiki => Settings.Current.Ai.Wiki;

        public SqlWikiSetupViewModel NewVm(SqlWikiSetupRequest? request = null) =>
            new(request ?? new SqlWikiSetupRequest(Conn, "DEV", "oracle"), Wiki, Folders, Git);
    }

    private static Rig Make(AiWikiSettings? wiki = null)
    {
        var store = new InMemorySettingsStore { Current = new AppSettings { Ai = new AiSettings { Wiki = wiki ?? new AiWikiSettings() } } };
        var settings = new SettingsService(store);
        settings.LoadAsync().GetAwaiter().GetResult();
        var git = new FakeGit();
        var folders = new FakeWikiDialogs();
        FakeRegisterDialogs? dialogs = null;
        dialogs = new FakeRegisterDialogs(request => new SqlWikiSetupViewModel(request, settings.Current.Ai.Wiki, folders, git));
        var flow = new WikiRegisterFlow(settings, dialogs, new WikiFolderScanner());
        return new Rig(settings, git, folders, dialogs, flow);
    }

    private static int CountFiles(string folder) => Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Count() : 0;

    private string ReadyHome(string name)
    {
        var home = Path.Combine(_root, name);
        var sql = Path.Combine(home, SqlWikiLayout.FolderName);
        Directory.CreateDirectory(Path.Combine(sql, SqlWikiLayout.QueriesFolder));
        File.WriteAllText(Path.Combine(sql, SqlWikiLayout.ConfigFile),
            SqlWikiConfig.Write(new SqlWikiConfig(1, "karpathy", name, ["common"], "oracle", null, AiWikiSettings.DefaultTimeoutSeconds)));
        return home;
    }

    [Fact]
    public async Task Setup_folder_picker_uses_home_title()
    {
        var rig = Make();
        rig.Folders.Folder = Path.Combine(_root, "pick");
        var vm = rig.NewVm();

        await vm.BrowseHomeCommand.ExecuteAsync(null);

        Assert.Equal("업무 홈 고르기…", rig.Folders.PickedTitle);
        Assert.Equal("Choose area home…", Oranda.App.Features.Localization.LiteralTranslator.Table["업무 홈 고르기…"]);
    }

    [Fact]
    public void Register_window_module_label_is_singular_in_english()
    {
        var table = Oranda.App.Features.Localization.LiteralTranslator.Table;
        Assert.Equal("Module", table["모듈"]);
        Assert.Equal("Modules", table["모듈 목록"]);
        Assert.Equal("Make default for this connection", table["이 접속의 기본 업무로"]);

        var setup = File.ReadAllText(Path.Combine(FindRoot(), "src/Oranda.App/Features/Ai/Wiki/Register/SqlWikiSetupDialog.axaml"));
        Assert.Contains("Text=\"모듈 목록\"", setup, StringComparison.Ordinal);
        var window = File.ReadAllText(Path.Combine(FindRoot(), "src/Oranda.App/Features/Ai/Wiki/Register/WikiRegisterWindow.axaml"));
        Assert.Contains("Text=\"모듈\"", window, StringComparison.Ordinal);
        Assert.Contains("이 접속의 기본 업무로", window, StringComparison.Ordinal);
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Oranda.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    [Fact]
    public void Home_follows_area_name_until_edited()
    {
        var vm = Make().NewVm();
        vm.AreaName = "원자재";
        Assert.EndsWith(Path.Combine("wiki", "원자재"), vm.Home, StringComparison.Ordinal);

        vm.AreaName = "원자재2";
        Assert.EndsWith(Path.Combine("wiki", "원자재2"), vm.Home, StringComparison.Ordinal);

        var picked = Path.Combine(_root, "elsewhere");
        vm.Home = picked;
        vm.AreaName = "부자재";
        Assert.Equal(picked, vm.Home);
    }

    [Fact]
    public void Next_disabled_for_duplicate_area_name()
    {
        var area = new SqlWikiArea(Guid.NewGuid(), "원자재", Path.Combine(_root, "mat"));
        var vm = Make(new AiWikiSettings().WithArea(area)).NewVm();
        vm.Mode = SqlWikiSetupMode.Create;
        vm.AreaName = "원자재 ";
        Assert.False(vm.CanNext);
        Assert.False(vm.NextCommand.CanExecute(null));
        Assert.False(string.IsNullOrEmpty(vm.Error));

        vm.AreaName = "부자재";
        vm.Home = Path.Combine(_root, "sub");
        Assert.True(vm.CanNext);
        Assert.True(string.IsNullOrEmpty(vm.Error));
    }

    [Fact]
    public void Create_on_a_home_that_already_has_a_wiki_is_blocked()
    {
        var home = ReadyHome("mat");
        var vm = Make().NewVm();
        vm.Mode = SqlWikiSetupMode.Create;
        vm.AreaName = "원자재";
        vm.Home = home;
        Assert.False(vm.CanNext);
        Assert.Contains("이미 SQL 위키가 있습니다", vm.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_scaffolds_registers_area_and_wiki_entry()
    {
        var rig = Make();
        var home = Path.Combine(_root, "mat");
        rig.Dialogs.Drive = async vm =>
        {
            vm.Mode = SqlWikiSetupMode.Create;
            vm.AreaName = "원자재";
            vm.Home = home;
            Assert.True(vm.CanNext);
            await vm.NextCommand.ExecuteAsync(null);
            Assert.Equal(2, vm.Page);
            Assert.Equal(WikiMode.Skill, vm.QuestionMode);
            Assert.Equal("oracle", vm.Db);
            Assert.Equal(AiWikiSettings.DefaultTimeoutSeconds, vm.TimeoutSeconds);
            vm.ModulesText = "stock, inbound";
            vm.Rules = "- 사업장 코드는 항상 조건에 넣는다.";
            await vm.FinishCommand.ExecuteAsync(null);
        };

        var area = await rig.Flow.EnsureAreaAsync(Conn, "DEV", "oracle", CancellationToken.None);

        Assert.NotNull(area);
        var sql = Path.Combine(home, SqlWikiLayout.FolderName);
        Assert.True(File.Exists(Path.Combine(sql, SqlWikiLayout.ConfigFile)));
        var config = SqlWikiConfig.Read(File.ReadAllText(Path.Combine(sql, SqlWikiLayout.ConfigFile)))!;
        Assert.Equal(["stock", "inbound"], config.Modules);
        Assert.Contains("사업장 코드는 항상 조건에 넣는다", File.ReadAllText(Path.Combine(sql, "CLAUDE.md")), StringComparison.Ordinal);

        var wiki = rig.Wiki;
        Assert.Single(wiki.Areas);
        Assert.Equal(area, wiki.Areas[0]);
        Assert.Equal("원자재", area!.Name);
        Assert.Equal(area.Id, wiki.AreaByConnection[Conn]);
        var entry = Assert.Single(wiki.Entries, e => e.Name == "원자재 · SQL");
        Assert.Equal("sql", entry.SkillName);
        Assert.Equal(WikiMode.Skill, entry.Mode);
        Assert.False(string.IsNullOrEmpty(entry.ConsentHash));
        Assert.Single(rig.Git.Inits);

        // 만든 사람이 사용자이므로 첫 질문에서 다시 묻지 않는다(지문이 보내기 전 확인과 같다).
        var attach = new WikiAttachFlow(new WikiFolderScanner(), rig.Settings, rig.Folders);
        Assert.True(await attach.EnsureConsentAsync(entry, CancellationToken.None));
        Assert.Equal(0, rig.Folders.Confirms);
    }

    [Fact]
    public async Task Create_with_index_mode_registers_an_index_entry()
    {
        var rig = Make();
        var home = Path.Combine(_root, "mat");
        rig.Dialogs.Drive = async vm =>
        {
            vm.AreaName = "원자재";
            vm.Home = home;
            await vm.NextCommand.ExecuteAsync(null);
            vm.QuestionMode = WikiMode.Index;
            await vm.FinishCommand.ExecuteAsync(null);
        };

        await rig.Flow.EnsureAreaAsync(Conn, "DEV", "oracle", CancellationToken.None);

        var entry = Assert.Single(rig.Wiki.Entries);
        Assert.Equal(WikiMode.Index, entry.Mode);
        Assert.Null(entry.SkillName);
        Assert.Null(entry.IndexPath);
        var attach = new WikiAttachFlow(new WikiFolderScanner(), rig.Settings, rig.Folders);
        Assert.True(await attach.EnsureConsentAsync(entry, CancellationToken.None));
        Assert.Equal(0, rig.Folders.Confirms);
    }

    [Fact]
    public async Task Git_failure_is_shown_in_the_window_and_does_not_block_finishing()
    {
        var rig = Make();
        rig.Git.InitOk = false;
        var vm = rig.NewVm();
        SqlWikiSetupResult? closed = null;
        var closes = 0;
        vm.CloseRequested += (_, r) => { closes++; closed = r; };
        vm.AreaName = "원자재";
        vm.Home = Path.Combine(_root, "mat");
        await vm.NextCommand.ExecuteAsync(null);
        await vm.FinishCommand.ExecuteAsync(null);

        Assert.Equal(0, closes); // 경고를 보이려고 창은 열려 있다
        Assert.Contains("git 없음", vm.Warning, StringComparison.Ordinal);
        Assert.NotNull(vm.Result);

        await vm.FinishCommand.ExecuteAsync(null);
        Assert.Equal(1, closes);
        Assert.Same(vm.Result, closed);
        Assert.Single(rig.Git.Inits);
    }

    [Fact]
    public async Task Connect_ready_wiki_skips_page_two()
    {
        var rig = Make();
        var home = ReadyHome("mat");
        var before = CountFiles(home);
        rig.Folders.Folder = Path.Combine(home, SqlWikiLayout.FolderName); // SQL 폴더 자체를 골라도 된다
        var vm = rig.NewVm();
        vm.Mode = SqlWikiSetupMode.Connect;
        await vm.BrowseConnectCommand.ExecuteAsync(null);

        Assert.Equal(home, vm.ConnectFolder);
        Assert.True(vm.CanNext);
        await vm.NextCommand.ExecuteAsync(null);

        Assert.NotNull(vm.Result);
        Assert.Equal(1, vm.Page);
        Assert.Equal(home, vm.Result!.Area.Home);
        Assert.Equal("mat", vm.Result.Area.Name); // oranda-wiki.json 의 area
        Assert.Empty(vm.Result.Created);
        Assert.Equal(before, CountFiles(home));
        Assert.Empty(rig.Git.Inits); // 있는 위키를 그대로 연결하면 git 도 건드리지 않는다
    }

    [Fact]
    public async Task Connect_partial_wiki_creates_missing_only()
    {
        var rig = Make();
        var home = Path.Combine(_root, "mat");
        var sql = Path.Combine(home, SqlWikiLayout.FolderName);
        Directory.CreateDirectory(sql);
        const string Mine = "# 내 규칙\n손으로 쓴 글\n";
        File.WriteAllText(Path.Combine(sql, "CLAUDE.md"), Mine);
        rig.Folders.Folder = home;
        rig.Dialogs.Drive = async vm =>
        {
            vm.Mode = SqlWikiSetupMode.Connect;
            await vm.BrowseConnectCommand.ExecuteAsync(null);
            await vm.NextCommand.ExecuteAsync(null);
            Assert.Equal(2, vm.Page);
            await vm.FinishCommand.ExecuteAsync(null);
        };

        var area = await rig.Flow.EnsureAreaAsync(Conn, "DEV", "tibero", CancellationToken.None);

        Assert.NotNull(area);
        Assert.Equal(Mine, File.ReadAllText(Path.Combine(sql, "CLAUDE.md")));
        Assert.True(File.Exists(Path.Combine(sql, SqlWikiLayout.ConfigFile)));
        Assert.Equal("tibero", SqlWikiConfig.Read(File.ReadAllText(Path.Combine(sql, SqlWikiLayout.ConfigFile)))!.Db);
        Assert.Equal(SqlWikiHomeState.Ready, SqlWikiLayout.Probe(home));
        Assert.Empty(rig.Git.Inits); // 연결한 폴더에는 git 을 저절로 만들지 않는다(다른 저장소 안일 수 있다)
    }

    [Fact]
    public async Task Connect_partial_wiki_in_index_mode_is_not_pre_consented()
    {
        var rig = Make();
        var home = Path.Combine(_root, "mat");
        var sql = Path.Combine(home, SqlWikiLayout.FolderName);
        Directory.CreateDirectory(sql);
        File.WriteAllText(Path.Combine(sql, "CLAUDE.md"), "# 내 규칙\n");
        rig.Folders.Folder = home;
        rig.Dialogs.Drive = async vm =>
        {
            vm.Mode = SqlWikiSetupMode.Connect;
            await vm.BrowseConnectCommand.ExecuteAsync(null);
            await vm.NextCommand.ExecuteAsync(null);
            vm.QuestionMode = WikiMode.Index;
            await vm.FinishCommand.ExecuteAsync(null);
            Assert.False(vm.Result!.Consented);
        };

        await rig.Flow.EnsureAreaAsync(Conn, "DEV", "oracle", CancellationToken.None);

        var entry = Assert.Single(rig.Wiki.Entries);
        Assert.Equal(WikiMode.Index, entry.Mode);
        Assert.Null(entry.ConsentHash);
        var attach = new WikiAttachFlow(new WikiFolderScanner(), rig.Settings, rig.Folders);
        Assert.False(await attach.EnsureConsentAsync(entry, CancellationToken.None)); // 가짜 확인 창이 거절한다
        Assert.Equal(1, rig.Folders.Confirms);
    }

    [Fact]
    public async Task EnsureArea_returns_existing_ready_area_without_dialog()
    {
        var home = ReadyHome("mat");
        var area = new SqlWikiArea(Guid.NewGuid(), "원자재", home);
        var rig = Make(new AiWikiSettings().WithArea(area).WithAreaFor(Conn, area.Id));

        var got = await rig.Flow.EnsureAreaAsync(Conn, "DEV", "oracle", CancellationToken.None);

        Assert.Equal(area, got);
        Assert.Empty(rig.Dialogs.Requests);
    }

    [Fact]
    public async Task EnsureArea_missing_home_opens_setup()
    {
        var area = new SqlWikiArea(Guid.NewGuid(), "원자재", Path.Combine(_root, "gone"));
        var rig = Make(new AiWikiSettings().WithArea(area).WithAreaFor(Conn, area.Id));

        var got = await rig.Flow.EnsureAreaAsync(Conn, "DEV", "tibero", CancellationToken.None);

        Assert.Null(got); // 창에서 아무것도 하지 않고 닫았다
        var request = Assert.Single(rig.Dialogs.Requests);
        Assert.Equal(new SqlWikiSetupRequest(Conn, "DEV", "tibero"), request);
    }

    [Fact]
    public Task Dialog_renders_headless() => HeadlessHost.Run(async () =>
    {
        var vm = Make().NewVm();
        var dialog = new SqlWikiSetupDialog { DataContext = vm };
        dialog.Show();
        await Task.Yield();
        HeadlessHost.Settle(dialog);

        foreach (var name in ControlNames)
        {
            Assert.NotNull(dialog.FindControl<Control>(name));
        }

        Assert.Equal("Claude Code", dialog.FindControl<TextBlock>("AgentText")!.Text); // 실행 AI 는 고르지 않는다
        Assert.Empty(dialog.GetLogicalDescendants().OfType<RadioButton>().Where(r => Equals(r.Content, "Codex")));
        Assert.True(dialog.FindControl<Control>("NextButton")!.IsVisible);
        Assert.False(dialog.FindControl<Control>("RulesBox")!.IsEffectivelyVisible);

        vm.AreaName = "원자재";
        vm.Home = Path.Combine(_root, "mat");
        await vm.NextCommand.ExecuteAsync(null);
        HeadlessHost.Settle(dialog);
        Assert.True(dialog.FindControl<Control>("RulesBox")!.IsEffectivelyVisible);
        Assert.False(dialog.FindControl<Control>("NextButton")!.IsEffectivelyVisible);
        dialog.Close();
    });
}
