using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Tests.Features.Ai.Wiki.Register;

/// <summary>등록한 뒤의 원본: 바뀌거나 더해지거나 없어진 쿼리, 다시 생성, 모델 고르기.</summary>
public sealed partial class WikiAutoRegisterTests
{
    private const string EmpSql = "SELECT EMPNO, ENAME, SAL FROM EMP ORDER BY ENAME";
    private const string EmpSqlChanged = "SELECT EMPNO, ENAME, SAL, COMM FROM EMP ORDER BY ENAME";
    private const string DeptSql = "SELECT DEPTNO, DNAME FROM DEPT ORDER BY DNAME";

    private string SourceFolder => Path.Combine(_root, "업무쿼리");

    /// <summary>원본 파일을 쓴다. 다시 읽기가 바뀐 것을 알아보도록 수정 시각을 앞으로 옮긴다.</summary>
    private void Source(string relative, string text)
    {
        var path = Path.Combine(SourceFolder, relative);
        var next = File.Exists(path) ? File.GetLastWriteTimeUtc(path).AddMinutes(1) : new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Put(SourceFolder, relative, text);
        File.SetLastWriteTimeUtc(path, next);
    }

    private async Task<Rig> RegisteredAsync(string relative, string text, bool claude = true)
    {
        var rig = Make(claude);
        Source(relative, text);
        await rig.Vm.AddFolderAsync(SourceFolder);
        await rig.Vm.StartCommand.ExecuteAsync(null);
        rig.Runner.Requests.Clear();
        return rig;
    }

    private static QueryDocument Doc(string file) => QueryDocumentFormat.Read(File.ReadAllText(file))!;

    private static List<string> Fills(Rig rig) => [.. rig.Runner.Requests.Where(r => r.Profile == WikiToolProfile.ReadOnly).Select(r => r.Prompt)];

    [Fact]
    public async Task Changed_source_updates_the_registered_query_in_place()
    {
        var rig = await RegisteredAsync("조업/a.sql", EmpSql + ";");
        var file = Assert.Single(SavedFiles(rig));
        File.WriteAllText(file, QueryDocumentFormat.Write(Doc(file) with { Status = QueryStatus.Merged, TeamPath = "contrib/a.md", Author = "other" }));
        rig.Runner.Question = "사원별 급여와 수당";
        Source("조업/a.sql", EmpSqlChanged + ";");

        await rig.Vm.ReadAgainCommand.ExecuteAsync(null);

        var item = Assert.Single(rig.Vm.Items);
        Assert.Equal((null, "바뀜"), (item.Skip, item.State));
        Assert.Equal("처리할 쿼리 1건 · AI 실행 약 2번 · 새 쿼리 0 · 바뀜 1 · 다시 생성 0", rig.Vm.Stage);

        await rig.Vm.StartCommand.ExecuteAsync(null);

        Assert.Equal(file, Assert.Single(SavedFiles(rig))); // 새 파일을 만들지 않는다
        var doc = Doc(file);
        Assert.Equal((EmpSqlChanged, "사원별 급여와 수당", QueryStatus.PendingReview, null), (doc.Sql, doc.Question, doc.Status, doc.TeamPath));
        Assert.Equal(("other", new DateOnly(2026, 12, 15)), (doc.Author, doc.Created));
        Assert.Equal("바뀐 내용으로 고침", item.State);
        Assert.Contains("저장한 것 가운데 바뀐 쿼리 1건 · 다시 생성 0건", rig.Vm.Summary, StringComparison.Ordinal);
        Assert.Contains("공장별 반품 건수 · 확정 건만", Assert.Single(Fills(rig)), StringComparison.Ordinal); // 앞의 질문·설명을 참고로 준다
        Assert.Equal(1, QueryCount(Assert.Single(Ingests(rig))));
        Assert.Contains("commit:update: 사원별 급여와 수당", rig.Git.Calls);

        // 한 번 고친 뒤에는 같은 쿼리다.
        var again = NewVm(rig, new FakeTables());
        await again.AddFolderAsync(SourceFolder);
        Assert.Equal("이미 있음", Assert.Single(again.Items).Skip);
        Assert.False(again.StartCommand.CanExecute(null));
    }

