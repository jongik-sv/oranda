using Avalonia.Controls;
using Avalonia;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Ai.Wiki;
using Oranda.App.Features.Ai.Wiki.Library;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Features.Ai.Wiki.Team;
using Oranda.App.Features.Localization;
using Oranda.App.Shell;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Settings;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Wiki.Library;

/// <summary>「내 위키 쿼리」 창(2d Task 5): 목록·거르기·찾기, 상태별 체크, 파일 작업 뒤 다시 읽기, 편집기에서 열기, 다시 정리, 위키 페이지 탭, 칩 메뉴. 실제 git·claude 는 부르지 않는다.</summary>
public sealed class MyWikiQueriesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "oranda-myq-" + Guid.NewGuid().ToString("N"));

    public MyWikiQueriesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    internal sealed class RecordingGit : ILocalGit
    {
        public List<string> Commits { get; } = [];

        /// <summary>false 면 SQL 위키 폴더에 .git 이 없는 것처럼.</summary>
        public bool Repository { get; set; } = true;

        public Task<bool> IsRepositoryAsync(string folder) => Task.FromResult(Repository);

        public Task<GitOutcome> InitAsync(string folder, CancellationToken ct) => Task.FromResult(new GitOutcome(true, ""));

        public Task<GitOutcome> CommitAllAsync(string folder, string message, string author, CancellationToken ct)
        {
            lock (Commits) Commits.Add(message + "|" + author);
            return Task.FromResult(new GitOutcome(true, ""));
        }

        public Task<GitOutcome> ResetHardAsync(string folder, CancellationToken ct) => Task.FromResult(new GitOutcome(true, ""));

        public Task<GitOutcome> RestoreAsync(string folder, string relativePath, CancellationToken ct) => Task.FromResult(new GitOutcome(true, ""));

        public Task<string?> UserNameAsync(CancellationToken ct) => Task.FromResult<string?>("tester");
    }

    internal sealed class NoRunner : IWikiAgentRunner
    {
        public async IAsyncEnumerable<AiEvent> RunAsync(WikiRunRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            yield return new AiFinal("ok", null, null);
        }
    }

    internal sealed record Rig(MyWikiQueriesViewModel Vm, RecordingGit Git, SqlWikiArea A, SqlWikiArea B, SqlWikiArea Missing, Dictionary<string, string> Paths);

    private SqlWikiArea Area(string name, byte id, string? mainWiki = null)
    {
        var home = Path.Combine(_root, name);
        SqlWikiScaffold.Create(new SqlWikiSetup(name, home, WikiAgentKind.ClaudeCode, WikiMode.Skill, "oracle", ["m26"], mainWiki, 600, null), new DateOnly(2026, 12, 15));
        return new SqlWikiArea(new Guid(id, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), name, home);
    }

    private static QueryDocument Doc(string question, QueryStatus status, string module = "m26", string[]? tables = null, string[]? concepts = null) =>
        new(question, "설명 " + question, module, tables ?? ["TB_RTN_HDR"], [], concepts ?? [], "tester", new DateOnly(2026, 12, 3), "editor", "oracle", status, "SELECT * FROM " + (tables ?? ["TB_RTN_HDR"])[0]);

    private static string Put(SqlWikiArea area, string module, string file, string text, int minutesAgo)
    {
        var folder = Path.Combine(area.SqlFolder, "queries", module);
        Directory.CreateDirectory(folder);
        var full = Path.Combine(folder, file);
        File.WriteAllText(full, text);
        File.SetLastWriteTime(full, DateTime.Now.AddMinutes(-minutesAgo));
        return "queries/" + module + "/" + file;
    }

    private static void Page(SqlWikiArea area, string folder, string name, string summary) =>
        File.WriteAllText(Path.Combine(area.SqlFolder, folder, name + ".md"), "---\ntitle: x\n---\n# " + name + "\n\n" + summary + "\n");

    /// <summary>업무 둘(반품 = 쿼리 다섯·페이지 둘, 물류 = 빈 위키)과 폴더가 없는 업무 하나.</summary>
    internal Rig Make(string? mainWiki = null)
    {
        var settings = new SettingsService(new InMemorySettingsStore { Current = new AppSettings { Ai = new AiSettings { Driver = AiDriverKind.ClaudeCode } } });
        settings.LoadAsync().GetAwaiter().GetResult();
        var a = Area("반품", 1, mainWiki);
        var b = Area("물류", 2);
        var missing = new SqlWikiArea(new Guid(3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), "품질", Path.Combine(_root, "없음"));
        var paths = new Dictionary<string, string>
        {
            ["personal"] = Put(a, "m26", "personal.md", QueryDocumentFormat.Write(Doc("지난달 공장별 반품 건수", QueryStatus.Personal, concepts: ["반품"])), 1),
            ["pending"] = Put(a, "m26", "pending.md", QueryDocumentFormat.Write(Doc("부서별 사원 수", QueryStatus.PendingReview, tables: ["EMP", "DEPT"])), 2),
            ["shared"] = Put(a, "m30", "shared.md", QueryDocumentFormat.Write(Doc("부서 목록", QueryStatus.Shared, "m30", ["DEPT"]) with { TeamPath = "contrib/tester/m30/shared.md" }), 3),
            ["merged"] = Put(a, "m30", "merged.md", QueryDocumentFormat.Write(Doc("반품 사유 목록", QueryStatus.Merged, "m30")), 4),
            ["broken"] = Put(a, "m26", "broken.md", "형식 없는 글", 5),
        };
        Page(a, "concepts", "반품", "고객이 돌려보낸 물건");
        Page(a, "tables", "TB_RTN_HDR", "반품 머리 테이블");
        var git = new RecordingGit();
        var service = new WikiRegisterService(settings, git, new NoRunner());
        var vm = new MyWikiQueriesViewModel(service, [b, a, missing], a, "tester") { ShortMax = 0 }; // 짧은 SQL 로도 다시 생성을 확인한다
        return new Rig(vm, git, a, b, missing, paths);
    }

    /// <summary><see cref="Make"/> 하고 첫 읽기(백그라운드)를 기다린다.</summary>
    internal async Task<Rig> ReadyAsync(string? mainWiki = null)
    {
        var rig = Make(mainWiki);
        await rig.Vm.LoadTask;
        return rig;
    }

    private static MyWikiQueryRow Row(Rig rig, string key) => rig.Vm.Queries.Single(r => r.RelativePath == rig.Paths[key]);

    // ---- 목록·거르기·찾기 ----

    [Fact]
    public async Task Lists_queries_newest_first_with_columns_and_counts()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;

        Assert.Equal(rig.A.Id, vm.SelectedArea!.Area.Id); // 처음 업무 = 넘겨준 업무
        Assert.Equal($"내 위키 쿼리 — 업무: 반품 {rig.A.SqlFolder}", vm.Title);
        Assert.Equal(["personal", "pending", "shared", "merged", "broken"], vm.Queries.Select(r => rig.Paths.Single(p => p.Value == r.RelativePath).Key));
        Assert.Equal("쿼리 5", vm.QueriesTabText);
        Assert.Equal("위키 페이지 2 (개념 1 · 테이블 1)", vm.PagesTabText);
        Assert.Equal("쿼리 5 · 위키 페이지 2", vm.CountsText);

        var pending = Row(rig, "pending");
        Assert.Equal("부서별 사원 수", pending.Question);
        Assert.Equal("m26", pending.Module);
        Assert.Equal("EMP 외 1", pending.TablesText);
        Assert.Equal("12-03", pending.CreatedText);
        Assert.Equal("검토 대기", pending.StatusText);
        Assert.Equal(["개인", "검토 대기", "올림", "반영됨", "읽을 수 없음"], vm.Queries.Select(r => r.StatusText));
        Assert.Equal(["전체", "m26", "m30"], vm.Modules.Select(m => m.Label));
        Assert.Equal(["전체", "개인", "검토 대기", "올림", "반영됨", "읽을 수 없음"], vm.Statuses.Select(s => s.Label));
        Assert.Equal(["물류", "반품", "품질 (찾을 수 없음)"], vm.Areas.Select(a => a.Label)); // 설정의 업무 순서
    }

    [Fact]
    public async Task Module_status_and_search_filter_together_and_search_ignores_case()
    {
        var vm = (await ReadyAsync()).Vm;

        vm.SelectedModule = vm.Modules.Single(m => m.Module == "m30");
        Assert.Equal(["부서 목록", "반품 사유 목록"], vm.Queries.Select(r => r.Question));
        Assert.Equal("쿼리 2", vm.QueriesTabText);

        vm.SelectedStatus = vm.Statuses.Single(s => s.Filter == MyWikiStatusFilter.Merged);
        Assert.Equal(["반품 사유 목록"], vm.Queries.Select(r => r.Question));

        vm.SelectedModule = vm.Modules[0];
        vm.SelectedStatus = vm.Statuses[0];
        vm.SearchText = "tb_rtn"; // 테이블, 대소문자 무시
        Assert.Equal(["지난달 공장별 반품 건수", "반품 사유 목록"], vm.Queries.Select(r => r.Question));
        vm.SearchText = "M30"; // 모듈
        Assert.Equal(["부서 목록", "반품 사유 목록"], vm.Queries.Select(r => r.Question));
        vm.SearchText = "사원"; // 질문
        Assert.Equal(["부서별 사원 수"], vm.Queries.Select(r => r.Question));

        vm.SearchText = "";
        vm.SelectedStatus = vm.Statuses.Single(s => s.Filter == MyWikiStatusFilter.Unreadable);
        Assert.Equal(["broken.md"], vm.Queries.Select(r => r.Question));
    }

    [Fact]
    public async Task Unreadable_file_row_can_only_be_deleted_or_shown_in_its_folder()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        var broken = Row(rig, "broken");
        vm.OpenSql = (_, _) => true;
        vm.ReIngest = (_, _, _, _) => Task.FromResult(new WikiIngestOutcome(WikiIngestState.Done, ""));

        Assert.True(broken.IsUnreadable);
        Assert.False(broken.CanCheck);
        broken.IsChecked = true;
        Assert.False(broken.IsChecked);

        vm.SelectedQuery = broken;
        Assert.True(vm.IsDetailUnreadable);
        Assert.Equal("broken.md", vm.DetailQuestion);
        Assert.Contains("읽을 수 없는", vm.DetailDescription);
        Assert.False(vm.OpenInEditorCommand.CanExecute(null));
        Assert.False(vm.MarkReviewedCommand.CanExecute(null));
        Assert.False(vm.ReIngestCommand.CanExecute(null));
        Assert.False(vm.CanOpenMoveMenu);
        Assert.True(vm.DeleteCommand.CanExecute(null));
        Assert.True(vm.OpenFolderCommand.CanExecute(null));
    }

    [Fact]
    public async Task Only_personal_queries_can_be_checked_and_the_share_button_counts_them()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        Assert.Equal("팀에 올리기 (0)", vm.ShareText);

        foreach (var key in new[] { "pending", "shared", "merged" })
        {
            Assert.False(Row(rig, key).CanCheck);
            Row(rig, key).IsChecked = true;
            Assert.False(Row(rig, key).IsChecked);
        }

        Row(rig, "personal").IsChecked = true;
        Assert.Equal(1, vm.CheckedCount);
        Assert.Equal("팀에 올리기 (1)", vm.ShareText);
        Assert.False(vm.ShareCommand.CanExecute(null)); // 팀 올리기가 아직 이어지지 않았다

        (IReadOnlyList<WikiQueryItem> Items, SqlWikiArea Area)? shared = null;
        vm.ShareToTeam = (items, area) =>
        {
            shared = (items, area);
            return Task.CompletedTask;
        };
        Assert.True(vm.ShareCommand.CanExecute(null));
        await vm.ShareCommand.ExecuteAsync(null);
        Assert.Equal([rig.Paths["personal"]], shared!.Value.Items.Select(i => i.RelativePath));
        Assert.Equal(rig.A.Id, shared.Value.Area.Id);

        Row(rig, "personal").IsChecked = false;
        Assert.False(vm.ShareCommand.CanExecute(null));
    }

    // ---- 파일 작업 ----

    [Fact]
    public async Task Mark_reviewed_rewrites_status_reloads_and_keeps_the_selection()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        vm.SelectedQuery = Row(rig, "personal");
        Assert.False(vm.MarkReviewedCommand.CanExecute(null)); // 검토 대기만

        vm.SelectedQuery = Row(rig, "pending");
        Assert.True(vm.MarkReviewedCommand.CanExecute(null));
        await vm.MarkReviewedCommand.ExecuteAsync(null);

        Assert.Equal(QueryStatus.Personal, QueryDocumentFormat.Read(File.ReadAllText(Path.Combine(rig.A.SqlFolder, "queries", "m26", "pending.md")))!.Status);
        Assert.Equal(rig.Paths["pending"], vm.SelectedQuery!.RelativePath); // 다시 읽은 줄을 그대로 고른다
        Assert.Equal("개인", vm.SelectedQuery.StatusText);
        Assert.True(vm.SelectedQuery.CanCheck);
        Assert.Equal("검토 완료: 부서별 사원 수", vm.StatusText);
        Assert.Contains(rig.Git.Commits, c => c.StartsWith("review: 부서별 사원 수", StringComparison.Ordinal) && c.EndsWith("|tester", StringComparison.Ordinal));
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Without_git_the_file_operations_succeed_and_show_the_note_as_information()
    {
        var rig = await ReadyAsync();
        rig.Git.Repository = false;
        var vm = rig.Vm;
        vm.Confirm = _ => Task.FromResult(true);

        vm.SelectedQuery = Row(rig, "pending");
        await vm.MarkReviewedCommand.ExecuteAsync(null);
        Assert.Equal("검토 완료: 부서별 사원 수 · 바꿨습니다. git 이 없어 기록은 남기지 않았습니다", vm.StatusText);

        vm.SelectedQuery = Row(rig, "personal");
        await vm.MoveCommand.ExecuteAsync(vm.MoveTargets.Single(t => t.Area.Id == rig.B.Id));
        Assert.Equal("「물류」 업무로 옮겼습니다: 지난달 공장별 반품 건수 · 바꿨습니다. git 이 없어 기록은 남기지 않았습니다", vm.StatusText);

        vm.SelectedQuery = Row(rig, "merged");
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.Equal("지웠습니다: 반품 사유 목록 · 바꿨습니다. git 이 없어 기록은 남기지 않았습니다", vm.StatusText);
        Assert.Empty(rig.Git.Commits);
    }

    [Fact]
    public async Task Reload_picks_up_area_renames_and_home_changes_from_settings()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        List<SqlWikiArea> areas = [rig.B, rig.A, rig.Missing];
        vm.AreasSource = () => areas;
        await vm.Reload();
        Assert.Equal("반품", vm.SelectedArea!.Area.Name);

        // 「업무 관리」 에서 이름을 바꿨다.
        areas = [rig.B, rig.A with { Name = "반품 관리" }, rig.Missing];
        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(rig.A.Id, vm.SelectedArea!.Area.Id);
        Assert.Equal("반품 관리", vm.SelectedArea.Label);
        Assert.Contains("반품 관리", vm.Title, StringComparison.Ordinal);
        Assert.Contains(vm.Areas, a => a.Label == "반품 관리");
        Assert.Equal(rig.Paths["personal"], Row(rig, "personal").RelativePath); // 같은 업무라 목록은 그대로

        // 홈을 비어 있는 물류 위키 쪽으로 옮겼다: 새 홈의 목록을 읽는다.
        areas = [rig.B, rig.A with { Name = "반품 관리", Home = rig.B.Home }, rig.Missing];
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(vm.Queries);

        // 고른 업무가 목록에서 빠졌다: 첫 업무를 고른다.
        areas = [rig.B];
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(rig.B.Id, vm.SelectedArea!.Area.Id);
        Assert.Single(vm.Areas);
    }

    [Fact]
    public async Task Delete_asks_first_and_keeps_the_file_when_refused()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        var file = Path.Combine(rig.A.SqlFolder, "queries", "m30", "shared.md");
        vm.SelectedQuery = Row(rig, "shared");

        await vm.DeleteCommand.ExecuteAsync(null); // 확인 창이 없으면 「아니요」
        Assert.True(File.Exists(file));

        var asked = new List<string>();
        vm.Confirm = message =>
        {
            asked.Add(message);
            return Task.FromResult(false);
        };
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.True(File.Exists(file));
        Assert.Equal(["「부서 목록」 쿼리를 지울까요? 개인 위키 기록(git)에는 남습니다."], asked);
        Assert.Equal(5, vm.Queries.Count);

        vm.Confirm = _ => Task.FromResult(true);
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.False(File.Exists(file));
        Assert.Equal(4, vm.Queries.Count);
        Assert.Null(vm.SelectedQuery);
        Assert.Equal("지웠습니다: 부서 목록", vm.StatusText);
        Assert.Contains(rig.Git.Commits, c => c.StartsWith("delete: 부서 목록", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Move_lists_other_ready_areas_and_moves_the_file()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        vm.SelectedQuery = Row(rig, "personal");

        Assert.Equal([rig.B.Id], vm.MoveTargets.Select(t => t.Area.Id)); // 지금 업무·폴더 없는 업무는 빼고
        Assert.True(vm.CanOpenMoveMenu);

        await vm.MoveCommand.ExecuteAsync(vm.MoveTargets[0]);

        Assert.False(File.Exists(Path.Combine(rig.A.SqlFolder, "queries", "m26", "personal.md")));
        Assert.Single(Directory.GetFiles(Path.Combine(rig.B.SqlFolder, "queries", "m26"), "*.md"));
        Assert.Equal(4, vm.Queries.Count);
        Assert.Null(vm.SelectedQuery);
        Assert.Equal("「물류」 업무로 옮겼습니다: 지난달 공장별 반품 건수", vm.StatusText);

        vm.SelectedArea = vm.Areas.Single(a => a.Area.Id == rig.B.Id);
        Assert.Empty(vm.Queries); // 다른 업무의 줄은 바로 비운다
        await vm.LoadTask;
        Assert.Equal(["지난달 공장별 반품 건수"], vm.Queries.Select(r => r.Question));
        Assert.Equal($"내 위키 쿼리 — 업무: 물류 {rig.B.SqlFolder}", vm.Title);
    }

    [Fact]
    public async Task Area_without_its_folder_shows_a_notice_and_nothing_to_change()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        vm.SelectedArea = vm.Areas.Single(a => a.Area.Id == rig.Missing.Id);
        await vm.LoadTask;

        Assert.Empty(vm.Queries);
        Assert.Empty(vm.Pages);
        Assert.Equal("업무 홈의 SQL 위키를 찾을 수 없습니다: " + rig.Missing.SqlFolder, vm.StatusText);
        Assert.False(vm.OpenFolderCommand.CanExecute(null));

        vm.SelectedArea = vm.Areas.Single(a => a.Area.Id == rig.A.Id);
        await vm.LoadTask;
        Assert.Equal("", vm.StatusText);
        Assert.Equal(5, vm.Queries.Count);
    }

    [Fact]
    public async Task Refresh_reads_outside_changes_and_keeps_selection_and_checks()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        vm.SelectedQuery = Row(rig, "merged");
        Row(rig, "personal").IsChecked = true;
        Put(rig.A, "m26", "new.md", QueryDocumentFormat.Write(Doc("새 쿼리", QueryStatus.Personal)), 0);

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(6, vm.Queries.Count);
        Assert.Equal("새 쿼리", vm.Queries[0].Question);
        Assert.Equal(rig.Paths["merged"], vm.SelectedQuery!.RelativePath);
        Assert.True(Row(rig, "personal").IsChecked);
        Assert.Equal(1, vm.CheckedCount);
    }

    // ---- 편집기·다시 정리·폴더 ----

    [Fact]
    public async Task Open_in_editor_passes_only_the_question_and_sql()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        vm.SelectedQuery = Row(rig, "pending");
        Assert.False(vm.OpenInEditorCommand.CanExecute(null)); // 열 곳이 없으면 꺼진다

        var opened = new List<(string Title, string Sql)>();
        vm.OpenSql = (title, sql) =>
        {
            opened.Add((title, sql));
            return true;
        };
        vm.OpenInEditorCommand.Execute(null);

        Assert.Equal([("부서별 사원 수", "SELECT * FROM EMP")], opened);
        Assert.Equal("편집기에서 열었습니다: 부서별 사원 수", vm.StatusText);
    }

    [Fact]
    public async Task Re_ingest_sends_checked_queries_or_the_selected_one_and_writes_the_result_to_the_status_bar()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        Assert.False(vm.ReIngestCommand.CanExecute(null));

        var calls = new List<(SqlWikiArea Area, IReadOnlyList<string> Paths)>();
        var answer = new WikiIngestOutcome(WikiIngestState.Done, "");
        vm.ReIngest = (area, paths, progress, _) =>
        {
            calls.Add((area, paths));
            Assert.True(vm.IsIngesting);
            Assert.Equal("개인 위키 정리 중…", vm.StatusText);
            Assert.False(vm.DeleteCommand.CanExecute(null)); // 정리와 겹치지 않는다
            return Task.FromResult(answer);
        };
        Assert.False(vm.ReIngestCommand.CanExecute(null)); // 고른 것이 없다

        vm.SelectedQuery = Row(rig, "merged");
        await vm.ReIngestCommand.ExecuteAsync(null);
        Assert.Equal([rig.Paths["merged"]], calls[^1].Paths);
        Assert.Equal(rig.A.Id, calls[^1].Area.Id);
        Assert.Equal("개인 위키 정리 끝", vm.StatusText);
        Assert.False(vm.IsIngesting);

        Row(rig, "personal").IsChecked = true;
        answer = new WikiIngestOutcome(WikiIngestState.Failed, "시간 초과");
        await vm.ReIngestCommand.ExecuteAsync(null);
        Assert.Equal([rig.Paths["personal"]], calls[^1].Paths); // 체크한 것이 먼저
        Assert.Equal("개인 위키 정리 실패: 시간 초과", vm.StatusText);

        answer = new WikiIngestOutcome(WikiIngestState.Skipped, "AI 허용이 꺼진 접속이라 개인 위키 정리를 건너뜁니다");
        await vm.ReIngestCommand.ExecuteAsync(null);
        Assert.Equal("AI 허용이 꺼진 접속이라 개인 위키 정리를 건너뜁니다", vm.StatusText);
    }

    [Fact]
    public async Task Re_ingest_finishing_after_the_window_closed_is_announced_app_wide()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        var gate = new TaskCompletionSource<WikiIngestOutcome>();
        vm.ReIngest = (_, _, _, _) => gate.Task;
        var notices = new List<(string Text, bool Failure)>();
        vm.NotifyClosed = (text, failure) => notices.Add((text, failure));
        vm.SelectedQuery = Row(rig, "personal");

        var run = vm.ReIngestCommand.ExecuteAsync(null);
        vm.Stop();
        gate.SetResult(new WikiIngestOutcome(WikiIngestState.Done, ""));
        await run;

        Assert.Equal([("개인 위키 정리 끝", false)], notices);
    }

    [Fact]
    public async Task Open_folder_opens_the_query_folder_or_the_wiki_folder()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        var opened = new List<string>();
        vm.OpenPath = path =>
        {
            opened.Add(path);
            return true;
        };

        vm.OpenFolderCommand.Execute(null);
        vm.SelectedQuery = Row(rig, "shared");
        vm.OpenFolderCommand.Execute(null);

        Assert.Equal([rig.A.SqlFolder, Path.Combine(rig.A.SqlFolder, "queries", "m30")], opened);
    }

    [Fact]
    public async Task Auto_register_and_refresh_merged_buttons_follow_their_seams()
    {
        var plain = await ReadyAsync();
        Assert.False(plain.Vm.AutoRegisterCommand.CanExecute(null));
        var opened = 0;
        plain.Vm.OpenAutoRegister = () =>
        {
            opened++;
            return Task.CompletedTask;
        };
        await plain.Vm.AutoRegisterCommand.ExecuteAsync(null);
        Assert.Equal(1, opened);

        plain.Vm.RefreshMerged = (_, _) => Task.FromResult(new TeamMergeCheck(1, null));
        Assert.False(plain.Vm.CanShowRefreshMerged); // 업무에 팀 위키 폴더가 없다

        Dispose();
        Directory.CreateDirectory(_root);
        var team = await ReadyAsync(mainWiki: "/wikis/team");
        Assert.False(team.Vm.CanShowRefreshMerged); // 반영 확인이 아직 이어지지 않았다
        SqlWikiArea? asked = null;
        team.Vm.RefreshMerged = (area, _) =>
        {
            asked = area;
            return Task.FromResult(new TeamMergeCheck(2, null));
        };
        Assert.True(team.Vm.CanShowRefreshMerged);
        await team.Vm.RefreshMergedCommand.ExecuteAsync(null);
        Assert.Equal(team.A.Id, asked!.Id);
        Assert.Equal("반영 확인: 2건을 「반영됨」으로 바꿨습니다", team.Vm.StatusText);
    }

    // ---- 위키 페이지 ----

    [Fact]
    public async Task Pages_tab_lists_concepts_and_tables_and_shows_the_body_and_related_pages()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        Assert.Equal([("개념", "반품", "고객이 돌려보낸 물건"), ("테이블", "TB_RTN_HDR", "반품 머리 테이블")], vm.Pages.Select(p => (p.KindText, p.Name, p.Summary)));

        vm.SelectedQuery = Row(rig, "personal");
        Assert.True(vm.HasQueryDetail);
        Assert.Equal(["concepts/반품.md", "tables/TB_RTN_HDR.md"], vm.RelatedPages.Select(p => p.RelativePath));
        Assert.Equal("반품 · tester · 2026-12-03 · " + rig.Paths["personal"], vm.DetailMeta);
        Assert.Equal("설명 지난달 공장별 반품 건수", vm.DetailDescription);
        Assert.Equal("SELECT * FROM TB_RTN_HDR", vm.DetailSql);

        vm.SelectedQuery = Row(rig, "pending");
        Assert.Empty(vm.RelatedPages);
        Assert.True(vm.HasNoRelatedPages);

        vm.SelectedTabIndex = 1;
        Assert.False(vm.HasQueryDetail);
        Assert.True(vm.HasNoDetail);
        vm.SelectedPage = vm.Pages[1];
        await vm.PageLoadTask;
        Assert.True(vm.HasPageDetail);
        Assert.Equal("테이블 · TB_RTN_HDR", vm.PageTitle);
        Assert.Contains("반품 머리 테이블", vm.PageBody);

        vm.SearchText = "돌려보낸";
        Assert.Equal(["반품"], vm.Pages.Select(p => p.Name));
        Assert.Null(vm.SelectedPage);
    }

    [Fact]
    public async Task No_areas_shows_the_empty_state()
    {
        var settings = new SettingsService(new InMemorySettingsStore());
        await settings.LoadAsync();
        var vm = new MyWikiQueriesViewModel(new WikiRegisterService(settings, new RecordingGit(), new NoRunner()), [], null, "tester");

        await vm.LoadTask;
        Assert.True(vm.HasNoAreas);
        Assert.Null(vm.SelectedArea);
        Assert.Equal("내 위키 쿼리", vm.Title);
        Assert.Equal("SQL 위키가 없습니다. 「위키에 등록…」 이나 「업무 추가…」로 만드세요", vm.NoAreasText);
        Assert.Empty(vm.Queries);
        Assert.False(vm.RefreshMergedCommand.CanExecute(null));
    }

    [Fact]
    public void Every_library_text_has_an_english_entry()
    {
        var korean = typeof(LibraryText).GetFields()
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        Assert.True(korean.Count > 20);
        Assert.Empty(korean.Where(s => !LiteralTranslator.Table.ContainsKey(s)));
        Assert.True(LiteralTranslator.Table.ContainsKey(WikiText.MenuMyQueries));
    }

    // ---- 백그라운드 읽기(수정 1차) ----

    [Fact]
    public Task Constructor_starts_the_load_without_waiting_and_shows_loading() => HeadlessHost.Run(async () =>
    {
        var rig = Make();
        var vm = rig.Vm;

        // 화면 스레드에서 만들면 읽기 결과는 다음 차례에 반영된다: 지금은 「불러오는 중…」.
        Assert.True(vm.IsLoading);
        Assert.True(vm.IsWorking);
        Assert.Equal("불러오는 중…", vm.CountsText);
        Assert.Empty(vm.Queries);
        Assert.False(vm.RefreshCommand.CanExecute(null));
        Assert.False(vm.OpenFolderCommand.CanExecute(null)); // 폴더가 있는지 아직 모른다

        await vm.LoadTask;
        Assert.True(vm.OpenFolderCommand.CanExecute(null));
        Assert.False(vm.IsLoading);
        Assert.Equal("쿼리 5 · 위키 페이지 2", vm.CountsText);
        Assert.Equal(5, vm.Queries.Count);
    });

    [Fact]
    public Task Switching_areas_while_loading_keeps_only_the_last_result() => HeadlessHost.Run(async () =>
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;

        vm.SelectedArea = vm.Areas.Single(a => a.Area.Id == rig.B.Id);
        var stale = vm.LoadTask;
        vm.SelectedArea = vm.Areas.Single(a => a.Area.Id == rig.A.Id);
        var last = vm.LoadTask;
        await Task.WhenAll(stale, last);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(rig.A.Id, vm.SelectedArea!.Area.Id);
        Assert.Equal(5, vm.Queries.Count); // 물류(빈 위키) 결과는 늦게 와도 버린다
        Assert.False(vm.IsLoading);
    });

    [Fact]
    public async Task Filtering_out_a_checked_row_clears_its_check()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        Row(rig, "personal").IsChecked = true;
        var personal = Row(rig, "personal");
        Assert.Equal(1, vm.CheckedCount);

        vm.SearchText = "사원"; // 개인 쿼리가 숨는다
        Assert.False(personal.IsChecked);
        Assert.Equal(0, vm.CheckedCount);
        Assert.Equal("팀에 올리기 (0)", vm.ShareText);

        vm.SearchText = "";
        Assert.False(Row(rig, "personal").IsChecked); // 다시 보여도 체크는 돌아오지 않는다

        Row(rig, "personal").IsChecked = true;
        vm.SelectedModule = vm.Modules.Single(m => m.Module == "m30");
        Assert.Equal(0, vm.CheckedCount);
    }

    [Fact]
    public async Task Filtering_replaces_the_list_once()
    {
        var vm = (await ReadyAsync()).Vm;
        var before = vm.Queries;
        var changes = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MyWikiQueriesViewModel.Queries)) changes++;
        };

        vm.SearchText = "반품";

        Assert.Equal(1, changes);
        Assert.NotSame(before, vm.Queries);
        Assert.Equal(5, before.Count); // 앞 목록은 그대로(한 줄씩 지우지 않는다)
    }

    [Fact]
    public async Task Refresh_re_probes_which_areas_are_ready()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        Assert.Equal([rig.B.Id], vm.MoveTargets.Select(t => t.Area.Id));

        Directory.Delete(rig.B.Home, recursive: true);
        SqlWikiScaffold.Create(new SqlWikiSetup("품질", rig.Missing.Home, WikiAgentKind.ClaudeCode, WikiMode.Skill, "oracle", ["m26"], null, 600, null), new DateOnly(2026, 12, 15));
        Assert.Equal([rig.B.Id], vm.MoveTargets.Select(t => t.Area.Id)); // 읽을 때 한 번 살핀 값(게터는 디스크를 보지 않는다)

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(["물류 (찾을 수 없음)", "반품", "품질"], vm.Areas.Select(a => a.Label));
        Assert.Equal([rig.Missing.Id], vm.MoveTargets.Select(t => t.Area.Id));
        Assert.Equal(rig.A.Id, vm.SelectedArea!.Area.Id);
        Assert.Equal(5, vm.Queries.Count);
        Assert.Equal("다시 읽었습니다", vm.StatusText);
    }

    [Fact]
    public async Task A_failing_list_read_goes_to_the_status_bar_and_never_throws()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        vm.SelectedQuery = Row(rig, "pending");
        vm.ReadList = (_, _) => throw new IOException("디스크 오류");

        await vm.RefreshCommand.ExecuteAsync(null); // 던지지 않는다

        Assert.Equal("목록을 읽지 못했습니다: 디스크 오류", vm.StatusText);
        Assert.False(vm.IsLoading);
        Assert.Equal(5, vm.Queries.Count); // 앞 목록은 그대로

        await vm.MarkReviewedCommand.ExecuteAsync(null); // 파일 작업 뒤 다시 읽기가 실패해도 던지지 않는다
        Assert.Equal("목록을 읽지 못했습니다: 디스크 오류", vm.StatusText);
        Assert.False(vm.IsBusy);
        Assert.False(vm.IsLoading);
        Assert.True(vm.RefreshCommand.CanExecute(null));

        vm.ReIngest = (_, _, _, _) => Task.FromResult(new WikiIngestOutcome(WikiIngestState.Done, ""));
        await vm.ReIngestCommand.ExecuteAsync(null);
        Assert.False(vm.IsIngesting);
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public async Task Re_ingest_failure_from_the_register_service_goes_to_the_status_bar()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        vm.SelectedQuery = Row(rig, "personal");
        vm.ReIngest = (_, _, _, _) => throw new WikiRegisterException("잠금을 얻지 못했습니다");

        await vm.ReIngestCommand.ExecuteAsync(null);

        Assert.Equal("개인 위키 정리 실패: 잠금을 얻지 못했습니다", vm.StatusText);
        Assert.False(vm.IsIngesting);
    }

    // ---- 다시 생성 ----

    [Fact]
    public async Task Regenerate_targets_follow_the_checks_and_the_filter()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        Assert.False(vm.CanOpenRegenerate); // 흐름이 없으면 꺼져 있다
        vm.Regenerate = (_, _, _, _) => Task.FromResult(new WikiRegenerateOutcome(0, 0, null));
        Assert.True(vm.CanOpenRegenerate); // 검토 대기가 있다
        Assert.False(vm.RegenerateSelectedCommand.CanExecute(null));

        vm.SelectedQuery = Row(rig, "shared");
        Assert.False(vm.RegenerateSelectedCommand.CanExecute(null)); // 팀에 올린 쿼리는 다시 생성하지 않는다
        vm.SelectedQuery = Row(rig, "personal");
        Assert.True(vm.RegenerateSelectedCommand.CanExecute(null));
        Assert.Equal(("고른 쿼리 1건 다시 생성", "목록의 검토 대기 1건 다시 생성"), (vm.RegenerateSelectedText, vm.RegeneratePendingText));

        vm.SearchText = "지난달";
        Assert.Equal("목록의 검토 대기 0건 다시 생성", vm.RegeneratePendingText);
        Assert.False(vm.RegeneratePendingCommand.CanExecute(null));
        vm.SearchText = "";
        vm.Model.Text = "두 낱말";
        Assert.False(vm.RegeneratePendingCommand.CanExecute(null));
        Assert.True(vm.Model.HasError);
    }

    /// <summary>사용자 결정 2026-12-18: 한꺼번에 다시 생성할 때도 코드 10줄 이하의 짧은 쿼리는 뺀다(자동 등록과 같다). 하나씩 고르면 다시 생성한다.</summary>
    [Fact]
    public Task Bulk_regenerate_leaves_out_short_queries_but_a_picked_one_still_regenerates() => HeadlessHost.Run(async () =>
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        vm.ShortMax = 10;
        var calls = new List<string>();
        vm.Regenerate = (_, paths, _, _) =>
        {
            calls.AddRange(paths);
            return Task.FromResult(new WikiRegenerateOutcome(paths.Count, 0, null));
        };

        Assert.Equal("목록의 검토 대기 0건 다시 생성", vm.RegeneratePendingText);
        Assert.False(vm.RegeneratePendingCommand.CanExecute(null));
        Assert.True(vm.HasRegenerateShortText);
        Assert.Equal("검토 대기 중 코드 10줄 이하인 1건은 빼고 다시 생성합니다. 그 쿼리는 하나씩 골라 다시 생성할 수 있습니다.", vm.RegenerateShortText);

        vm.SelectedQuery = Row(rig, "pending");
        Assert.True(vm.RegenerateSelectedCommand.CanExecute(null));
        await vm.RegenerateSelectedCommand.ExecuteAsync(null);
        Assert.Equal([rig.Paths["pending"]], calls);

        vm.ShortMax = 0;
        Assert.False(vm.HasRegenerateShortText);
        Assert.Equal("목록의 검토 대기 1건 다시 생성", vm.RegeneratePendingText);
    });

    [Fact]
    public Task Regenerate_asks_before_rewriting_reviewed_queries_and_reports_the_result() => HeadlessHost.Run(async () =>
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        var calls = new List<string>();
        vm.Regenerate = (area, paths, progress, _) =>
        {
            Assert.Equal(rig.A.Id, area.Id);
            calls.AddRange(paths);
            Assert.True(vm.IsRegenerating);
            progress!.Report(new WikiRegenerateStep(1, 1, false));
            Assert.Equal("다시 생성하는 중… 1/1", vm.StatusText);
            return Task.FromResult(new WikiRegenerateOutcome(1, 0, null));
        };
        var asked = new List<string>();
        var answer = false;
        vm.Confirm = text =>
        {
            asked.Add(text);
            return Task.FromResult(answer);
        };

        await vm.RegeneratePendingCommand.ExecuteAsync(null);
        Assert.Equal([rig.Paths["pending"]], calls);
        Assert.Empty(asked); // 검토 대기는 묻지 않는다
        Assert.Equal("다시 생성 1건 · 실패 0건", vm.StatusText);
        Assert.False(vm.IsRegenerating);

        vm.SelectedQuery = Row(rig, "personal");
        await vm.RegenerateSelectedCommand.ExecuteAsync(null);
        Assert.Single(calls);
        Assert.Contains("사람이 검토한 쿼리 1건", Assert.Single(asked), StringComparison.Ordinal);
        answer = true;
        await vm.RegenerateSelectedCommand.ExecuteAsync(null);
        Assert.Equal([rig.Paths["pending"], rig.Paths["personal"]], calls);
    });

    [Fact]
    public async Task Regenerate_can_be_stopped_and_a_closed_window_is_announced_app_wide()
    {
        var rig = await ReadyAsync();
        var vm = rig.Vm;
        vm.Regenerate = async (_, _, _, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => { }, TaskScheduler.Default);
            return new WikiRegenerateOutcome(2, 0, null) { Stopped = true };
        };
        Assert.False(vm.StopRegenerateCommand.CanExecute(null));
        var run = vm.RegeneratePendingCommand.ExecuteAsync(null);
        Assert.False(vm.RefreshCommand.CanExecute(null) && vm.CanOpenRegenerate); // 도는 동안 다시 시작하지 못한다
        vm.StopRegenerateCommand.Execute(null);
        await run;
        Assert.Equal("멈췄습니다 · 다시 생성 2건 · 실패 0건", vm.StatusText);

        var notices = new List<(string Text, bool Failure)>();
        vm.NotifyClosed = (text, failure) => notices.Add((text, failure));
        run = vm.RegeneratePendingCommand.ExecuteAsync(null);
        vm.Stop();
        await run;
        Assert.Equal([("멈췄습니다 · 다시 생성 2건 · 실패 0건", false)], notices);
    }

    // ---- 창 ----

    internal static readonly string[] ControlNames =
    [
        "AreaBox", "SearchBox", "ModuleBox", "StatusBox", "RefreshButton", "RefreshMergedButton", "AutoRegisterButton", "ShareButton",
        "ListTabs", "QueriesTab", "PagesTab", "QueriesList", "PagesList", "QueryDetail", "PageDetail", "OpenInEditorButton", "MarkReviewedButton",
        "ReIngestButton", "RegenerateButton", "StopRegenerateButton", "MoveButton", "DeleteButton", "OpenFolderButton", "SqlText", "RelatedList", "StatusTextBlock", "CountsTextBlock", "EmptyText",
    ];

    [Fact]
    public Task Window_renders_headless_and_the_move_menu_lists_other_areas() => HeadlessHost.Run(async () =>
    {
        var rig = await ReadyAsync();
        rig.Vm.SelectedQuery = Row(rig, "personal");
        var window = new MyWikiQueriesWindow { DataContext = rig.Vm };
        window.Show();
        await Task.Yield();
        HeadlessHost.Settle(window);

        foreach (var name in ControlNames)
        {
            Assert.NotNull(window.FindControl<Control>(name));
        }

        Assert.Equal(5, window.FindControl<ListBox>("QueriesList")!.ItemCount);
        Assert.True(window.FindControl<Control>("QueryDetail")!.IsVisible);
        Assert.False(window.FindControl<Control>("EmptyText")!.IsVisible);
        Assert.True(window.FindControl<Control>("ShareButton")!.IsVisible); // 보이되
        Assert.False(window.FindControl<Control>("ShareButton")!.IsEffectivelyEnabled); // 팀 올리기가 이어지지 않아 꺼져 있다
        Assert.False(window.FindControl<Control>("RefreshMergedButton")!.IsVisible);
        Assert.True(window.FindControl<Button>("MoveButton")!.IsEffectivelyEnabled);

        // 찾기·거르기로 목록을 다시 채워도 남아 있는 줄은 그대로 고른 채다(묶인 ListBox 가 null 을 되돌려 써도).
        var list = window.FindControl<ListBox>("QueriesList")!;
        rig.Vm.SearchText = "반품";
        HeadlessHost.Settle(window);
        Assert.Equal(rig.Paths["personal"], rig.Vm.SelectedQuery?.RelativePath);
        Assert.Same(rig.Vm.SelectedQuery, list.SelectedItem);
        Assert.True(window.FindControl<Control>("QueryDetail")!.IsVisible);
        rig.Vm.SelectedStatus = rig.Vm.Statuses.Single(s => s.Filter == MyWikiStatusFilter.Personal);
        HeadlessHost.Settle(window);
        Assert.Equal(rig.Paths["personal"], rig.Vm.SelectedQuery?.RelativePath);
        rig.Vm.SelectedStatus = rig.Vm.Statuses.Single(s => s.Filter == MyWikiStatusFilter.Merged);
        HeadlessHost.Settle(window);
        Assert.Null(rig.Vm.SelectedQuery); // 걸러진 줄은 고르지 않는다
        rig.Vm.SelectedStatus = rig.Vm.Statuses[0];
        rig.Vm.SearchText = "";
        rig.Vm.SelectedQuery = Row(rig, "personal");
        HeadlessHost.Settle(window);

        var menu = window.OpenMoveMenu();
        Assert.Equal(["물류"], menu!.Items.OfType<MenuItem>().Select(i => i.Header));
        menu.Hide();

        // 새로 고침이 업무 준비 여부를 바꿔 업무 목록을 새로 만들어도 콤보는 같은 업무를 고른 채다.
        Directory.Delete(rig.B.Home, recursive: true);
        await rig.Vm.RefreshCommand.ExecuteAsync(null);
        HeadlessHost.Settle(window);
        var areaBox = window.FindControl<ComboBox>("AreaBox")!;
        Assert.Equal(rig.A.Id, rig.Vm.SelectedArea!.Area.Id);
        Assert.Same(rig.Vm.SelectedArea, areaBox.SelectedItem);
        Assert.Equal(5, rig.Vm.Queries.Count);
        Assert.Empty(rig.Vm.MoveTargets);
        Assert.False(window.FindControl<Button>("MoveButton")!.IsEffectivelyEnabled);
        window.Close();
    });

    private static readonly string[] TopBarControls = ["SearchBox", "RefreshButton", "RegenerateButton", "AutoRegisterButton", "ShareButton"];

    [Fact]
    public Task Regenerate_sits_in_the_top_bar_without_a_chosen_query_and_the_bar_fits_the_narrowest_window() => HeadlessHost.Run(async () =>
    {
        var rig = await ReadyAsync();
        rig.Vm.Regenerate = (_, _, _, _) => Task.FromResult(new WikiRegenerateOutcome(0, 0, null));
        var window = new MyWikiQueriesWindow { DataContext = rig.Vm };
        window.Width = window.MinWidth;
        window.Show();
        await Task.Yield();
        HeadlessHost.Settle(window);

        Assert.Null(rig.Vm.SelectedQuery);
        Assert.False(window.FindControl<Control>("QueryDetail")!.IsVisible);
        var regenerate = window.FindControl<Button>("RegenerateButton")!;
        Assert.True(regenerate.IsEffectivelyVisible); // 쿼리를 고르지 않아도 보이고
        Assert.True(regenerate.IsEffectivelyEnabled); // 목록의 검토 대기를 다시 생성할 수 있다
        foreach (var name in TopBarControls)
        {
            var control = window.FindControl<Control>(name)!;
            var right = control.TranslatePoint(new Point(control.Bounds.Width, 0), window)!.Value.X;
            Assert.True(right <= window.ClientSize.Width, $"{name} 이 창 밖으로 나간다: {right} > {window.ClientSize.Width}");
        }

        Assert.True(Top(regenerate) > Bottom(window.FindControl<Control>("SearchBox")!)); // 좁으면 단추 묶음이 다음 줄로 내려간다

        window.Width = 1500; // 넓으면 한 줄이다(시험 글꼴은 앱 글꼴보다 넓다)
        HeadlessHost.Settle(window);
        Assert.True(Top(regenerate) < Bottom(window.FindControl<Control>("SearchBox")!));
        window.Close();

        double Top(Control c) => c.TranslatePoint(default, window)!.Value.Y;
        double Bottom(Control c) => Top(c) + c.Bounds.Height;
    });
}

