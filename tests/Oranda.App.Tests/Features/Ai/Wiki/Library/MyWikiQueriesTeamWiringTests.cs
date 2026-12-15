using System.Text;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Ai.Wiki.Library;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Features.Ai.Wiki.Team;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Features.Ai.Wiki.Team;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Settings;
using Oranda.Core.Transfer.Copy.ExternalLoad;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Wiki.Library;

/// <summary>「내 위키 쿼리」 창의 팀 잇기: 「팀에 올리기」 창 열기·올린 뒤 새로 고침, 「반영 확인」 의 팀 위키 고르기(업무 설정 → 이 접속의 주 위키).</summary>
public sealed class MyWikiQueriesTeamWiringTests : IDisposable
{
    private const string Origin = "https://gitlab.example.com/team/sql-wiki.git";
    private const string TeamPath = "queries/docs/contrib/tester/shared-one.md";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "oranda-myqt-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private string TeamFolder => Path.Combine(_root, "team");

    // ---------- 가짜 ----------

    private sealed class Services(Dictionary<Type, object> map) : IServiceProvider
    {
        public object? GetService(Type serviceType) => map.GetValueOrDefault(serviceType);
    }

    private sealed class RecordingTeamGit : ITeamGit
    {
        public List<string> Inspected { get; } = [];

        public Task<TeamRepoInfo?> InspectAsync(string folder, CancellationToken ct)
        {
            lock (Inspected) Inspected.Add(folder);
            return Task.FromResult<TeamRepoInfo?>(new TeamRepoInfo(folder, Origin, "main"));
        }

        public Task<GitOutcome> FetchAsync(string root, CancellationToken ct) => Task.FromResult(new GitOutcome(true, ""));

        public Task<bool> BranchExistsAsync(string root, string branch, CancellationToken ct) => Task.FromResult(false);

        public Task<GitOutcome> AddWorktreeAsync(string root, string path, string branch, string startPoint, CancellationToken ct) => Task.FromResult(new GitOutcome(false, "not in this test"));

        public Task<IReadOnlyList<TeamChange>> ChangesAsync(string worktree, CancellationToken ct) => Task.FromResult<IReadOnlyList<TeamChange>>([]);

        public Task<string> DiffAsync(string worktree, CancellationToken ct) => Task.FromResult("");

        public Task<GitOutcome> CommitAsync(string worktree, string message, string author, CancellationToken ct) => Task.FromResult(new GitOutcome(true, ""));

        public Task<GitOutcome> PushAsync(string worktree, string branch, CancellationToken ct) => Task.FromResult(new GitOutcome(true, ""));

        public Task<bool> ExistsOnBranchAsync(string root, string remoteBranch, string path, CancellationToken ct) => Task.FromResult(path == TeamPath);

        public Task<GitOutcome> RemoveWorktreeAsync(string root, string path, string branch, CancellationToken ct) => Task.FromResult(new GitOutcome(true, ""));

        public Task<IReadOnlyList<TeamWorktree>> ListWorktreesAsync(string root, CancellationToken ct) => Task.FromResult<IReadOnlyList<TeamWorktree>>([]);
    }

    private sealed class NoProcess : IExternalProcessRunner
    {
        public Task<ExternalProcessResult> RunAsync(ExternalProcessStart start, CancellationToken ct) => Task.FromResult(new ExternalProcessResult(1, "", "not in this test"));
    }

    private sealed class RecordingMarks : ITeamShareMarks
    {
        public List<IReadOnlyList<string>> Merged { get; } = [];

        public Task<WikiFileOutcome> MarkSharedAsync(SqlWikiArea area, IReadOnlyList<(string RelativePath, string TeamPath)> items, string author, CancellationToken ct) =>
            Task.FromResult(new WikiFileOutcome(true, ""));

        public Task<WikiFileOutcome> MarkMergedAsync(SqlWikiArea area, IReadOnlyList<string> relativePaths, string author, CancellationToken ct)
        {
            lock (Merged) Merged.Add(relativePaths);
            return Task.FromResult(new WikiFileOutcome(true, ""));
        }
    }

    private sealed record Rig(Services Services, SqlWikiArea Area, RecordingTeamGit Git, RecordingMarks Marks);