    /// <summary>macOS 파인더가 만든 한글 이름은 풀어 쓴 글자(NFD)로 온다. 적어 둔 원본은 모아 쓴 글자(NFC)다.</summary>
    [Fact]
    public async Task Decomposed_hangul_names_are_the_same_folder_and_file()
    {
        var folder = Path.Combine(_root, "조업쿼리".Normalize(System.Text.NormalizationForm.FormD));
        var name = "한글.sql".Normalize(System.Text.NormalizationForm.FormD);
        Put(folder, name, EmpSql + ";");
        var rig = Make();
        await rig.Vm.AddFolderAsync(folder);
        await rig.Vm.StartCommand.ExecuteAsync(null);
        Put(folder, name, EmpSqlChanged + ";");
        File.SetLastWriteTimeUtc(Path.Combine(folder, name), DateTime.UtcNow.AddMinutes(5));

        await rig.Vm.ReadAgainCommand.ExecuteAsync(null);

        Assert.Equal("바뀜", Assert.Single(rig.Vm.Items).State); // 한 번만 읽고 바뀐 것으로 안다
        Assert.Equal(1, Assert.Single(rig.Vm.Sources).Count);
        await rig.Vm.AddFolderAsync(folder.Normalize());
        Assert.Single(rig.Vm.Items);
    }

    [Fact]
    public async Task Only_the_added_query_is_registered_when_the_folder_is_read_again()
    {
        var rig = await RegisteredAsync("a.sql", EmpSql + ";");
        Source("a.sql", EmpSql + ";\n" + DeptSql + ";");
        Source("b.sql", "SELECT SYSDATE FROM DUAL;");

        await rig.Vm.ReadAgainCommand.ExecuteAsync(null);

        Assert.Equal(["이미 있음", "", ""], rig.Vm.Items.Select(i => i.State));
        Assert.Equal(3, Assert.Single(rig.Vm.Sources).Count);
        await rig.Vm.StartCommand.ExecuteAsync(null);
        Assert.Equal(3, SavedFiles(rig).Length);
        Assert.Equal(2, Fills(rig).Count);
    }

    [Fact]
    public async Task Query_removed_from_the_source_is_reported_and_kept()
    {
        var rig = await RegisteredAsync("a.sql", EmpSql + ";\n" + DeptSql + ";");
        Source("b.sql", "SELECT SYSDATE FROM DUAL;");
        Source("a.sql", EmpSql + ";");

        await rig.Vm.ReadAgainCommand.ExecuteAsync(null);

        Assert.Equal(["이미 있음", "", "원본에서 없어짐 · 위키에는 남아 있음"], rig.Vm.Items.Select(i => i.State));
        await rig.Vm.StartCommand.ExecuteAsync(null);
        Assert.Equal(3, SavedFiles(rig).Length);
        Assert.Contains("원본에서 없어진 쿼리 1건은 위키에 남아 있습니다", rig.Vm.Summary, StringComparison.Ordinal);
        Assert.Contains("저장 1건 · 건너뜀 1건 · 실패 0건", rig.Vm.Summary, StringComparison.Ordinal); // 없어진 것은 건너뜀으로 세지 않는다
    }

    [Fact]
    public async Task Query_of_a_deleted_file_is_reported()
    {
        var rig = await RegisteredAsync("old.sql", EmpSql + ";");
        Source("b.sql", DeptSql + ";");
        File.Delete(Path.Combine(SourceFolder, "old.sql"));

        var vm = NewVm(rig, new FakeTables());
        await vm.OpenAsync();
        await vm.ReadAgainCommand.ExecuteAsync(null); // 새 창도 전에 등록한 폴더를 안다

        Assert.Equal(["", "원본에서 없어짐 · 위키에는 남아 있음"], vm.Items.Select(i => i.State));
        Assert.StartsWith("old.sql", vm.Items[1].Origin, StringComparison.Ordinal); // 다른 줄처럼 폴더 기준 경로
    }

    [Fact]
    public async Task Query_registered_before_origins_were_kept_gets_one_without_ai()
    {
        var rig = await RegisteredAsync("a.sql", EmpSql + ";");
        File.Delete(Path.Combine(rig.Area.SqlFolder, ".oranda", "origins.json")); // 옛 판에서 등록한 것과 같다
        var vm = NewVm(rig, new FakeTables());
        await vm.AddFolderAsync(SourceFolder);

        Assert.Equal("원본 위치를 적을 쿼리 1건", vm.Stage);
        await vm.StartCommand.ExecuteAsync(null);

        Assert.Empty(rig.Runner.Requests);
        Assert.Contains("commit:origin: 1 queries", rig.Git.Calls);
        Source("a.sql", EmpSqlChanged + ";");
        await vm.ReadAgainCommand.ExecuteAsync(null);
        Assert.Equal("바뀜", Assert.Single(vm.Items).State);
    }

