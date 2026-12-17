using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Settings;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Wiki.Register;

/// <summary>개인 위키 파일 작업(검토 완료·지우기·옮기기·올림/합침 표시). 실제 git·claude 는 부르지 않는다.</summary>
public sealed class WikiLibraryOperationsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "oranda-lib-" + Guid.NewGuid().ToString("N"));

    public WikiLibraryOperationsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private sealed class RecordingGit : ILocalGit
    {
        public List<string> Calls { get; } = [];

        public Func<string, bool> CommitOkFor { get; set; } = _ => true;

        public Action? OnIsRepository { get; set; }

        public List<bool> TokensCancelable { get; } = [];

        /// <summary>false 면 SQL 위키 폴더에 .git 이 없는 것처럼.</summary>
        public bool Repository { get; set; } = true;

        /// <summary>주면 기록이 이 글로 실패한다(예: git 없음).</summary>
        public string? CommitFailure { get; set; }

        public Task<bool> IsRepositoryAsync(string folder)
        {
            OnIsRepository?.Invoke();
            return Task.FromResult(Repository);
        }

        public Task<GitOutcome> InitAsync(string folder, CancellationToken ct) => Task.FromResult(new GitOutcome(true, ""));

        public Task<GitOutcome> CommitAllAsync(string folder, string message, string author, CancellationToken ct)
        {
            TokensCancelable.Add(ct.CanBeCanceled);
            lock (Calls) Calls.Add($"{Path.GetFileName(Path.GetDirectoryName(folder))}|{message}|{author}");
            return Task.FromResult(CommitFailure is { } failure ? new GitOutcome(false, failure) : new GitOutcome(CommitOkFor(message), ""));
        }

        public Task<GitOutcome> ResetHardAsync(string folder, CancellationToken ct) => Task.FromResult(new GitOutcome(true, ""));

        public Task<GitOutcome> RestoreAsync(string folder, string relativePath, CancellationToken ct) => Task.FromResult(new GitOutcome(true, ""));

        public Task<string?> UserNameAsync(CancellationToken ct) => Task.FromResult<string?>("tester");
    }

    private sealed class NoRunner : IWikiAgentRunner
    {
        public async IAsyncEnumerable<AiEvent> RunAsync(WikiRunRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            yield return new AiFinal("ok", null, null);
        }
    }

    private (WikiRegisterService Service, RecordingGit Git, SqlWikiArea A, SqlWikiArea B) Make()
    {
        var settings = new SettingsService(new InMemorySettingsStore { Current = new AppSettings { Ai = new AiSettings { Driver = AiDriverKind.ClaudeCode } } });
        settings.LoadAsync().GetAwaiter().GetResult();
        SqlWikiArea Area(string name, byte id)
        {
            var home = Path.Combine(_root, name);
            SqlWikiScaffold.Create(new SqlWikiSetup(name, home, WikiAgentKind.ClaudeCode, WikiMode.Skill, "oracle", ["m26"], null, 600, null), new DateOnly(2026, 12, 15));
            return new SqlWikiArea(new Guid(id, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), name, home);
        }

        var git = new RecordingGit();
        return (new WikiRegisterService(settings, git, new NoRunner()), git, Area("반품", 2), Area("물류", 1));
    }

    private static QueryDocument Doc(string question = "지난달 공장별 반품 건수", QueryStatus status = QueryStatus.Personal, string? team = null) =>
        new(question, "설명", "m26", ["TB_RTN_HDR"], [], [], "tester", new DateOnly(2026, 12, 15), "editor", "oracle", status, "SELECT 1 FROM DUAL", team);

    private static string Put(SqlWikiArea area, QueryDocument doc, string file = "a.md")
    {
        var folder = Path.Combine(area.SqlFolder, "queries", "m26");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, file), QueryDocumentFormat.Write(doc));
        return "queries/m26/" + file;
    }

    private static QueryDocument Load(SqlWikiArea area, string rel) =>
        QueryDocumentFormat.Read(File.ReadAllText(Path.Combine(area.SqlFolder, rel)))!;

    [Fact]
    public async Task Mark_reviewed_turns_pending_review_into_personal_and_commits()
    {
        var (s, git, a, _) = Make();
        var rel = Put(a, Doc(status: QueryStatus.PendingReview));

        var r = await s.MarkReviewedAsync(a, rel, "kim", default);

        Assert.True(r.Ok);
        Assert.Equal(QueryStatus.Personal, Load(a, rel).Status);
        Assert.Contains(git.Calls, c => c.EndsWith("|review: 지난달 공장별 반품 건수|kim", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Delete_removes_the_file_even_when_malformed()
    {
        var (s, git, a, _) = Make();
        var rel = Put(a, Doc());
        File.WriteAllText(Path.Combine(a.SqlFolder, rel), "망가진 파일");

        var r = await s.DeleteAsync(a, rel, "kim", default);

        Assert.True(r.Ok);
        Assert.False(File.Exists(Path.Combine(a.SqlFolder, rel)));
        Assert.Contains(git.Calls, c => c.Contains("|delete: a|kim", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("../x.md")]
    [InlineData("queries/../index.md")]
    [InlineData("index.md")]
    [InlineData("queries/m26/none.md")]
    [InlineData("/etc/passwd")]
    [InlineData("queries\\m26\\a.md")]
    [InlineData("queries/m26/../../index.md")]
    public async Task Bad_paths_fail_without_touching_files(string path)
    {
        var (s, git, a, _) = Make();
        var rel = Put(a, Doc());

        Assert.False((await s.DeleteAsync(a, path, "kim", default)).Ok);
        Assert.False((await s.MarkReviewedAsync(a, path, "kim", default)).Ok);
        Assert.True(File.Exists(Path.Combine(a.SqlFolder, rel)));
        Assert.True(File.Exists(Path.Combine(a.SqlFolder, "index.md")));
        Assert.Empty(git.Calls);
    }

    [Fact]
    public async Task Move_copies_to_target_module_with_unique_name_and_two_commits()
    {
        var (s, git, a, b) = Make();
        var rel = Put(a, Doc());
        Put(b, Doc(), "지난달-공장별-반품-건수.md");
        var origin = QueryOrigin.Of("/src/a.sql", null, "K");
        QueryOrigins.Update(a.SqlFolder, new Dictionary<string, QueryOrigin?> { [rel] = origin });

        var r = await s.MoveAsync(a, b, rel, "kim", default);

        Assert.True(r.Ok);
        Assert.Equal("queries/m26/지난달-공장별-반품-건수-2.md", r.NewRelativePath);
        Assert.False(File.Exists(Path.Combine(a.SqlFolder, rel)));
        Assert.True(File.Exists(Path.Combine(b.SqlFolder, r.NewRelativePath!)));
        Assert.Contains("물류|move: 지난달 공장별 반품 건수 from 반품|kim", git.Calls);
        Assert.Contains("반품|move: 지난달 공장별 반품 건수 to 물류|kim", git.Calls);
        Assert.Empty(QueryOrigins.Read(a.SqlFolder).Queries); // 원본 기록도 따라간다
        Assert.Equal(origin, QueryOrigins.Read(b.SqlFolder).Queries[r.NewRelativePath!]);
    }

    [Fact]
    public async Task Move_resets_shared_status_to_personal_and_clears_team_path()
    {
        var (s, _, a, b) = Make();
        var rel = Put(a, Doc(status: QueryStatus.Shared, team: "contrib/kim/a.md"));

        var r = await s.MoveAsync(a, b, rel, "kim", default);

        var moved = Load(b, r.NewRelativePath!);
        Assert.Equal(QueryStatus.Personal, moved.Status);
        Assert.Null(moved.TeamPath);
    }

    [Fact]
    public async Task Move_to_missing_target_leaves_source()
    {
        var (s, git, a, b) = Make();
        var rel = Put(a, Doc());
        Directory.Delete(b.SqlFolder, recursive: true);

        var r = await s.MoveAsync(a, b, rel, "kim", default);

        Assert.False(r.Ok);
        Assert.Null(r.NewRelativePath);
        Assert.Contains("옮길 업무의 SQL 위키를 찾을 수 없습니다", r.Message);
        Assert.True(File.Exists(Path.Combine(a.SqlFolder, rel)));
        Assert.Empty(git.Calls);
    }

    [Fact]
    public async Task Move_between_areas_sharing_a_folder_is_refused()
    {
        var (s, _, a, _) = Make();
        var rel = Put(a, Doc());
        var twin = new SqlWikiArea(Guid.NewGuid(), "복제", a.Home);

        var r = await s.MoveAsync(a, twin, rel, "kim", default);

        Assert.False(r.Ok);
        Assert.Equal("같은 업무입니다", r.Message);
        Assert.True(File.Exists(Path.Combine(a.SqlFolder, rel)));
    }

    [Fact]
    public async Task Move_removes_the_target_copy_when_the_source_cannot_be_deleted()
    {
        if (OperatingSystem.IsWindows()) return;
        var (s, git, a, b) = Make();
        var rel = Put(a, Doc());
        var folder = Path.Combine(a.SqlFolder, "queries", "m26");
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var r = await s.MoveAsync(a, b, rel, "kim", default);

            Assert.False(r.Ok);
            Assert.Null(r.NewRelativePath);
            Assert.Empty(Directory.GetFiles(Path.Combine(b.SqlFolder, "queries", "m26"), "*.md"));
            Assert.True(File.Exists(Path.Combine(a.SqlFolder, rel)));
            Assert.Empty(git.Calls);
        }
        finally
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task Commits_still_happen_when_cancelled_after_the_file_changed()
    {
        var (s, git, a, _) = Make();
        var rel = Put(a, Doc());
        using var cts = new CancellationTokenSource();
        git.OnIsRepository = cts.Cancel;

        var r = await s.DeleteAsync(a, rel, "kim", cts.Token);

        Assert.True(r.Ok);
        Assert.False(File.Exists(Path.Combine(a.SqlFolder, rel)));
        Assert.Single(git.Calls);
        Assert.All(git.TokensCancelable, c => Assert.False(c));
    }

    [Fact]
    public async Task Mark_restores_earlier_files_when_a_later_write_fails()
    {
        if (OperatingSystem.IsWindows()) return;
        var (s, git, a, _) = Make();
        var r1 = Put(a, Doc("하나"), "one.md");
        var r2 = Put(a, Doc("둘"), "two.md");
        var original = File.ReadAllText(Path.Combine(a.SqlFolder, r1));
        var locked = Path.Combine(a.SqlFolder, r2);
        File.SetUnixFileMode(locked, UnixFileMode.UserRead);
        try
        {
            var r = await s.MarkMergedAsync(a, [r1, r2], "kim", default);

            Assert.False(r.Ok);
            Assert.Equal(original, File.ReadAllText(Path.Combine(a.SqlFolder, r1)));
            Assert.Empty(git.Calls);
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public async Task Move_within_same_area_is_refused()
    {
        var (s, _, a, _) = Make();
        var rel = Put(a, Doc());

        var r = await s.MoveAsync(a, a, rel, "kim", default);

        Assert.False(r.Ok);
        Assert.Equal("같은 업무입니다", r.Message);
        Assert.True(File.Exists(Path.Combine(a.SqlFolder, rel)));
    }

    [Fact]
    public async Task Move_both_directions_at_once_does_not_deadlock()
    {
        var (s, _, a, b) = Make();
        var one = Put(a, Doc("하나"), "one.md");
        var two = Put(b, Doc("둘"), "two.md");

        var all = Task.WhenAll(s.MoveAsync(a, b, one, "kim", default), s.MoveAsync(b, a, two, "kim", default));

        Assert.Same(all, await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(20))));
        Assert.All(await all, r => Assert.True(r.Ok));
    }

    [Fact]
    public async Task Mark_shared_and_merged_set_status_team_path_and_commit_messages()
    {
        var (s, git, a, _) = Make();
        var r1 = Put(a, Doc("하나"), "one.md");
        var r2 = Put(a, Doc("둘"), "two.md");

        var shared = await s.MarkSharedAsync(a, [(r1, "contrib/kim/one.md"), (r2, "contrib/kim/two.md")], "kim", default);

        Assert.True(shared.Ok);
        Assert.Equal(QueryStatus.Shared, Load(a, r1).Status);
        Assert.Equal("contrib/kim/two.md", Load(a, r2).TeamPath);
        Assert.Contains(git.Calls, c => c.EndsWith("|share: 2 queries|kim", StringComparison.Ordinal));

        var merged = await s.MarkMergedAsync(a, [r1], "kim", default);

        Assert.True(merged.Ok);
        Assert.Equal(QueryStatus.Merged, Load(a, r1).Status);
        Assert.Equal("contrib/kim/one.md", Load(a, r1).TeamPath);
        Assert.Contains(git.Calls, c => c.EndsWith("|merged: 1 queries|kim", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Mark_shared_with_an_empty_team_path_writes_no_team_line()
    {
        var (s, _, a, _) = Make();
        var r1 = Put(a, Doc("하나"), "one.md");

        var shared = await s.MarkSharedAsync(a, [(r1, "")], "kim", default);

        Assert.True(shared.Ok);
        Assert.Equal(QueryStatus.Shared, Load(a, r1).Status);
        Assert.Null(Load(a, r1).TeamPath);
        Assert.DoesNotContain("team:", File.ReadAllText(Path.Combine(a.SqlFolder, r1)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_waits_while_the_area_lock_is_held()
    {
        var (s, _, a, _) = Make();
        var rel = Put(a, Doc());
        var runner = new BlockingRunner();
        var settings = new SettingsService(new InMemorySettingsStore { Current = new AppSettings { Ai = new AiSettings { Driver = AiDriverKind.ClaudeCode } } });
        await settings.LoadAsync();
        var service = new WikiRegisterService(settings, new RecordingGit(), runner);

        var ingest = service.IngestAsync(a, [rel], null, default);
        await runner.Started.Task;
        var delete = service.DeleteAsync(a, rel, "kim", default);
        await Task.Delay(150);

        Assert.False(delete.IsCompleted);
        Assert.True(File.Exists(Path.Combine(a.SqlFolder, rel)));
        runner.Release.SetResult();
        await ingest;
        Assert.True((await delete).Ok);
        Assert.False(File.Exists(Path.Combine(a.SqlFolder, rel)));
        _ = s;
    }

    private sealed class BlockingRunner : IWikiAgentRunner
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async IAsyncEnumerable<AiEvent> RunAsync(WikiRunRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            Started.TrySetResult();
            await Release.Task;
            yield return new AiFinal("ok", null, null);
        }
    }

    // ---------- 기록만 못 남긴 것은 실패가 아니다 ----------

    public static TheoryData<string> NoRecordCases => new() { "no-repository", "missing-git" };

    [Theory]
    [MemberData(nameof(NoRecordCases))]
    public async Task Without_git_every_file_operation_succeeds_with_a_note(string reason)
    {
        var (s, git, a, b) = Make();
        if (reason == "no-repository") git.Repository = false;
        else git.CommitFailure = GitMessages.MissingGit;
        const string note = "바꿨습니다. git 이 없어 기록은 남기지 않았습니다";

        var reviewed = await s.MarkReviewedAsync(a, Put(a, Doc(status: QueryStatus.PendingReview), "r.md"), "kim", default);
        var deleted = await s.DeleteAsync(a, Put(a, Doc("지울 것"), "d.md"), "kim", default);
        var moved = await s.MoveAsync(a, b, Put(a, Doc("옮길 것"), "m.md"), "kim", default);
        var shared = await s.MarkSharedAsync(a, [(Put(a, Doc("올릴 것"), "s.md"), "contrib/kim/s.md")], "kim", default);
        var merged = await s.MarkMergedAsync(a, [Put(a, Doc("합칠 것", QueryStatus.Shared, "contrib/kim/x.md"), "x.md")], "kim", default);

        Assert.Equal(new WikiFileOutcome(true, "", note), reviewed);
        Assert.Equal(new WikiFileOutcome(true, "", note), deleted);
        Assert.True(moved.Ok);
        Assert.Equal(note, moved.Note);
        Assert.NotNull(moved.NewRelativePath);
        Assert.Equal(new WikiFileOutcome(true, "", note), shared);
        Assert.Equal(new WikiFileOutcome(true, "", note), merged);
        Assert.Equal(QueryStatus.Personal, Load(a, "queries/m26/r.md").Status);
        Assert.False(File.Exists(Path.Combine(a.SqlFolder, "queries", "m26", "d.md")));
        Assert.True(File.Exists(Path.Combine(b.SqlFolder, moved.NewRelativePath!.Replace('/', Path.DirectorySeparatorChar))));
        Assert.Equal(QueryStatus.Shared, Load(a, "queries/m26/s.md").Status);
        Assert.Equal(QueryStatus.Merged, Load(a, "queries/m26/x.md").Status);
    }

    [Fact]
    public async Task A_failed_git_record_after_the_change_is_a_note_not_a_failure()
    {
        var (s, git, a, _) = Make();
        git.CommitFailure = "fatal: index.lock exists";
        var rel = Put(a, Doc(status: QueryStatus.PendingReview));

        var r = await s.MarkReviewedAsync(a, rel, "kim", default);

        Assert.True(r.Ok);
        Assert.Equal("바꿨으나 git 기록을 남기지 못했습니다: fatal: index.lock exists", r.Note);
        Assert.Equal(QueryStatus.Personal, Load(a, rel).Status);
    }
}
