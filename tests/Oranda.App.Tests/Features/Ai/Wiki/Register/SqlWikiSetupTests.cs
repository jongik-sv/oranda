using Avalonia.Controls;
using Avalonia.LogicalTree;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Ai.Wiki;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Settings;
using Oranda.Language.Ai.Wiki.Register;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Wiki.Register;

/// <summary>SQL 위키 준비 창(⓪-1 준비 · ⓪-2 설정)과 업무 준비 흐름. 실제 git 은 부르지 않는다(가짜), 폴더는 임시 폴더.</summary>
public sealed class SqlWikiSetupTests : IDisposable
{
    private static readonly Guid Conn = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private static readonly string[] ControlNames = ["AreaNameBox", "HomeBox", "BrowseButton", "NextButton", "RulesBox", "ConnectRadio", "CreateRadio", "FinishButton", "SourceBox", "BrowseSourceButton", "FillFromMainButton"];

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

        public List<(string Text, bool Failure)> Messages { get; } = [];

        public void Message(string text, bool failure) => Messages.Add((text, failure));

        public void Notify(Oranda.App.Features.SqlEditor.SqlEditorViewModel tab, string text, bool failure)
        {
        }

        public Task<string?> PickSqlFolderAsync(TopLevel? owner, CancellationToken ct) => Task.FromResult<string?>(null);

        /// <summary>폴더로 만든 뒤 연 자동 등록 창(업무, 접속, 폴더).</summary>
        public List<(SqlWikiArea Area, Guid? ConnectionId, string? Folder)> Imports { get; } = [];