/// <summary>「내 위키 쿼리…」 명령의 잇기(<see cref="MyWikiQueriesCommands.ShowAsync"/>): 가짜 서비스로 창을 열어 편집기 열기 인자와 창 하나만 열기를 본다.</summary>
public sealed class MyWikiQueriesCommandWiringTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "oranda-myqc-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private sealed class RecordingTabs : IWikiSqlTabs
    {
        public List<(string Title, string Sql, Guid? Connection, IReadOnlyDictionary<string, string> Binds, string? Question)> Opened { get; } = [];

        public Guid? Open(string title, string sql, Guid? connectionProfileId, IReadOnlyDictionary<string, string> binds, string? question = null)
        {
            Opened.Add((title, sql, connectionProfileId, binds, question));
            return Guid.NewGuid();
        }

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

    private sealed class Services(Dictionary<Type, object> map) : IServiceProvider
    {
        public object? GetService(Type serviceType) => map.GetValueOrDefault(serviceType);
    }

    [Fact]
    public Task Show_wires_the_editor_without_a_connection_and_reuses_the_open_window() => HeadlessHost.Run(async () =>
    {
        var home = Path.Combine(_root, "반품");
        SqlWikiScaffold.Create(new SqlWikiSetup("반품", home, WikiAgentKind.ClaudeCode, WikiMode.Skill, "oracle", ["m26"], null, 600, null), new DateOnly(2026, 12, 15));
        var area = new SqlWikiArea(Guid.NewGuid(), "반품", home);
        var settings = new SettingsService(new InMemorySettingsStore
        {
            Current = new AppSettings { Ai = new AiSettings { Wiki = new AiWikiSettings().WithArea(area) } },
        });
        await settings.LoadAsync();
        var tabs = new RecordingTabs();
        var services = new Services(new()
        {
            [typeof(SettingsService)] = settings,
            [typeof(WikiRegisterService)] = new WikiRegisterService(settings, new MyWikiQueriesTests.RecordingGit(), new MyWikiQueriesTests.NoRunner()),
            [typeof(IWikiSqlTabs)] = tabs,
        });

        var window = await MyWikiQueriesCommands.ShowAsync(services);
        try
        {
            Assert.NotNull(window);
            var vm = Assert.IsType<MyWikiQueriesViewModel>(window.DataContext);
            await vm.LoadTask;
            Assert.Equal(area.Id, vm.SelectedArea!.Area.Id);
            Assert.Null(vm.ReIngest); // 등록 흐름이 없으면 다시 정리는 꺼진다

            Assert.True(vm.OpenSql!("반품 건수", "SELECT * FROM TB_RTN_HDR"));
            var opened = Assert.Single(tabs.Opened);
            Assert.Equal(("반품 건수", "SELECT * FROM TB_RTN_HDR"), (opened.Title, opened.Sql));
            Assert.Null(opened.Connection);
            Assert.Empty(opened.Binds);
            Assert.Null(opened.Question);

            Assert.Same(window, await MyWikiQueriesCommands.ShowAsync(services)); // 두 번째는 열린 창을 앞으로
        }
        finally
        {
            window?.Close();
        }

        Assert.Null(await MyWikiQueriesCommands.ShowAsync(new Services([]))); // 닫은 뒤에는 새로 연다(서비스가 없으면 열지 않는다)
    });
}