    private SqlWikiArea NewArea(string name, string? mainWiki)
    {
        var home = Path.Combine(_root, name);
        SqlWikiScaffold.Create(new SqlWikiSetup(name, home, WikiAgentKind.ClaudeCode, WikiMode.Skill, "oracle", ["m26"], mainWiki, 600, null), new DateOnly(2026, 12, 15));
        return new SqlWikiArea(Guid.NewGuid(), name, home);
    }

    private static void Put(SqlWikiArea area, string file, QueryStatus status, string? teamPath = null)
    {
        var doc = new QueryDocument("질문 " + file, null, "m26", ["TB_RTN_HDR"], [], [], "tester", new DateOnly(2026, 12, 15), "editor", "oracle", status, "SELECT * FROM TB_RTN_HDR", teamPath);
        var folder = Path.Combine(area.SqlFolder, "queries", "m26");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, file), QueryDocumentFormat.Write(doc), new UTF8Encoding(false));
    }

    private async Task<Rig> MakeAsync(string? mainWiki, AiWikiEntry? active = null, bool team = true)
    {
        var area = NewArea("반품", mainWiki);
        Put(area, "shared-one.md", QueryStatus.Shared, TeamPath);
        var wiki = new AiWikiSettings().WithArea(area);
        if (active is not null)
        {
            wiki = wiki with { Entries = [active], ActiveId = active.Id };
        }

        var settings = new SettingsService(new InMemorySettingsStore { Current = new AppSettings { Ai = new AiSettings { Wiki = wiki } } });
        await settings.LoadAsync();
        var git = new RecordingTeamGit();
        var marks = new RecordingMarks();
        var map = new Dictionary<Type, object>
        {
            [typeof(SettingsService)] = settings,
            [typeof(WikiRegisterService)] = new WikiRegisterService(settings, new MyWikiQueriesTests.RecordingGit(), new MyWikiQueriesTests.NoRunner()),
            [typeof(IWikiSqlTabs)] = new NoTabs(),
        };
        if (team)
        {
            map[typeof(TeamShareService)] = new TeamShareService(settings, git, new NoProcess(), new MyWikiQueriesTests.NoRunner(),
                new TeamShareServiceTests.Paths(Path.Combine(_root, "data")), null, marks, new MyWikiQueriesTests.RecordingGit());
        }

        return new Rig(new Services(map), area, git, marks);
    }

    private sealed class NoTabs : IWikiSqlTabs
    {
        public Guid? Open(string title, string sql, Guid? connectionProfileId, IReadOnlyDictionary<string, string> binds, string? question = null) => null;

        public Task<bool?> RegisterAsync(Guid tabId, CancellationToken ct) => Task.FromResult<bool?>(null);

        public event EventHandler<Guid>? TabClosed
        {
            add { }
            remove { }
        }

        public Task<bool> RunAsync(Guid tabId, CancellationToken ct) => Task.FromResult(false);

        public bool IsOpen(Guid tabId) => false;

        public WikiTabSnapshot? Snapshot(Guid tabId) => null;

        public IReadOnlyList<KeyValuePair<string, string>>? SetBinds(Guid tabId, IReadOnlyDictionary<string, string> binds) => null;
    }

    private static async Task<(Avalonia.Controls.Window Window, MyWikiQueriesViewModel Vm)> OpenAsync(Rig rig)
    {
        var window = await MyWikiQueriesCommands.ShowAsync(rig.Services);
        var vm = Assert.IsType<MyWikiQueriesViewModel>(window!.DataContext);
        await vm.LoadTask;
        return (window, vm);
    }

    // ---------- 기본 팀 위키 ----------

    [Fact]
    public void Default_team_folder_is_the_area_main_wiki_then_the_connection_main_wiki()
    {
        var withMain = NewArea("원자재", TeamFolder);
        var plain = NewArea("설비", null);
        var team = new AiWikiEntry(Guid.NewGuid(), "영업팀 위키", Path.Combine(_root, "conn-team"), WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, "h");
        var areaEntry = new AiWikiEntry(Guid.NewGuid(), "설비 · SQL", plain.SqlFolder, WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, "h");
        var wiki = new AiWikiSettings { Areas = [withMain, plain], Entries = [team, areaEntry], ActiveId = team.Id };

        Assert.Equal(TeamFolder, TeamShareCommands.DefaultTeamFolder(wiki, withMain, null));
        Assert.Equal(team.Folder, TeamShareCommands.DefaultTeamFolder(wiki, plain, null));
        // 활성 위키가 업무 SQL 위키이거나 없으면: 붙인 위키 중 업무 SQL 위키가 아닌 첫 것(「팀에 올리기」 창의 처음 고르기와 같다).
        Assert.Equal(team.Folder, TeamShareCommands.DefaultTeamFolder(wiki with { ActiveId = areaEntry.Id }, plain, null));
        Assert.Equal(team.Folder, TeamShareCommands.DefaultTeamFolder(wiki with { ActiveId = null }, plain, null));
        Assert.Null(TeamShareCommands.DefaultTeamFolder(wiki with { Entries = [areaEntry], ActiveId = areaEntry.Id }, plain, null)); // 업무 SQL 위키는 팀 위키가 아니다
    }

    // ---------- 창 잇기 ----------

    [Fact]
    public Task Without_the_team_service_share_and_merged_check_stay_off() => HeadlessHost.Run(async () =>
    {
        var rig = await MakeAsync(TeamFolder, team: false);
        var (window, vm) = await OpenAsync(rig);
        try
        {
            Assert.Null(vm.ShareToTeam);
            Assert.Null(vm.RefreshMerged);
            Assert.False(vm.CanShowRefreshMerged);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Merged_check_uses_the_area_main_wiki_and_shows_the_count() => HeadlessHost.Run(async () =>
    {
        var rig = await MakeAsync(TeamFolder);
        var (window, vm) = await OpenAsync(rig);
        try
        {
            Assert.True(vm.CanShowRefreshMerged);

            await vm.RefreshMergedCommand.ExecuteAsync(null);

            Assert.Equal([TeamFolder], rig.Git.Inspected);
            Assert.Equal(["queries/m26/shared-one.md"], Assert.Single(rig.Marks.Merged));
            Assert.Equal("반영 확인: 1건을 「반영됨」으로 바꿨습니다", vm.StatusText);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Merged_check_falls_back_to_the_connection_main_wiki() => HeadlessHost.Run(async () =>
    {
        var connTeam = Path.Combine(_root, "conn-team");
        var rig = await MakeAsync(null, new AiWikiEntry(Guid.NewGuid(), "영업팀 위키", connTeam, WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, "h"));
        var (window, vm) = await OpenAsync(rig);
        try
        {
            Assert.True(vm.CanShowRefreshMerged); // 업무 설정에 팀 위키가 없어도 접속의 주 위키로

            await vm.RefreshMergedCommand.ExecuteAsync(null);

            Assert.Equal([connTeam], rig.Git.Inspected);
            Assert.Single(rig.Marks.Merged);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Without_any_team_wiki_the_merged_check_is_hidden_and_does_nothing() => HeadlessHost.Run(async () =>
    {
        var rig = await MakeAsync(null);
        var (window, vm) = await OpenAsync(rig);
        try
        {
            Assert.False(vm.CanShowRefreshMerged);
            Assert.Equal(new TeamMergeCheck(0, null), await vm.RefreshMerged!(rig.Area, default));
            Assert.Empty(rig.Git.Inspected);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Share_opens_the_team_window_and_a_push_refreshes_the_list() => HeadlessHost.Run(async () =>
    {
        var rig = await MakeAsync(TeamFolder);
        var (window, vm) = await OpenAsync(rig);
        try
        {
            Put(rig.Area, "mine.md", QueryStatus.Personal);
            await vm.Reload();
            var mine = vm.Queries.Single(q => q.RelativePath == "queries/m26/mine.md");

            await vm.ShareToTeam!([mine.Item], rig.Area);

            var share = TeamShareCommands.Current;
            Assert.NotNull(share);
            var shareVm = Assert.IsType<TeamShareViewModel>(share.DataContext);
            Assert.Equal("올릴 쿼리 1개", shareVm.QueriesHeader);
            Assert.Equal(TeamFolder, shareVm.SelectedWiki!.Folder); // 업무 설정의 팀 위키를 먼저 고른다
            Assert.NotNull(shareVm.AfterPush);

            Put(rig.Area, "later.md", QueryStatus.Personal);
            await shareVm.AfterPush!(); // push 성공 뒤
            await vm.LoadTask;
            Assert.Contains(vm.Queries, q => q.RelativePath == "queries/m26/later.md");

            window.Close();
            var before = vm.LoadTask;
            await shareVm.AfterPush!(); // 목록 창이 닫혔으면 새로 고치지 않는다
            Assert.Same(before, vm.LoadTask);
        }
        finally
        {
            TeamShareCommands.Current?.Close();
            window.Close();
        }
    });
}