    [Fact]
    public async Task Changed_query_without_ai_keeps_the_former_question()
    {
        var rig = await RegisteredAsync("a.sql", EmpSql + ";");
        var file = Assert.Single(SavedFiles(rig));
        rig.Runner.BadAnswer = true;
        Source("a.sql", EmpSqlChanged + ";");

        await rig.Vm.ReadAgainCommand.ExecuteAsync(null);
        await rig.Vm.StartCommand.ExecuteAsync(null);

        Assert.Equal((EmpSqlChanged, "공장별 반품 건수"), (Doc(file).Sql, Doc(file).Question));
    }

    [Fact]
    public async Task Regenerate_rewrites_only_queries_waiting_for_review()
    {
        var rig = await RegisteredAsync("a.sql", EmpSql + ";\n" + DeptSql + ";");
        var emp = SavedFiles(rig).Single(f => Doc(f).Sql == EmpSql);
        var dept = SavedFiles(rig).Single(f => Doc(f).Sql == DeptSql);
        File.WriteAllText(dept, QueryDocumentFormat.Write(Doc(dept) with { Status = QueryStatus.Personal, Question = "사람이 고친 질문" }));
        rig.Runner.Question = "사원 급여 목록";
        var vm = NewVm(rig, new FakeTables());
        await vm.AddFolderAsync(SourceFolder);
        Assert.False(vm.StartCommand.CanExecute(null));

        vm.Regenerate = true;

        Assert.Equal(["다시 생성", "이미 있음 · 검토함"], vm.Items.Select(i => i.State));
        await vm.StartCommand.ExecuteAsync(null);

        Assert.Equal(("사원 급여 목록", EmpSql, QueryStatus.PendingReview), (Doc(emp).Question, Doc(emp).Sql, Doc(emp).Status));
        Assert.Equal("사람이 고친 질문", Doc(dept).Question);
        Assert.DoesNotContain("공장별 반품 건수", Assert.Single(Fills(rig)), StringComparison.Ordinal); // 앞의 글에 끌려가지 않게 한다
        Assert.Equal("다시 생성함", vm.Items[0].State);
        Assert.False(vm.Regenerate); // 다 했으면 꺼진다
        Assert.False(vm.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task Query_reviewed_while_ai_writes_is_left_alone()
    {
        var rig = await RegisteredAsync("a.sql", EmpSql + ";");
        var file = Assert.Single(SavedFiles(rig));
        var vm = NewVm(rig, new FakeTables());
        await vm.AddFolderAsync(SourceFolder);
        vm.Regenerate = true;
        File.WriteAllText(file, QueryDocumentFormat.Write(Doc(file) with { Status = QueryStatus.Personal, Question = "사람이 고친 질문" }));

        await vm.StartCommand.ExecuteAsync(null);

        Assert.Equal((QueryStatus.Personal, "사람이 고친 질문"), (Doc(file).Status, Doc(file).Question));
    }

    [Fact]
    public async Task The_model_on_the_screen_is_used_even_when_another_window_chose_a_different_one()
    {
        var rig = Make();
        var vm = (await rig.Flow.CreateAutoRegisterAsync(Conn, rig.Area, null, CancellationToken.None))!;
        vm.AddFiles([Sql("a.sql", EmpSql + ";")]);
        var other = rig.Flow.CreateModelChoice();
        other.Text = "claude-haiku-5-5";
        await other.SaveAsync(CancellationToken.None);

        await vm.StartCommand.ExecuteAsync(null);

        Assert.All(rig.Runner.Requests, r => Assert.Null(r.Model)); // 이 창은 비어 있다 = 설정의 모델
        Assert.NotEmpty(rig.Runner.Requests);
    }

    [Fact]
    public async Task Regenerate_without_an_answer_leaves_the_query_as_it_was()
    {
        var rig = await RegisteredAsync("a.sql", EmpSql + ";");
        var before = File.ReadAllText(Assert.Single(SavedFiles(rig)));
        rig.Runner.BadAnswer = true;

        rig.Vm.Regenerate = true; // 이 창에서 방금 저장한 것도 된다
        await rig.Vm.StartCommand.ExecuteAsync(null);

        Assert.Equal(before, File.ReadAllText(Assert.Single(SavedFiles(rig))));
        Assert.Equal("AI 가 채우지 못했습니다", Assert.Single(rig.Vm.Items).State);
        Assert.Empty(Ingests(rig));
        Assert.True(rig.Vm.Regenerate); // 남은 것이 있다
    }

    [Fact]
    public async Task Chosen_model_is_saved_and_used_for_the_fill_and_the_ingest()
    {
        var rig = Make();
        rig.Vm.AddFiles([Sql("a.sql", EmpSql + ";")]);
        var vm = (await rig.Flow.CreateAutoRegisterAsync(Conn, rig.Area, null, CancellationToken.None))!;
        vm.AddFiles([Sql("a.sql", EmpSql + ";")]);

        vm.Model.Text = "--verbose";
        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.NotEmpty(vm.Model.Error);
        vm.Model.Text = " claude-sonnet-5-5 ";
        Assert.True(vm.StartCommand.CanExecute(null));
        await vm.StartCommand.ExecuteAsync(null);

        Assert.Equal("claude-sonnet-5-5", rig.Settings.Current.Ai.Wiki.RegisterModel);
        Assert.Equal(["claude-sonnet-5-5", "claude-sonnet-5-5"], rig.Runner.Requests.Select(r => r.Model));
        var next = (await rig.Flow.CreateAutoRegisterAsync(Conn, rig.Area, null, CancellationToken.None))!;
        Assert.Equal("claude-sonnet-5-5", next.Model.Text);
        Assert.Contains("claude-sonnet-5-5", next.Model.Models);

        next.Model.Text = "";
        await next.Model.SaveAsync(CancellationToken.None);
        Assert.Null(rig.Settings.Current.Ai.Wiki.RegisterModel); // 비우면 설정의 모델
    }

    // ---- 짧은 쿼리 ----

    /// <summary>코드 11줄(빈 줄·주석 줄은 세지 않는다).</summary>
    private const string LongSql = """
        -- 부서별 급여
        SELECT D.DEPTNO
             , D.DNAME
             , COUNT(*) AS CNT

             , SUM(E.SAL) AS SAL
             , MAX(E.SAL) AS TOP_SAL
          FROM EMP E
          JOIN DEPT D
            ON D.DEPTNO = E.DEPTNO
         WHERE E.SAL > 0
         GROUP BY D.DEPTNO, D.DNAME
         ORDER BY D.DEPTNO
        """;

    [Fact]
    public async Task Queries_of_ten_code_lines_or_fewer_are_listed_but_never_sent_to_the_ai()
    {
        var rig = Make(shortMax: 10);
        Source("조업/a.sql", EmpSql + ";\n" + LongSql + ";\n");

        await rig.Vm.AddFolderAsync(SourceFolder);

        Assert.Equal(["10줄 이하 · 분석 안 함", null], rig.Vm.Items.Select(i => i.Skip));
        Assert.Contains("처리할 쿼리 1건", rig.Vm.Stage);

        await rig.Vm.StartCommand.ExecuteAsync(null);

        Assert.Contains("GROUP BY D.DEPTNO, D.DNAME", Doc(Assert.Single(SavedFiles(rig))).Sql, StringComparison.Ordinal);
        Assert.Single(Fills(rig));
        Assert.DoesNotContain(Fills(rig), prompt => prompt.Contains("ORDER BY ENAME", StringComparison.Ordinal));
        Assert.Equal("10줄 이하 · 분석 안 함", rig.Vm.Items[0].State);
    }

    [Fact]
    public async Task Short_changed_or_regenerated_queries_are_left_as_they_are()
    {
        var rig = await RegisteredAsync("조업/a.sql", EmpSql + ";"); // 규칙 없이 등록해 둔 짧은 쿼리
        var file = Assert.Single(SavedFiles(rig));
        rig.Vm.ShortMax = 10;
        rig.Vm.Regenerate = true;

        await rig.Vm.ReadAgainCommand.ExecuteAsync(null);
        Assert.Equal("10줄 이하 · 분석 안 함", Assert.Single(rig.Vm.Items).Skip); // 검토 대기여도 다시 생성하지 않는다

        Source("조업/a.sql", EmpSqlChanged + ";");
        await rig.Vm.ReadAgainCommand.ExecuteAsync(null);
        Assert.Equal("10줄 이하 · 분석 안 함", Assert.Single(rig.Vm.Items).Skip); // 바뀌었어도 고치지 않는다
        Assert.False(rig.Vm.StartCommand.CanExecute(null));
        Assert.Empty(rig.Runner.Requests);
        Assert.Equal(EmpSql, Doc(file).Sql);
    }
}