/// <summary>영어 화면: 창의 글자(단추·머리·안내)와 모델이 만든 글이 영어로 보인다.</summary>
[Collection("UiLanguage")]
[ResetUiLanguage]
public sealed class MyWikiQueriesEnglishTests : IDisposable
{
    private readonly MyWikiQueriesTests _inner = new();

    public void Dispose() => _inner.Dispose();

    [Fact]
    public Task Window_shows_english_texts() => HeadlessHost.Run(async () =>
    {
        var previous = UiText.Current;
        var text = new ShellText(language: "en");
        UiText.Current = text;
        LiteralTranslator.Install(text);
        try
        {
            var rig = await _inner.ReadyAsync();
            var window = new MyWikiQueriesWindow { DataContext = rig.Vm };
            window.Show();
            await Task.Yield();
            LiteralTranslator.Translate(window);
            HeadlessHost.Settle(window);

            Assert.Equal("Open in Editor", window.FindControl<Button>("OpenInEditorButton")!.Content);
            Assert.Equal("Mark reviewed", window.FindControl<Button>("MarkReviewedButton")!.Content);
            Assert.Equal("Re-organize", window.FindControl<Button>("ReIngestButton")!.Content);
            Assert.Equal("Move to another area…", window.FindControl<Button>("MoveButton")!.Content);
            Assert.Equal("Delete…", window.FindControl<Button>("DeleteButton")!.Content);
            Assert.Equal("Auto-register from SQL Files…", window.FindControl<Button>("AutoRegisterButton")!.Content);
            Assert.Equal("Find by question or table", window.FindControl<TextBox>("SearchBox")!.PlaceholderText);
            Assert.Equal("Queries 5", rig.Vm.QueriesTabText);
            Assert.Equal("Wiki pages 2 (concepts 1 · tables 1)", rig.Vm.PagesTabText);
            Assert.Equal("Share to team (0)", rig.Vm.ShareText);
            Assert.Equal(["Personal", "Pending review", "Shared", "Merged", "Unreadable"], rig.Vm.Queries.Select(r => r.StatusText));
            Assert.StartsWith("My Wiki Queries — Area: ", rig.Vm.Title, StringComparison.Ordinal);
            window.Close();
        }
        finally
        {
            UiText.Current = previous;
            LiteralTranslator.Install(new ShellText(language: "ko"));
        }
    });
}