        public void OpenAutoRegister(SqlWikiArea area, Guid? connectionId, string? folder) => Imports.Add((area, connectionId, folder));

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
        Assert.Equal(new SqlWikiSetupRequest(Conn, "DEV", "tibero"), request with { FillFromMain = null, FillBlocked = null });
        Assert.NotNull(request.FillFromMain);
    }

    // ---- 원본 SQL 폴더(설계 2026-12-16) ----

    private string SourceFolder(string name = "제품 SQL")
    {
        var folder = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.Combine(folder, "입고 현황"));
        Directory.CreateDirectory(Path.Combine(folder, "반품"));
        File.WriteAllText(Path.Combine(folder, "top.sql"), "SELECT 1 FROM DUAL");
        File.WriteAllText(Path.Combine(folder, "입고 현황", "a.sql"), "SELECT 2 FROM DUAL");
        File.WriteAllText(Path.Combine(folder, "반품", "b.md"), "```sql\nSELECT 3 FROM DUAL\n```");
        return folder;
    }

    [Fact]
    public async Task Source_folder_fills_the_name_and_modules_and_is_returned_untouched()
    {
        var rig = Make();
        var source = SourceFolder();
        var before = Directory.EnumerateFileSystemEntries(source, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();
        rig.Folders.Folder = source;
        var vm = rig.NewVm();

        await vm.BrowseSourceCommand.ExecuteAsync(null);

        Assert.Equal("SQL 파일이 있는 폴더", rig.Folders.PickedTitle);
        Assert.Equal(source, vm.SourceFolder);
        Assert.Contains("SQL 파일 3개를 찾았습니다", vm.SourceStatus, StringComparison.Ordinal);
        Assert.Equal("제품", vm.AreaName); // 폴더 이름 「제품 SQL」 의 끝 SQL 은 뗀다
        Assert.Equal("반품, 입고-현황", vm.ModulesText);
        vm.Home = Path.Combine(_root, "wiki");
        Assert.True(vm.CanNext);
        await vm.NextCommand.ExecuteAsync(null);
        await vm.FinishCommand.ExecuteAsync(null);

        Assert.Equal(source, vm.Result!.SourceFolder);
        Assert.Equal(before, Directory.EnumerateFileSystemEntries(source, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)); // 원본은 그대로
        Assert.True(File.Exists(Path.Combine(_root, "wiki", "SQL", "oranda-wiki.json")));
    }

    [Fact]
    public async Task Source_folder_keeps_what_the_user_typed_and_can_be_cleared()
    {
        var rig = Make();
        rig.Folders.Folder = SourceFolder();
        var vm = rig.NewVm();
        vm.AreaName = "내 업무";
        vm.ModulesText = "stock";

        await vm.BrowseSourceCommand.ExecuteAsync(null);
        Assert.Equal("내 업무", vm.AreaName);
        Assert.Equal("stock", vm.ModulesText);

        vm.ClearSourceCommand.Execute(null);
        Assert.Null(vm.SourceFolder);
        Assert.False(vm.HasSourceStatus);
        vm.Home = Path.Combine(_root, "wiki");
        await vm.NextCommand.ExecuteAsync(null);
        await vm.FinishCommand.ExecuteAsync(null);
        Assert.Null(vm.Result!.SourceFolder);
    }

    [Fact]
    public async Task Source_folder_name_that_is_taken_gets_a_number()
    {
        var rig = Make(new AiWikiSettings().WithArea(new SqlWikiArea(Guid.NewGuid(), "제품", Path.Combine(_root, "x"))));
        var vm = rig.NewVm();
        await vm.UseSourceAsync(SourceFolder());
        Assert.Equal("제품 2", vm.AreaName);
        Assert.True(vm.CanNext);
    }

    [Theory]
    [InlineData("원자재/SQL", "원자재")]
    [InlineData("MySQL", "MySQL")]
    [InlineData("재고_sql", "재고")]
    public async Task Area_name_comes_from_the_folder_name(string relative, string expected)
    {
        var folder = Path.Combine(_root, relative);
        Directory.CreateDirectory(folder);
        var vm = Make().NewVm();
        await vm.UseSourceAsync(folder);
        Assert.Equal(expected, vm.AreaName);
    }

    [Theory]
    [InlineData("wiki/영업", "영업")] // 기본 업무 홈과 같은 폴더
    [InlineData("wiki/영업/SQL", "영업")] // 기본 업무 홈의 SQL 폴더
    public async Task Default_home_moves_away_from_the_source_folder(string relative, string name)
    {
        var source = SourceFolder(relative);
        var vm = new SqlWikiSetupViewModel(new SqlWikiSetupRequest(Conn, "DEV", "oracle"), new AiWikiSettings(), new FakeWikiDialogs(), new FakeGit(), userProfile: _root);

        await vm.UseSourceAsync(source);

        Assert.Equal(name, vm.AreaName);
        Assert.Equal(Path.Combine(_root, "wiki", name + " 2"), vm.Home);
        Assert.True(vm.CanNext, vm.Error);
        await vm.NextCommand.ExecuteAsync(null);
        await vm.FinishCommand.ExecuteAsync(null);
        Assert.NotNull(vm.Result);
        Assert.Equal(3, CountFiles(source)); // 원본에는 아무것도 생기지 않는다

        vm.ClearSourceCommand.Execute(null);
        Assert.Equal(Path.Combine(_root, "wiki", name), vm.Home);
    }

    [Fact]
    public async Task Home_that_would_write_into_the_source_folder_is_refused()
    {
        var vm = Make().NewVm();
        var source = SourceFolder();
        await vm.UseSourceAsync(source);

        vm.Home = source;
        Assert.False(vm.CanNext);
        Assert.StartsWith("SQL 파일 폴더와 새 위키 폴더가 겹칩니다", vm.Error, StringComparison.Ordinal);
        vm.Home = Path.Combine(source, "위키");
        Assert.False(vm.CanNext);
        vm.Home = _root; // 원본은 홈 안이지만 SQL 폴더 밖이다
        Assert.True(vm.CanNext, vm.Error);
    }

    [Fact]
    public async Task Source_folder_cannot_be_chosen_for_a_connection_with_ai_off()
    {
        var rig = Make();
        var source = SourceFolder();
        rig.Folders.Folder = source;
        var vm = rig.NewVm(new SqlWikiSetupRequest(Conn, "DEV", "oracle") { SourceBlocked = "AI 허용이 꺼진 접속의 쿼리는 위키에 등록할 수 없습니다" });

        Assert.False(vm.BrowseSourceCommand.CanExecute(null));
        Assert.Equal("AI 허용이 꺼진 접속의 쿼리는 위키에 등록할 수 없습니다", vm.SourceStatus);
        foreach (var picked in new[] { source, SourceFolder("영업/SQL") }) // SQL 폴더에 .sql 만 있으면 「빠진 설정 만들기」 로 원본에 쓰게 된다
        {
            rig.Folders.Folder = picked;
            await vm.BrowseConnectCommand.ExecuteAsync(null);
            Assert.Null(vm.SourceFolder);
            Assert.Null(vm.ConnectFolder);
            Assert.Equal(vm.SourceStatus, vm.ConnectStatus);
            Assert.False(vm.CanNext);
            Assert.Equal(3, CountFiles(picked));
        }
    }

    [Fact]
    public async Task Folder_without_sql_says_so_and_is_not_returned()
    {
        var rig = Make();
        var empty = Path.Combine(_root, "빈폴더");
        Directory.CreateDirectory(empty);
        var vm = rig.NewVm();
        await vm.UseSourceAsync(empty);
        Assert.StartsWith("이 폴더에서 SQL 파일을 찾지 못했습니다", vm.SourceStatus, StringComparison.Ordinal);
        vm.Home = Path.Combine(_root, "wiki");
        await vm.NextCommand.ExecuteAsync(null);
        await vm.FinishCommand.ExecuteAsync(null);
        Assert.Null(vm.Result!.SourceFolder);
    }

    [Theory]
    [InlineData("자료")]
    [InlineData("SQL")] // 이름이 SQL 이어도 위키의 표지가 없으면 원본이다
    public async Task Connecting_a_plain_sql_folder_switches_to_create(string name)
    {
        var rig = Make();
        var source = SourceFolder(name);
        rig.Folders.Folder = source;
        var vm = rig.NewVm();

        await vm.BrowseConnectCommand.ExecuteAsync(null);

        Assert.Equal(SqlWikiSetupMode.Create, vm.Mode);
        Assert.Equal(source, vm.SourceFolder);
        Assert.StartsWith("고른 폴더는 위키가 아니라 SQL 파일 폴더라서", vm.SourceStatus, StringComparison.Ordinal);
        Assert.Null(vm.ConnectFolder);
        Assert.Equal(3, CountFiles(source));
    }

    [Fact]
    public async Task Connecting_a_wiki_that_lost_its_config_still_offers_the_missing_files()
    {
        var rig = Make();
        var home = Path.Combine(_root, "업무");
        Directory.CreateDirectory(Path.Combine(home, "SQL", "old"));
        File.WriteAllText(Path.Combine(home, "SQL", "CLAUDE.md"), "# 규칙");
        File.WriteAllText(Path.Combine(home, "SQL", "old", "a.sql"), "SELECT 1 FROM DUAL");
        rig.Folders.Folder = home;
        var vm = rig.NewVm();

        await vm.BrowseConnectCommand.ExecuteAsync(null);

        Assert.Equal(SqlWikiSetupMode.Connect, vm.Mode);
        Assert.Equal(home, vm.ConnectFolder);
        Assert.Null(vm.SourceFolder);
    }

    [Fact]
    public async Task Making_a_wiki_from_a_folder_saves_the_area_and_opens_auto_register()
    {
        var rig = Make();
        var source = SourceFolder();
        rig.Dialogs.Drive = async vm =>
        {
            await vm.SourceReady;
            Assert.Equal(SqlWikiSetupMode.Create, vm.Mode);
            vm.Home = Path.Combine(_root, "wiki");
            await vm.NextCommand.ExecuteAsync(null);
            await vm.FinishCommand.ExecuteAsync(null);
        };

        var area = await rig.Flow.AddAreaAsync(Conn, source, CancellationToken.None);

        Assert.Equal("제품", area!.Name);
        Assert.Equal(source, Assert.Single(rig.Dialogs.Requests).SourceFolder);
        Assert.Equal((area, Conn, source), Assert.Single(rig.Dialogs.Imports));
        Assert.Contains(rig.Wiki.Areas, a => a.Id == area.Id);

        rig.Dialogs.Drive = _ => Task.CompletedTask;
        Assert.Null(await rig.Flow.AddAreaAsync(Conn, source, CancellationToken.None)); // 취소하면 열지 않는다
        Assert.Single(rig.Dialogs.Imports);
    }

    [Fact]
    public async Task Making_a_wiki_without_a_folder_still_goes_on_to_auto_register()
    {
        // 단추가 「만들고 등록 계속」 이다: 폴더를 고르지 않았어도 다음 창이 떠야 한다(아무것도 안 보이면 만들어졌는지도 모른다).
        var rig = Make();
        rig.Dialogs.Drive = async vm =>
        {
            vm.AreaName = "제품";
            vm.Home = Path.Combine(_root, "wiki");
            await vm.NextCommand.ExecuteAsync(null);
            Assert.Equal("만들고 등록 계속", vm.FinishText);
            await vm.FinishCommand.ExecuteAsync(null);
        };

        var area = await rig.Flow.AddAreaAsync(Conn, CancellationToken.None);

        Assert.Equal((area!, Conn, (string?)null), Assert.Single(rig.Dialogs.Imports));
        Assert.Empty(rig.Dialogs.Messages);
    }

    [Fact]
    public async Task Connecting_a_ready_wiki_says_that_the_area_was_added()
    {
        var rig = Make();
        rig.Folders.Folder = ReadyHome("설비");
        rig.Dialogs.Drive = async vm =>
        {
            await vm.BrowseConnectCommand.ExecuteAsync(null);
            await vm.NextCommand.ExecuteAsync(null);
        };

        var area = await rig.Flow.AddAreaAsync(Conn, CancellationToken.None);

        Assert.NotNull(area);
        Assert.Empty(rig.Dialogs.Imports); // 쿼리가 이미 있는 위키다
        Assert.Equal(($"「{area.Name}」 업무를 더했습니다. 쿼리는 「SQL 파일로 자동 등록…」 으로 넣을 수 있습니다", false), Assert.Single(rig.Dialogs.Messages));
    }

    // ---- 주 위키에서 채우기(설계 2026-12-16) ----

    private static SqlWikiSetupViewModel FillVm(Rig rig, Func<Guid, SqlSetupInput, CancellationToken, Task<SqlSetupFill>> fill, Guid? connection = null, string? blocked = null) =>
        new(new SqlWikiSetupRequest(connection, null, "oracle") { FillFromMain = fill, FillBlocked = blocked }, rig.Wiki, rig.Folders, rig.Git);

    private static AiWikiSettings WithTeam(out AiWikiEntry team, string folder = "/wiki/team")
    {
        team = new AiWikiEntry(Guid.NewGuid(), "팀 위키", folder, WikiMode.Index, null, WikiAgentKind.ClaudeCode, null);
        return new AiWikiSettings { Entries = [team] };
    }

    [Fact]
    public async Task Fill_from_main_adds_only_what_is_missing()
    {
        var rig = Make(WithTeam(out var team));
        SqlSetupInput? sent = null;
        var vm = FillVm(rig, (id, input, _) =>
        {
            Assert.Equal(team.Id, id);
            sent = input;
            return Task.FromResult(new SqlSetupFill(new SqlSetupResult(["STOCK", "입고"], ["날짜는 문자열이다.", "삭제 건은 뺀다."], "tibero")));
        });
        Assert.False(vm.FillFromMainCommand.CanExecute(null)); // 주 위키 「없음」
        Assert.Equal("주 위키를 고르면 모듈·업무 규칙을 채울 수 있습니다.", vm.FillHint);

        vm.AreaName = "제품";
        vm.ModulesText = "stock";
        vm.Rules = "날짜는 문자열이다.\n";
        vm.MainWikiId = team.Id;
        var mode = vm.QuestionMode;
        var timeout = vm.TimeoutSeconds;
        await vm.FillFromMainCommand.ExecuteAsync(null);

        Assert.Equal("제품", sent!.AreaName);
        Assert.Equal(["stock"], sent.Modules);
        Assert.Equal("stock, 입고", vm.ModulesText);
        Assert.Equal("날짜는 문자열이다.\n- 삭제 건은 뺀다.", vm.Rules);
        Assert.Equal("tibero", vm.Db); // 접속이 없을 때만
        Assert.Equal((mode, timeout), (vm.QuestionMode, vm.TimeoutSeconds));
        Assert.Equal("모듈 1개 · 업무 규칙 1개를 더했습니다. 확인하고 고칠 것만 고치세요.", vm.FillHint);

        await vm.FillFromMainCommand.ExecuteAsync(null); // 다시 눌러도 겹쳐 쌓이지 않는다
        Assert.Equal("stock, 입고", vm.ModulesText);
        Assert.Equal("주 위키에서 더 채울 것을 찾지 못했습니다.", vm.FillHint);
    }

    [Fact]
    public async Task Fill_from_main_keeps_the_connection_db_and_shows_errors()
    {
        var rig = Make(WithTeam(out var team));
        var outcome = new SqlSetupFill(new SqlSetupResult([], [], "tibero"));
        var vm = FillVm(rig, (_, _, _) => Task.FromResult(outcome), Conn);
        vm.MainWikiId = team.Id;
        await vm.FillFromMainCommand.ExecuteAsync(null);
        Assert.Equal("oracle", vm.Db);

        outcome = new SqlSetupFill(null, "한도를 넘었습니다");
        await vm.FillFromMainCommand.ExecuteAsync(null);
        Assert.Equal("한도를 넘었습니다", vm.FillHint);
        Assert.Equal("", vm.ModulesText);

        var blocked = FillVm(rig, (_, _, _) => Task.FromResult(outcome), Conn, "위키는 Claude Code 에서만 쓸 수 있습니다");
        blocked.MainWikiId = team.Id;
        Assert.False(blocked.FillFromMainCommand.CanExecute(null));
        Assert.Equal("위키는 Claude Code 에서만 쓸 수 있습니다", blocked.FillHint);
    }

    [Fact]
    public async Task Fill_from_main_can_be_stopped_and_closing_stops_it()
    {
        var rig = Make(WithTeam(out var team));
        var started = 0;
        var vm = FillVm(rig, async (_, _, ct) =>
        {
            started++;
            await Task.Delay(Timeout.Infinite, ct);
            return new SqlSetupFill(new SqlSetupResult(["늦음"], [], null));
        });
        vm.MainWikiId = team.Id;

        var filling = vm.FillFromMainCommand.ExecuteAsync(null);
        Assert.True(vm.IsFilling);
        Assert.Equal("AI 가 주 위키를 읽는 중…", vm.FillHint);
        Assert.False(vm.FillFromMainCommand.CanExecute(null));
        vm.CancelFillCommand.Execute(null);
        await filling;
        Assert.False(vm.IsFilling);
        Assert.Equal("", vm.ModulesText);
        Assert.Equal("", vm.FillHint);

        filling = vm.FillFromMainCommand.ExecuteAsync(null);
        vm.StopWork();
        await filling;
        Assert.Equal(2, started);
    }

    private sealed class SetupRunner(string answer) : IWikiAgentRunner
    {
        public List<WikiRunRequest> Requests { get; } = [];

        public async IAsyncEnumerable<AiEvent> RunAsync(WikiRunRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            Requests.Add(request);
            await Task.Yield();
            yield return answer == "error" ? new AiError("limit") : new AiFinal(answer, null, null);
        }
    }

    private sealed class Gate(bool accept) : IWikiConsentGate
    {
        public List<Guid> Asked { get; } = [];

        public Task<bool> EnsureConsentAsync(AiWikiEntry entry, CancellationToken ct)
        {
            Asked.Add(entry.Id);
            return Task.FromResult(accept);
        }
    }

    private async Task<(SqlSetupFill Fill, SetupRunner Runner, Gate Gate)> FillThroughFlow(string answer, bool accept, bool config)
    {
        var folder = Path.Combine(_root, "team");
        Directory.CreateDirectory(folder);
        if (config)
        {
            File.WriteAllText(Path.Combine(folder, SqlWikiLayout.ConfigFile), SqlWikiConfig.Write(new SqlWikiConfig(1, "karpathy", "팀", ["common", "설비"], "oracle", null, 600)));
        }

        var store = new InMemorySettingsStore { Current = new AppSettings { Ai = new AiSettings { Driver = AiDriverKind.ClaudeCode, Wiki = WithTeam(out var team, folder) } } };
        var settings = new SettingsService(store);
        await settings.LoadAsync();
        var runner = new SetupRunner(answer);
        var gate = new Gate(accept);
        var dialogs = new FakeRegisterDialogs(request => new SqlWikiSetupViewModel(request, settings.Current.Ai.Wiki, new FakeWikiDialogs(), new FakeGit()));
        var flow = new WikiRegisterFlow(settings, dialogs, new WikiFolderScanner(), runner: runner, consent: gate);
        await flow.EnsureAreaAsync(Conn, "DEV", "oracle", CancellationToken.None);
        var request = Assert.Single(dialogs.Requests);
        Assert.Null(request.FillBlocked);
        return (await request.FillFromMain!(team.Id, new SqlSetupInput("제품", [], ["입고"]), CancellationToken.None), runner, gate);
    }

    [Fact]
    public async Task Flow_reads_the_main_wiki_read_only_after_consent()
    {
        var (fill, runner, gate) = await FillThroughFlow("```json oranda-setup\n{\"modules\":[\"입고\",\"설비\"],\"rules\":[\"날짜는 문자열이다.\"],\"db\":null}\n```", accept: true, config: true);

        Assert.Equal(["설비", "입고"], fill.Result!.Modules); // 설정 파일의 모듈이 앞, common 은 뺀다
        Assert.Equal(["날짜는 문자열이다."], fill.Result.Rules);
        var request = Assert.Single(runner.Requests);
        Assert.Equal(WikiToolProfile.ReadOnly, request.Profile);
        Assert.Equal(Path.Combine(_root, "team"), request.Folder);
        Assert.Contains("업무 이름: 제품", request.Prompt, StringComparison.Ordinal);
        Assert.Single(gate.Asked);
    }

    [Fact]
    public async Task Flow_without_consent_does_not_run_the_ai()
    {
        var (fill, runner, _) = await FillThroughFlow("x", accept: false, config: true);
        Assert.Null(fill.Result);
        Assert.Equal("위키 사용 확인을 받지 못해 채우지 않았습니다.", fill.Error);
        Assert.Empty(runner.Requests);
    }

    [Theory]
    [InlineData("error", "주 위키에서 채우지 못했습니다: limit")]
    [InlineData("모르겠다", "AI 가 채우지 못했습니다")]
    public async Task Flow_reports_why_nothing_was_filled(string answer, string error)
    {
        var (fill, _, _) = await FillThroughFlow(answer, accept: true, config: false);
        Assert.Null(fill.Result);
        Assert.Equal(error, fill.Error);
    }

    [Fact]
    public async Task Config_modules_are_used_even_when_the_ai_fails()
    {
        var (fill, _, _) = await FillThroughFlow("error", accept: true, config: true);
        Assert.Equal(["설비"], fill.Result!.Modules);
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