/// <summary>AI 대화 위키 칩 메뉴의 「내 위키 쿼리…」(업무 추가… 다음, 업무가 없으면 꺼짐).</summary>
public sealed class MyWikiQueriesChipMenuTests
{
    private static readonly SqlWikiArea Raw = new(Guid.Parse("a0000000-0000-0000-0000-000000000001"), "원자재", "/areas/raw");

    private sealed class FakeScanner : IWikiFolderScanner
    {
        public WikiFolderScan Scan(string folder) => new(folder, [], ["index.md"]);
    }

    private sealed class NoDialogs : IWikiDialogs
    {
        public Task<string?> PickFolderAsync(CancellationToken ct, string? title = null) => Task.FromResult<string?>(null);

        public Task<WikiMethodChoice?> ChooseMethodAsync(WikiMethodRequest request, CancellationToken ct) => Task.FromResult<WikiMethodChoice?>(null);

        public Task<bool> ConfirmAsync(WikiConsentRequest request, CancellationToken ct) => Task.FromResult(false);

        public Task<string?> RenameAsync(WikiRenameRequest request, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<int?> ChooseTimeoutAsync(int currentSeconds, CancellationToken ct) => Task.FromResult<int?>(null);
    }

    private static AiChatViewModel Make(params SqlWikiArea[] areas)
    {
        var store = new InMemorySettingsStore { Current = new AppSettings { Ai = new AiSettings { Wiki = new AiWikiSettings { Areas = areas } } } };
        var settings = new SettingsService(store);
        settings.LoadAsync().GetAwaiter().GetResult();
        var vm = new AiChatViewModel { SettingsProvider = () => settings.Current.Ai };
        vm.WikiDirectoryExists = _ => true;
        vm.Wiki = new WikiAttachFlow(new FakeScanner(), settings, new NoDialogs());
        vm.RefreshWiki();
        return vm;
    }

    [Fact]
    public async Task My_queries_follows_add_area_and_opens_the_window()
    {
        var vm = Make(Raw);
        var menu = vm.BuildWikiMenu();
        var add = menu.ToList().FindIndex(c => c.Action == WikiMenuAction.AreaAdd);
        var mine = menu[add + 1];
        Assert.Equal(WikiMenuAction.MyQueries, mine.Action);
        Assert.Equal("내 위키 쿼리…", mine.Header);
        Assert.False(mine.IsEnabled); // 화면이 잇지 않았다

        var opened = 0;
        vm.OpenMyQueries = _ =>
        {
            opened++;
            return Task.CompletedTask;
        };
        mine = vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.MyQueries);
        Assert.True(mine.IsEnabled);
        await vm.RunWikiMenuAsync(mine);
        Assert.Equal(1, opened);
    }

    [Fact]
    public void My_queries_is_off_without_areas()
    {
        var vm = Make();
        vm.OpenMyQueries = _ => Task.CompletedTask;
        Assert.False(vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.MyQueries).IsEnabled);
    }
}
