using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Oranda.App.Features.Ai.Wiki;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Connection;
using Oranda.Core.Metadata;
using Oranda.Core.Settings;
using Oranda.Core.Storage;
using Oranda.Language.Ai.Wiki.Register;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Wiki.Register;

/// <summary>「SQL 파일로 자동 등록…」: 파일·탭을 문장으로 나눠 채우고 「검토 대기」로 저장한 뒤 넣기 한 번. 실제 git·claude·DB 는 부르지 않는다.</summary>
public sealed partial class WikiAutoRegisterTests : IDisposable
{
    private static readonly Guid Conn = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private static readonly string[] ControlNames = ["AddFilesButton", "AddTabsButton", "SourcesList", "ItemsList", "ProgressText", "SummaryText", "StartButton", "CancelRunButton", "AddFolderButton", "IncludeTablesCheck", "StageText"];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "oranda-autoreg-" + Guid.NewGuid().ToString("N"));

    public WikiAutoRegisterTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public async Task Splits_files_into_statements()
    {
        var rig = Make();
        var file = Sql("a.sql", "SELECT * FROM EMP;\n\nSELECT * FROM DEPT WHERE DEPTNO = 10;\n");
        rig.Vm.PickFiles = _ => Task.FromResult<IReadOnlyList<string>>([file]);

        await rig.Vm.AddFilesCommand.ExecuteAsync(null);

        Assert.Equal(file, Assert.Single(rig.Vm.Sources).Label);
        Assert.Equal(2, rig.Vm.Items.Count);
        Assert.Equal("SELECT * FROM EMP", rig.Vm.Items[0].Sql);
        Assert.Equal("SELECT * FROM DEPT WHERE DEPTNO = 10", rig.Vm.Items[1].Sql);
        Assert.All(rig.Vm.Items, i => Assert.Null(i.Skip));
        Assert.True(rig.Vm.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task Splits_tabs_and_drops_sqlplus_and_blank_statements()
    {
        var rig = Make();
        rig.Vm.ReadTabs = () => [new WikiAutoRegisterTab(Guid.NewGuid(), "탭1", "SET SERVEROUTPUT ON\nSELECT * FROM EMP;\n;\nSELECT * FROM DEPT;", Conn)];

        await rig.Vm.AddTabsCommand.ExecuteAsync(null);

        Assert.Equal("탭1", Assert.Single(rig.Vm.Sources).Label);
        Assert.Equal(["SELECT * FROM EMP", "SELECT * FROM DEPT"], rig.Vm.Items.Select(i => i.Sql));
    }

    [Fact]
    public async Task Tabs_of_other_connections_are_left_out()
    {
        var rig = Make(); // 개발 접속 창
        var production = Guid.NewGuid();
        var accessOff = Guid.NewGuid();
        rig.Vm.ReadTabs = () =>
        [
            new WikiAutoRegisterTab(Guid.NewGuid(), "운영", "SELECT * FROM TB_RTN_HDR WHERE USE_YN = 'Y'", production),
            new WikiAutoRegisterTab(Guid.NewGuid(), "AI 끔", "SELECT * FROM EMP", accessOff),
            new WikiAutoRegisterTab(Guid.NewGuid(), "접속 없음", "SELECT * FROM DUAL", null),
            new WikiAutoRegisterTab(Guid.NewGuid(), "개발", "SELECT * FROM DEPT", Conn),
        ];

        await rig.Vm.AddTabsCommand.ExecuteAsync(null);

        Assert.Equal(["개발"], rig.Vm.Sources.Select(s => s.Label));
        Assert.Equal(["SELECT * FROM DEPT"], rig.Vm.Items.Select(i => i.Sql));
        Assert.Equal("다른 접속의 탭 3개는 뺐습니다", rig.Vm.Summary);
    }

    [Fact]
    public async Task Window_without_connection_takes_only_tabs_without_connection()
    {
        var rig = Make();
        var vm = new WikiAutoRegisterViewModel(rig.Area, new SqlWikiConfig(1, "karpathy", "반품", ["m26"], "oracle", null, 600), "tester", new DateOnly(2026, 12, 15), false)
        {
            ShortMax = 0,
            ReadTabs = () =>
            [
                new WikiAutoRegisterTab(Guid.NewGuid(), "개발", "SELECT * FROM DEPT", Conn),
                new WikiAutoRegisterTab(Guid.NewGuid(), "접속 없음", "SELECT * FROM EMP", null),
            ],
        };

        await vm.AddTabsCommand.ExecuteAsync(null);

        Assert.Equal(["SELECT * FROM EMP"], vm.Items.Select(i => i.Sql));
        Assert.Equal("다른 접속의 탭 1개는 뺐습니다", vm.Summary);
    }

    [Fact]
    public async Task Saves_only_queries()
    {
        var rig = Make(claude: false);
        rig.Vm.AddFiles([Sql("mixed.sql", """
            INSERT INTO EMP (EMPNO) VALUES (7999);
            CREATE TABLE TB_TMP (A NUMBER);
            BEGIN
              UPDATE EMP SET SAL = SAL * 1.1;
              COMMIT;
            END;
            /
            DECLARE
              N NUMBER;
            BEGIN
              SELECT COUNT(*) INTO N FROM EMP;
            END;
            /
            /* 부서별 인원 */ SELECT /*+ INDEX(E) */ DEPTNO, COUNT(*) FROM EMP E GROUP BY DEPTNO;
            -- 공통 식
            WITH X AS (SELECT 1 AS N FROM DUAL) SELECT * FROM X;
            """)]);

        Assert.Equal(6, rig.Vm.Items.Count);
        Assert.Equal(4, rig.Vm.Items.Count(i => i.Skip == "쿼리 아님"));

        await rig.Vm.RunAsync(CancellationToken.None);

        var saved = SavedFiles(rig).Select(f => QueryDocumentFormat.Read(File.ReadAllText(f))!.Sql).OrderBy(s => s, StringComparer.Ordinal).ToList();
        Assert.Equal(2, saved.Count);
        Assert.Contains(saved, s => s.Contains("GROUP BY DEPTNO", StringComparison.Ordinal));
        Assert.Contains(saved, s => s.StartsWith("-- 공통 식", StringComparison.Ordinal) || s.Contains("WITH X AS", StringComparison.Ordinal));
        Assert.Equal("2/2", rig.Vm.Progress);
    }

    [Fact]
    public async Task Has_no_cap_and_ingests_every_ten()
    {
        var rig = Make();
        rig.Vm.AddFiles([Sql("many.sql", "INSERT INTO EMP (EMPNO) VALUES (1);\n" + Many(63))]);
        Assert.Equal(63, rig.Vm.Items.Count(i => i.Skip is null));
        Assert.Equal("처리할 쿼리 63건 · AI 실행 약 70번", rig.Vm.Stage);

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Equal(63, SavedFiles(rig).Length);
        Assert.Equal("63/63", rig.Vm.Progress);
        var ingests = Ingests(rig);
        Assert.Equal([10, 10, 10, 10, 10, 10, 3], ingests.Select(QueryCount));
        Assert.Contains(rig.Vm.Items[^1].SavedPath!, ingests[^1].Prompt, StringComparison.Ordinal);
        Assert.Equal(1, rig.Vm.Summary.Split(WikiText.L(RegisterText.IngestDone)).Length - 1);
        Assert.Empty(PendingIngest.Read(rig.Area.SqlFolder));
        Assert.False(rig.Vm.StartCommand.CanExecute(null));
        Assert.Equal("", rig.Vm.Stage);
    }

    [Fact]
    public async Task Skips_existing_sql()
    {
        var rig = Make();
        var folder = Path.Combine(rig.Area.SqlFolder, "queries", "m26");
        Directory.CreateDirectory(folder);
        var existing = new QueryDocument("사원 전체", null, "m26", ["EMP"], [], [], "tester", new DateOnly(2026, 12, 1), "editor", "oracle", QueryStatus.Personal, "select *\n  from emp");
        File.WriteAllText(Path.Combine(folder, "사원-전체.md"), QueryDocumentFormat.Write(existing));

        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP;")]);
        var item = Assert.Single(rig.Vm.Items);
        Assert.Equal("이미 있음", item.Skip);
        Assert.Equal("원본 위치를 적을 쿼리 1건", rig.Vm.Stage); // 다음에 바뀐 것을 알아보게 한다

        await rig.Vm.StartCommand.ExecuteAsync(null);

        Assert.False(rig.Vm.StartCommand.CanExecute(null));
        Assert.DoesNotContain(rig.Git.Calls, c => c.StartsWith("commit:register: ", StringComparison.Ordinal));
        Assert.Empty(rig.Runner.Requests);
        Assert.Single(SavedFiles(rig));
    }

    [Fact]
    public void Skips_sql_already_saved_with_binds_and_repeated_statements()
    {
        var rig = Make(claude: false);
        var folder = Path.Combine(rig.Area.SqlFolder, "queries", "m26");
        Directory.CreateDirectory(folder);
        var bound = new QueryDocument("공장별 반품", null, "m26", ["TB_RTN_HDR"], [new QueryBind("PLANT_CD", "VARCHAR2")], [], "tester", new DateOnly(2026, 12, 1),
            "editor", "oracle", QueryStatus.PendingReview, "SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = :PLANT_CD");
        File.WriteAllText(Path.Combine(folder, "공장별-반품.md"), QueryDocumentFormat.Write(bound));

        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'P100';\nSELECT * FROM DEPT;\nselect *  from dept;")]);

        Assert.Equal(["이미 있음", null, "이미 있음"], rig.Vm.Items.Select(i => i.Skip));
    }

    [Fact]
    public async Task Saves_pending_review_and_ingests_once()
    {
        var rig = Make();
        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP;\nSELECT * FROM DEPT;\nSELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'P100';")]);

        await rig.Vm.RunAsync(CancellationToken.None);

        var files = SavedFiles(rig);
        Assert.Equal(3, files.Length);
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            Assert.Contains("status: pending-review", text, StringComparison.Ordinal);
            var doc = QueryDocumentFormat.Read(text)!;
            Assert.Equal(QueryStatus.PendingReview, doc.Status);
            Assert.Equal("공장별 반품 건수", doc.Question); // AI 가 채운 질문
            Assert.Equal("m26", doc.Module);
            Assert.Equal("확정 건만", doc.Description);
            Assert.Equal(["반품"], doc.Concepts);
            Assert.Equal("tester", doc.Author);
            Assert.Equal("editor", doc.Source);
            Assert.Equal("oracle", doc.Db);
        }

        Assert.Equal(3, rig.Runner.Requests.Count(r => r.Profile == WikiToolProfile.ReadOnly));
        var ingest = Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest);
        Assert.All(rig.Vm.Items, i => Assert.Contains(i.SavedPath!, ingest.Prompt, StringComparison.Ordinal));
        Assert.Equal(3, rig.Vm.Items.Select(i => i.SavedPath).Distinct().Count());
        Assert.Equal(3, rig.Git.Calls.Count(c => c.StartsWith("commit:register: ", StringComparison.Ordinal)));
        Assert.Contains(":PLANT_CD", File.ReadAllText(files.Single(f => File.ReadAllText(f).Contains("TB_RTN_HDR", StringComparison.Ordinal))), StringComparison.Ordinal);
        Assert.Equal("3/3", rig.Vm.Progress);
        Assert.False(rig.Vm.IsRunning);
        Assert.Contains(WikiText.L(RegisterText.IngestDone), rig.Vm.Summary, StringComparison.Ordinal);
        Assert.False(rig.Vm.StartCommand.CanExecute(null)); // 남은 것이 없다
        Assert.Equal(0, rig.Consent.Confirms); // 확인해 둔 위키는 묻지 않는다
    }

    [Fact]
    public async Task Unusable_answer_still_saves_with_placeholder_question()
    {
        var rig = Make();
        rig.Runner.BadAnswer = true;
        rig.Vm.AddFiles([Sql("a.sql", "SELECT   EMPNO,\n       ENAME\n  FROM EMP\n WHERE DEPTNO = 10\n   AND JOB = 'CLERK'")]);

        await rig.Vm.RunAsync(CancellationToken.None);

        var doc = QueryDocumentFormat.Read(File.ReadAllText(Assert.Single(SavedFiles(rig))))!;
        Assert.Equal("검토 필요: SELECT EMPNO, ENAME FROM EMP WHERE DEPTN", doc.Question); // 앞 40자, 공백 하나로
        Assert.Equal("m26", doc.Module); // 설정의 첫 모듈
        Assert.Equal(QueryStatus.PendingReview, doc.Status);
        Assert.Single(Ingests(rig));
    }

    // ---- 실패·이어하기(설계 2026-12-16 결정 4·5) ----

    [Fact]
    public async Task Failed_run_leaves_the_query_for_the_next_start()
    {
        var rig = Make();
        rig.Runner.FailFillOn = n => n == 1;
        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP;")]);

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Empty(SavedFiles(rig)); // 자리 질문으로 굳히지 않는다
        Assert.Equal("AI 실행 실패: boom · 다음 「시작」 에서 다시 합니다", rig.Vm.Items[0].State);
        Assert.Contains("실패 1건", rig.Vm.Summary, StringComparison.Ordinal);
        Assert.True(rig.Vm.StartCommand.CanExecute(null));

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Single(SavedFiles(rig));
        Assert.Equal("저장함", rig.Vm.Items[0].State);
    }

    [Fact]
    public async Task Stops_after_three_failures_in_a_row_and_keeps_what_was_saved()
    {
        var rig = Make(parallel: 1);
        rig.Runner.FailFillOn = n => n >= 3;
        rig.Vm.AddFiles([Sql("many.sql", Many(30))]);

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Equal(2, SavedFiles(rig).Length);
        Assert.Equal("5/30", rig.Vm.Progress);
        Assert.Equal(2, QueryCount(Assert.Single(Ingests(rig)))); // 저장한 둘은 정리한다
        Assert.InRange(rig.Runner.Requests.Count(r => r.Profile == WikiToolProfile.ReadOnly), 5, 6); // 나머지 25건에 AI 를 쓰지 않는다
        Assert.Contains("AI 실행이 잇달아 3번 실패해 멈췄습니다", rig.Vm.Summary, StringComparison.Ordinal);
        Assert.Contains("boom", rig.Vm.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain(WikiText.L(RegisterText.Cancelled), rig.Vm.Summary, StringComparison.Ordinal);
        Assert.Equal(28, rig.Vm.Items.Count(i => i.IsPending));
        Assert.DoesNotContain(rig.Vm.Items, i => i.Status == WikiText.L(AutoRegisterText.Filling));
    }

    [Fact]
    public async Task A_success_between_failures_resets_the_count()
    {
        var rig = Make(parallel: 1);
        rig.Runner.FailFillOn = n => n % 3 != 0; // 실패 둘, 성공 하나
        rig.Vm.AddFiles([Sql("many.sql", Many(12))]);

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Equal("12/12", rig.Vm.Progress);
        Assert.Equal(4, SavedFiles(rig).Length);
    }

    [Fact]
    public async Task Failed_ingest_is_resumed_by_the_next_start_even_in_a_new_window()
    {
        var rig = Make();
        rig.Runner.FailIngest = true;
        rig.Vm.AddFiles([Sql("many.sql", Many(35))]);

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Equal(20, SavedFiles(rig).Length); // 정리가 잇달아 두 번 실패하면 멈춘다
        Assert.Contains("개인 위키 정리가 잇달아 2번 실패해 멈췄습니다", rig.Vm.Summary, StringComparison.Ordinal);
        Assert.Equal(20, PendingIngest.Read(rig.Area.SqlFolder).Count);
        Assert.Equal(20, rig.Vm.Leftover);

        rig.Runner.FailIngest = false;
        rig.Runner.Requests.Clear();
        var next = (await rig.Flow.CreateAutoRegisterAsync(Conn, CancellationToken.None))!;
        await next.OpenAsync();
        Assert.Equal("지난번에 정리하지 못한 쿼리 20건을 이어서 정리합니다", next.Stage);
        Assert.True(next.StartCommand.CanExecute(null));

        await next.RunAsync(CancellationToken.None);

        Assert.Equal([5, 5, 5, 5], Ingests(rig).Select(QueryCount)); // 한 번 실패한 것들이라 작게 나눈다
        Assert.DoesNotContain(rig.Runner.Requests, r => r.Profile == WikiToolProfile.ReadOnly);
        Assert.Empty(PendingIngest.Read(rig.Area.SqlFolder));
        Assert.False(next.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task Statements_that_always_fail_do_not_block_the_rest()
    {
        var rig = Make(parallel: 1);
        rig.Runner.FailFillOn = _ => true;
        rig.Vm.AddFiles([Sql("many.sql", Many(6))]);
        await rig.Vm.RunAsync(CancellationToken.None);
        Assert.Empty(SavedFiles(rig)); // 앞의 셋이 실패해 멈췄다

        rig.Runner.Requests.Clear();
        rig.Runner.FailFillOn = n => n > 6; // 3번(앞 실행) + 다음 셋은 성공, 앞의 셋은 또 실패
        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Equal(["SELECT 4 AS N4 FROM DUAL", "SELECT 5 AS N5 FROM DUAL", "SELECT 6 AS N6 FROM DUAL"], rig.Vm.Items.Where(i => i.SavedPath is not null).Select(i => i.Sql));
    }

    [Fact]
    public async Task Leftovers_that_fail_again_do_not_block_new_queries()
    {
        var rig = Make();
        rig.Runner.FailIngest = true;
        rig.Vm.AddFiles([Sql("a.sql", Many(20))]);
        await rig.Vm.RunAsync(CancellationToken.None);
        var before = PendingIngest.Read(rig.Area.SqlFolder);
        Assert.Equal(20, before.Count);

        rig.Runner.Requests.Clear();
        var ingests = 0;
        rig.Runner.OnIngest = () => rig.Runner.FailIngest = ++ingests <= 2; // 남은 것 두 묶음이 또 실패하고 새 쿼리의 정리는 된다
        rig.Vm.AddFiles([Sql("b.sql", "SELECT * FROM EMP;")]);
        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Equal([5, 5, 1], Ingests(rig).Select(QueryCount));
        Assert.NotNull(rig.Vm.Items[^1].SavedPath);
        Assert.Equal([.. before.Skip(10), .. before.Take(10)], PendingIngest.Read(rig.Area.SqlFolder)); // 다음에는 아직 안 해 본 것부터
        Assert.DoesNotContain("멈췄습니다", rig.Vm.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_window_does_not_ingest_what_the_first_one_just_finished()
    {
        var rig = Make();
        rig.Runner.FailIngest = true;
        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP;")]);
        await rig.Vm.RunAsync(CancellationToken.None);
        rig.Runner.FailIngest = false;
        rig.Runner.Requests.Clear();

        var second = (await rig.Flow.CreateAutoRegisterAsync(Conn, CancellationToken.None))!;
        await second.OpenAsync();
        Assert.Equal(1, second.Leftover);
        Task? other = null;
        rig.Runner.OnIngest = () =>
        {
            rig.Runner.OnIngest = null;
            other = second.RunAsync(CancellationToken.None); // 첫 창의 정리가 도는 동안 시작한다
        };
        await rig.Vm.RunAsync(CancellationToken.None);
        await other!;

        Assert.Single(Ingests(rig));
        Assert.Empty(PendingIngest.Read(rig.Area.SqlFolder));
    }

    [Fact]
    public async Task Queries_with_values_are_not_queued_for_a_masking_connection()
    {
        var rig = Make(maskSetting: true);
        rig.Runner.FailIngest = true;
        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP WHERE USE_YN = 'Y';\nSELECT * FROM DEPT;")]);

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Equal([rig.Vm.Items[1].SavedPath!], PendingIngest.Read(rig.Area.SqlFolder));
        Assert.Equal(1, rig.Vm.Leftover);
    }

    [Fact]
    public async Task Without_a_repository_nothing_is_queued()
    {
        var rig = Make();
        rig.Git.IsRepo = false;
        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP;")]);

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Single(SavedFiles(rig));
        Assert.Equal(0, rig.Vm.Leftover);
        Assert.False(rig.Vm.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task Cancel_while_ingesting_finishes_that_chunk_and_stops()
    {
        var rig = Make();
        rig.Vm.AddFiles([Sql("many.sql", Many(25))]);
        rig.Runner.OnIngest = () =>
        {
            Assert.True(rig.Vm.CancelCommand.CanExecute(null));
            rig.Vm.CancelCommand.Execute(null);
        };

        await rig.Vm.StartCommand.ExecuteAsync(null);

        Assert.Equal(10, SavedFiles(rig).Length);
        Assert.Single(Ingests(rig));
        Assert.Contains(WikiText.L(RegisterText.Cancelled), rig.Vm.Summary, StringComparison.Ordinal);
        Assert.Contains(WikiText.L(RegisterText.IngestDone), rig.Vm.Summary, StringComparison.Ordinal);
        Assert.Empty(PendingIngest.Read(rig.Area.SqlFolder));
        Assert.False(rig.Vm.IsStopping);
        Assert.True(rig.Vm.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task Fills_run_three_at_a_time_and_save_in_list_order()
    {
        var rig = Make();
        rig.Runner.FillDelay = n => TimeSpan.FromMilliseconds(n % 3 == 1 ? 60 : 5); // 먼저 시작한 것이 늦게 끝난다
        rig.Vm.AddFiles([Sql("many.sql", Many(9))]);

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.InRange(rig.Runner.MaxConcurrentFills, 2, 3);
        var ingest = Assert.Single(Ingests(rig)).Prompt;
        var at = rig.Vm.Items.Select(i => ingest.IndexOf("\"" + i.SavedPath + "\"", StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, at);
        Assert.Equal(at.Order(), at);
    }

    // ---- 폴더·sqd·md(설계 2026-12-16) ----

    [Fact]
    public async Task Folder_takes_every_query_from_sql_sqd_and_markdown()
    {
        var rig = Make(modules: ["common", "입고", "반품"]);
        rig.Runner.BadAnswer = true; // 모듈을 AI 가 고르지 않는다
        var folder = Path.Combine(_root, "원본");
        Put(folder, "top.sql", "SELECT * FROM EMP;\nUPDATE EMP SET SAL = 1;\n-- @oranda-binds v1\n-- {\"P\":\"SECRET\"}");
        Put(folder, "입고/현황.sqd", File.ReadAllText(SqdSample()));
        Put(folder, "반품/메모.md", "# 반품 조회\n\n공장별로 본다.\n\n```sql\nSELECT * FROM TB_RTN_HDR;\n```\n\n```json\n{}\n```\n");
        Put(folder, "반품/회의록.md", "글만 있다");
        Put(folder, "반품/깨짐.sqd", "형식이 아니다");

        await rig.Vm.AddFolderAsync(folder);

        var source = Assert.Single(rig.Vm.Sources);
        Assert.Equal(folder + Path.DirectorySeparatorChar, source.Label);
        Assert.Equal(rig.Vm.Items.Count, source.Count);
        Assert.All(rig.Vm.Items, i => Assert.True(i.IsQuery)); // 조회가 아닌 문장은 목록에 넣지 않는다
        Assert.Contains("쿼리가 아닌 문장", rig.Vm.Summary, StringComparison.Ordinal);
        Assert.Contains("읽지 못한 파일 1개", rig.Vm.Summary, StringComparison.Ordinal);
        Assert.Contains(rig.Vm.Items, i => i.Origin.StartsWith("입고/현황.sqd · ", StringComparison.Ordinal));
        var note = Assert.Single(rig.Vm.Items, i => i.Origin == "반품/메모.md · 반품 조회");
        Assert.DoesNotContain(rig.Vm.Items, i => i.Sql.Contains("SECRET", StringComparison.Ordinal)); // 저장해 둔 바인드 값은 버린다

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.StartsWith("queries/반품/", note.SavedPath, StringComparison.Ordinal); // 맨 위 폴더 이름과 같은 모듈
        Assert.StartsWith("queries/common/", rig.Vm.Items.First(i => i.Origin == "top.sql").SavedPath, StringComparison.Ordinal);
        var prompt = rig.Runner.Requests.Single(r => r.Profile == WikiToolProfile.ReadOnly && r.Prompt.Contains("FROM TB_RTN_HDR", StringComparison.Ordinal)).Prompt;
        Assert.Contains("반품/메모.md · 반품 조회", prompt, StringComparison.Ordinal);
        Assert.Contains("공장별로 본다.", prompt, StringComparison.Ordinal);
        Assert.All(SavedFiles(rig), f => Assert.DoesNotContain(_root, File.ReadAllText(f), StringComparison.Ordinal)); // 원본 경로를 남기지 않는다

        var items = rig.Vm.Items.Count;
        await rig.Vm.AddFolderAsync(folder); // 다시 더하면 새 파일만
        Assert.Equal(items, rig.Vm.Items.Count);
        Assert.Single(rig.Vm.Sources);
    }

    [Fact]
    public async Task Markdown_prose_is_not_sent_for_a_masking_connection()
    {
        var rig = Make(maskSetting: true);
        rig.Vm.AddFiles([Sql("memo.md", "# 반품 SO20240001\n\n고객 홍길동 건\n\n```sql\nSELECT * FROM EMP\n```\n")]);

        await rig.Vm.RunAsync(CancellationToken.None);

        var prompt = rig.Runner.Requests.Single(r => r.Profile == WikiToolProfile.ReadOnly).Prompt;
        Assert.DoesNotContain("홍길동", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("SO20240001", prompt, StringComparison.Ordinal); // 제목에도 값이 섞일 수 있다
        Assert.Contains("memo.md", prompt, StringComparison.Ordinal);
        Assert.Equal("memo.md · 반품 SO20240001", Assert.Single(rig.Vm.Items).Origin); // 화면에는 보인다
    }

    [Fact]
    public async Task Empty_folder_says_so()
    {
        var rig = Make();
        var folder = Path.Combine(_root, "빈폴더");
        Directory.CreateDirectory(folder);
        rig.Vm.PickFolder = _ => Task.FromResult<string?>(folder);

        await rig.Vm.AddFolderCommand.ExecuteAsync(null);

        Assert.Empty(rig.Vm.Sources);
        Assert.StartsWith("이 폴더에서 새로 읽을 SQL 파일을 찾지 못했습니다", rig.Vm.Summary, StringComparison.Ordinal);
        Assert.False(rig.Vm.IsLoading);
    }

    // ---- DB 테이블 정보 포함 ----

    [Fact]
    public async Task Table_layouts_are_written_before_the_queries_and_restored_after_the_ingest()
    {
        var rig = Make();
        var reader = new FakeTables { Read = new WikiTableRead([new TableInfo(new DbObjectRef("SCOTT", "EMP", "TABLE"), [new ColumnInfo("EMPNO", 1, "NUMBER")])], 1) };
        var vm = NewVm(rig, reader);
        vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP;\nDELETE FROM DEPT;")]);
        Assert.True(vm.CanIncludeTables);
        Assert.False(vm.IncludeTables); // 켜지 않으면 DB 를 읽지 않는다
        vm.IncludeTables = true;

        await vm.RunAsync(CancellationToken.None);

        Assert.Equal(["SELECT * FROM EMP"], Assert.Single(reader.Calls).Statements);
        Assert.Equal(Conn, reader.Calls[0].Connection);
        Assert.Contains("# EMP", File.ReadAllText(Path.Combine(rig.Area.SqlFolder, "schema", "EMP.md")), StringComparison.Ordinal);
        Assert.Contains("[[schema/_tables]]", File.ReadAllText(Path.Combine(rig.Area.SqlFolder, "index.md")), StringComparison.Ordinal);
        var schema = rig.Git.Calls.IndexOf("commit:schema: 1 tables");
        Assert.InRange(schema, 0, rig.Git.Calls.FindIndex(c => c.StartsWith("commit:register: ", StringComparison.Ordinal)));
        Assert.Contains("restore:schema", rig.Git.Calls);
        Assert.Contains("테이블 레이아웃 1개를 schema/ 에 썼습니다(그대로 0개) · 찾지 못한 이름 1개", vm.Summary, StringComparison.Ordinal);
        Assert.False(vm.StartCommand.CanExecute(null)); // 다 읽었으면 다시 시작할 것이 없다

        vm.IncludeTables = false;
        vm.IncludeTables = true; // 껐다 켜면 이미 있는 쿼리의 테이블을 다시 읽는다
        Assert.True(vm.StartCommand.CanExecute(null));
        rig.Runner.Requests.Clear();
        await vm.RunAsync(CancellationToken.None);
        Assert.Equal(2, reader.Calls.Count);
        Assert.Empty(rig.Runner.Requests); // 채울 것도 정리할 것도 없다: AI 를 부르지 않는다
    }

    [Fact]
    public async Task Tables_already_read_are_not_read_again_when_the_run_is_resumed()
    {
        var rig = Make(parallel: 1);
        var reader = new FakeTables();
        var vm = NewVm(rig, reader);
        rig.Runner.FailFillOn = _ => true;
        vm.AddFiles([Sql("a.sql", Many(4))]);
        vm.IncludeTables = true;
        await vm.RunAsync(CancellationToken.None);
        rig.Runner.FailFillOn = _ => false;
        await vm.RunAsync(CancellationToken.None);

        Assert.Single(reader.Calls);
        Assert.Equal(4, SavedFiles(rig).Length);
        vm.AddFiles([Sql("b.sql", "SELECT * FROM EMP;")]);
        await vm.RunAsync(CancellationToken.None);
        Assert.Equal(2, reader.Calls.Count); // 쿼리가 늘면 다시
    }

    [Fact]
    public async Task Failed_table_read_does_not_stop_the_registration()
    {
        var rig = Make();
        var vm = NewVm(rig, new FakeTables { Read = new WikiTableRead([], 0, "ORA-00942") });
        vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP;")]);
        vm.IncludeTables = true;

        await vm.RunAsync(CancellationToken.None);

        Assert.Single(SavedFiles(rig));
        Assert.Contains("테이블 정보를 다 읽지 못했습니다: ORA-00942", vm.Summary, StringComparison.Ordinal);
        Assert.True(vm.StartCommand.CanExecute(null)); // 다시 읽을 수 있다
    }

    [Fact]
    public void Closed_connection_turns_the_table_option_off_with_a_reason()
    {
        var rig = Make();
        var reader = new FakeTables { Reason = "접속이 열려 있지 않습니다. 이 접속을 연 뒤 다시 켜세요" };
        var vm = NewVm(rig, reader);
        Assert.False(vm.CanIncludeTables);
        Assert.Equal(reader.Reason, vm.TablesReason);

        reader.Reason = null; // 창을 띄운 채 접속을 열었다
        vm.RefreshTables();
        Assert.True(vm.CanIncludeTables);
        vm.IncludeTables = true;

        reader.Reason = "끊김";
        vm.RefreshTables();
        Assert.False(vm.IncludeTables);
    }

    [Fact]
    public async Task Window_made_from_a_folder_reads_it_and_turns_tables_on()
    {
        var rig = Make(tables: new FakeTables());
        var folder = Path.Combine(_root, "원본");
        Put(folder, "a.sql", "SELECT * FROM EMP;");

        var vm = (await rig.Flow.CreateAutoRegisterAsync(Conn, rig.Area, folder, CancellationToken.None))!;
        await vm.OpenAsync();

        Assert.Single(vm.Items);
        Assert.True(vm.IncludeTables);
        Assert.True(vm.StartCommand.CanExecute(null)); // 「시작」 은 사용자가 누른다
        Assert.Empty(rig.Runner.Requests);
        Assert.False((await rig.Flow.CreateAutoRegisterAsync(Conn, CancellationToken.None))!.IncludeTables); // 메뉴로 연 창은 끈 채
    }

    [Fact]
    public async Task Closing_the_window_while_reading_drops_the_result()
    {
        var rig = Make();
        var folder = Path.Combine(_root, "원본");
        Put(folder, "a.sql", "SELECT * FROM EMP;");

        var loading = rig.Vm.AddFolderAsync(folder);
        rig.Vm.Stop();
        await loading;
        await rig.Vm.AddFolderAsync(folder); // 닫은 뒤에는 읽지 않는다

        Assert.False(rig.Vm.IsLoading);
        Assert.InRange(rig.Vm.Items.Count, 0, 1);
    }

    [Fact]
    public async Task Production_binds_every_literal()
    {
        var rig = Make(claude: false, production: true);
        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'P100' AND USE_YN = 'Y' AND QTY > 5 AND RTN_DT >= DATE '2026-01-01'")]);

        await rig.Vm.RunAsync(CancellationToken.None);

        var doc = QueryDocumentFormat.Read(File.ReadAllText(Assert.Single(SavedFiles(rig))))!;
        Assert.DoesNotContain("'", doc.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("5", doc.Sql, StringComparison.Ordinal);
        Assert.Contains(":PLANT_CD", doc.Sql, StringComparison.Ordinal);
        Assert.Contains(":USE_YN", doc.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("P100", doc.Question, StringComparison.Ordinal); // 자리 질문도 바꾼 SQL 에서 만든다
    }

    [Fact]
    public async Task Development_keeps_short_code_values()
    {
        var rig = Make(claude: false);
        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'P100' AND USE_YN = 'Y'")]);

        await rig.Vm.RunAsync(CancellationToken.None);

        var doc = QueryDocumentFormat.Read(File.ReadAllText(Assert.Single(SavedFiles(rig))))!;
        Assert.Contains(":PLANT_CD", doc.Sql, StringComparison.Ordinal);
        Assert.Contains("USE_YN = 'Y'", doc.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancel_keeps_saved_and_ingests_them()
    {
        var rig = Make(parallel: 1);
        using var cts = new CancellationTokenSource();
        rig.Runner.OnFill = n =>
        {
            if (n == 2)
            {
                cts.Cancel(); // 두 번째 채우기 중에 멈춘다
            }
        };
        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP;\nSELECT * FROM DEPT;\nSELECT * FROM TB_RTN_HDR;")]);

        await rig.Vm.RunAsync(cts.Token);

        var saved = Assert.Single(SavedFiles(rig));
        var ingest = Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest);
        Assert.Contains(rig.Vm.Items[0].SavedPath!, ingest.Prompt, StringComparison.Ordinal);
        Assert.Contains("SELECT * FROM EMP", File.ReadAllText(saved), StringComparison.Ordinal);
        Assert.Null(rig.Vm.Items[1].SavedPath);
        Assert.Equal("1/3", rig.Vm.Progress);
        Assert.False(rig.Vm.IsRunning);
        Assert.Contains(WikiText.L(RegisterText.Cancelled), rig.Vm.Summary, StringComparison.Ordinal);
        Assert.True(rig.Vm.StartCommand.CanExecute(null)); // 남은 두 건을 다시 할 수 있다
    }

    [Fact]
    public async Task Cancel_before_any_save_skips_ingest()
    {
        var rig = Make();
        using var cts = new CancellationTokenSource();
        rig.Runner.OnFill = _ => cts.Cancel();
        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP;")]);

        await rig.Vm.RunAsync(cts.Token);

        Assert.Empty(SavedFiles(rig));
        Assert.DoesNotContain(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest);
    }

    [Fact]
    public async Task Access_off_window_cannot_start_and_saves_nothing()
    {
        var rig = Make(access: AiAccessLevel.Off);
        var blocked = WikiText.L(RegisterText.AccessOffBlocked);

        var vm = await rig.Flow.CreateAutoRegisterAsync(Conn, CancellationToken.None);

        Assert.NotNull(vm);
        Assert.True(vm.Blocked);
        Assert.Equal(rig.Area, vm.Area);
        Assert.Equal(0, rig.Dialogs.SetupCalls); // 접속의 업무를 그대로 보인다
        Assert.Equal(blocked, vm.Summary);

        vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP;\nSELECT * FROM DEPT;")]);
        await vm.AddTabsAsync([new WikiAutoRegisterTab(Guid.NewGuid(), "다른 접속", "SELECT * FROM EMP", Guid.NewGuid())]);
        Assert.Equal(2, vm.Items.Count(i => i.IsPending));
        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.StartsWith(blocked, vm.Summary, StringComparison.Ordinal); // 다른 안내가 와도 까닭은 남는다

        await vm.RunAsync(CancellationToken.None);

        Assert.Empty(rig.Runner.Requests);
        Assert.Empty(SavedFiles(rig));
        Assert.Empty(rig.Git.Calls);
        Assert.StartsWith(blocked, vm.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Access_off_without_an_area_opens_no_setup_and_writes_nothing()
    {
        var store = new InMemorySettingsStore { Current = new AppSettings { Ai = new AiSettings { Driver = AiDriverKind.ClaudeCode } } };
        var settings = new SettingsService(store);
        await settings.LoadAsync();
        var before = settings.Current;
        var dialogs = new WikiRegisterCommandTests.FakeDialogs();
        var profile = new ConnectionProfile("DEV", "scott", "db.example.com:1521/DEV", Id: Conn, AiAccess: AiAccessLevel.Off);
        var runner = new AutoRunner();
        var git = new WikiRegisterCommandTests.FakeGit();
        var flow = new WikiRegisterFlow(settings, dialogs, new WikiFolderScanner(), new WikiRegisterService(settings, git, runner), runner, null, git, new FakeConnections([profile]));

        var vm = await flow.CreateAutoRegisterAsync(Conn, CancellationToken.None);

        Assert.Null(vm); // 창을 열지 않는다
        Assert.Equal(0, dialogs.SetupCalls); // 쓸 수 없는 업무를 만들러 준비 창을 띄우지 않는다
        Assert.Same(before, settings.Current); // 설정을 쓰지 않았다
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root)); // 업무 홈 폴더도 만들지 않았다
        Assert.Equal([(WikiText.L(RegisterText.AccessOffBlocked), true)], dialogs.Messages); // 까닭은 앱 공통 알림으로
        Assert.Empty(dialogs.Notices);
    }

    [Fact]
    public async Task Adding_a_new_area_with_access_off_says_why_no_window_follows()
    {
        var store = new InMemorySettingsStore { Current = new AppSettings { Ai = new AiSettings { Driver = AiDriverKind.ClaudeCode } } };
        var settings = new SettingsService(store);
        await settings.LoadAsync();
        var added = new SqlWikiArea(Guid.NewGuid(), "설비", Path.Combine(_root, "설비"));
        var dialogs = new WikiRegisterCommandTests.FakeDialogs { SetupResult = new SqlWikiSetupResult(added, true, []) { IsNew = true } };
        var profile = new ConnectionProfile("DEV", "scott", "db.example.com:1521/DEV", Id: Conn, AiAccess: AiAccessLevel.Off);
        var flow = new WikiRegisterFlow(settings, dialogs, new WikiFolderScanner(), null, null, null, null, new FakeConnections([profile]));

        Assert.Equal(added, await flow.AddAreaAsync(Conn, CancellationToken.None));

        Assert.Empty(dialogs.Imports); // 「시작」 할 수 없는 창은 열지 않는다
        Assert.Equal([("「설비」 업무를 더했습니다. " + WikiText.L(RegisterText.AccessOffBlocked), false)], dialogs.Messages);
    }

    [Fact]
    public async Task Empty_window_says_what_to_do_first()
    {
        var rig = Make();
        var vm = (await rig.Flow.CreateAutoRegisterAsync(Conn, rig.Area, null, CancellationToken.None))!;
        await vm.OpenAsync();
        Assert.Equal("폴더나 파일을 더한 뒤 「시작」 을 누르세요", vm.Stage);
        Assert.False(vm.IncludeTables);

        var folder = Path.Combine(_root, "원본");
        Put(folder, "a.sql", "SELECT * FROM EMP;");
        await vm.AddFolderAsync(folder);
        Assert.StartsWith("처리할 쿼리 1건", vm.Stage, StringComparison.Ordinal);
    }

    [Fact]
    public void Blocked_window_for_another_connection_is_replaced()
    {
        var area = new SqlWikiArea(Guid.NewGuid(), "반품", Path.Combine(_root, "반품"));
        var config = new SqlWikiConfig(1, "karpathy", "반품", ["m26"], "oracle", null, AiWikiSettings.DefaultTimeoutSeconds);
        WikiAutoRegisterViewModel Window(bool blocked) => new(area, config, "tester", new DateOnly(2026, 12, 15), false) { ConnectionId = Conn, Blocked = blocked };
        var other = Guid.NewGuid();

        Assert.True(WikiAutoRegisterCommands.Replaces(Window(blocked: true), other)); // 활성 접속이 바뀌었다
        Assert.True(WikiAutoRegisterCommands.Replaces(Window(blocked: true), null)); // 접속 없는 탭으로 바뀌었다
        Assert.False(WikiAutoRegisterCommands.Replaces(Window(blocked: true), Conn)); // 같은 접속이면 그 창을 앞으로
        Assert.False(WikiAutoRegisterCommands.Replaces(Window(blocked: false), other)); // 등록할 수 있는 창은 진행 중인 일을 지킨다
        Assert.False(WikiAutoRegisterCommands.Replaces(null, other));
    }

    // ---- 위키 사용 확인(I2) ----

    [Fact]
    public async Task Unconfirmed_wiki_declined_at_start_saves_nothing_and_can_be_started_again()
    {
        var rig = Make(consented: false);
        rig.Consent.Accept = false;
        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP;\nSELECT * FROM DEPT;")]);

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Equal(1, rig.Consent.Confirms); // 실행 시작에 한 번
        Assert.Empty(rig.Runner.Requests); // 채우기도 넣기도 없다
        Assert.Empty(SavedFiles(rig)); // 자리 질문으로 저장하면 다음부터 「이미 있음」 이라 채울 길이 없다
        Assert.StartsWith("위키 사용 확인을 받지 못해 아무것도 저장하지 않았습니다", rig.Vm.Summary, StringComparison.Ordinal);
        Assert.True(rig.Vm.StartCommand.CanExecute(null));

        rig.Consent.Accept = true;
        await rig.Vm.RunAsync(CancellationToken.None);
        Assert.Equal(2, SavedFiles(rig).Length);
    }

    [Fact]
    public async Task Unconfirmed_wiki_accepted_at_start_runs_fill_and_ingest()
    {
        var rig = Make(consented: false);
        rig.Consent.Accept = true;
        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP;\nSELECT * FROM DEPT;")]);

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Equal(1, rig.Consent.Confirms);
        Assert.Equal(2, rig.Runner.Requests.Count(r => r.Profile == WikiToolProfile.ReadOnly));
        Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest);
    }

    // ---- 값을 가리는 접속은 값이 남은 쿼리를 넣지 않는다(I1) ----

    [Fact]
    public async Task Masking_connection_leaves_files_with_remaining_literals_out_of_the_ingest()
    {
        var rig = Make(maskSetting: true);
        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP WHERE USE_YN = 'Y';\nSELECT * FROM DEPT;")]); // 'Y' 는 기본 해제라 남는다

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Equal(2, SavedFiles(rig).Length);
        var ingest = Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest);
        Assert.DoesNotContain(rig.Vm.Items[0].SavedPath!, ingest.Prompt, StringComparison.Ordinal);
        Assert.Contains(rig.Vm.Items[1].SavedPath!, ingest.Prompt, StringComparison.Ordinal);
        Assert.Contains(WikiText.F(RegisterText.ValuesLeft, 1), rig.Vm.Summary, StringComparison.Ordinal);
        Assert.Contains(WikiText.L(RegisterText.IngestDone), rig.Vm.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Masking_connection_with_only_valued_files_runs_no_ingest()
    {
        var rig = Make(maskSetting: true);
        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP WHERE USE_YN = 'Y';")]);

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Single(SavedFiles(rig));
        Assert.DoesNotContain(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest);
        Assert.Contains(WikiText.F(RegisterText.ValuesLeft, 1), rig.Vm.Summary, StringComparison.Ordinal);
    }

    // ---- 기간 리터럴(D1) ----

    [Fact]
    public async Task Interval_literals_are_never_bound_even_on_production()
    {
        var rig = Make(claude: false, production: true);
        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP WHERE HIRE_DT > SYSDATE - INTERVAL '5' DAY AND HIRE_TS < TIMESTAMP '2026-12-01 00:00:00'")]);

        await rig.Vm.RunAsync(CancellationToken.None);

        var doc = QueryDocumentFormat.Read(File.ReadAllText(Assert.Single(SavedFiles(rig))))!;
        Assert.Contains("INTERVAL '5' DAY", doc.Sql, StringComparison.Ordinal);
        Assert.Contains("HIRE_TS < :HIRE_TS", doc.Sql, StringComparison.Ordinal);
        Assert.Equal([new QueryBind("HIRE_TS", "TIMESTAMP")], doc.Binds);
    }

    [Fact]
    public async Task Open_auto_register_needs_an_area()
    {
        var rig = Make();
        var empty = new SettingsService(new InMemorySettingsStore { Current = new AppSettings() });
        await empty.LoadAsync();
        var dialogs = new WikiRegisterCommandTests.FakeDialogs();
        var noArea = new WikiRegisterFlow(empty, dialogs, new WikiFolderScanner(), rig.Service, rig.Runner, null, rig.Git, null);

        var none = await noArea.CreateAutoRegisterAsync(null, CancellationToken.None); // 업무 없음 → 준비 창(가짜는 취소) → 창을 열지 않는다

        Assert.Null(none);
        Assert.Equal(1, dialogs.SetupCalls);

        var vm = await rig.Flow.CreateAutoRegisterAsync(Conn, CancellationToken.None);
        Assert.NotNull(vm);
        Assert.Equal(rig.Area, vm.Area);
        Assert.Equal(0, rig.Dialogs.SetupCalls);
        Assert.False(vm.Blocked); // 허용이 꺼지지 않은 접속은 막지 않는다
        Assert.Equal("", vm.Summary);
        Assert.NotNull(vm.Work);
        Assert.NotNull(vm.PickFiles);
        Assert.NotNull(vm.ReadTabs);
    }

    private sealed class Services(WikiRegisterFlow flow, IWikiRegisterDialogs dialogs) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(WikiRegisterFlow) ? flow : serviceType == typeof(IWikiRegisterDialogs) ? dialogs : null;
    }

    [Fact]
    public Task Window_after_making_a_wiki_without_a_folder_opens_empty_with_a_hint() => HeadlessHost.Run(async () =>
    {
        var rig = Make();
        var services = new Services(rig.Flow, rig.Dialogs);

        await WikiAutoRegisterCommands.ShowFolderAsync(services, rig.Area, Conn, null);
        var window = (await WikiAutoRegisterCommands.ShowAsync(services))!; // 열린 그 창을 돌려준다
        try
        {
            var vm = (WikiAutoRegisterViewModel)window.DataContext!;
            await HeadlessHost.WaitUntil(() => !vm.IsBusy);
            HeadlessHost.Settle(window);

            Assert.Equal(rig.Area, vm.Area);
            Assert.Equal("폴더나 파일을 더한 뒤 「시작」 을 누르세요", window.FindControl<TextBlock>("StageText")!.Text);
            Assert.True(window.FindControl<Button>("AddFolderButton")!.IsEffectivelyEnabled);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Window_renders_headless() => HeadlessHost.Run(async () =>
    {
        var rig = Make(claude: false);
        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP;\nSELECT * FROM DEPT;")]);
        var window = new WikiAutoRegisterWindow { DataContext = rig.Vm };
        window.Show();
        await Task.Yield();
        HeadlessHost.Settle(window);

        foreach (var name in ControlNames)
        {
            Assert.NotNull(window.FindControl<Control>(name));
        }

        Assert.True(window.FindControl<Button>("StartButton")!.IsEffectivelyEnabled);
        Assert.False(window.FindControl<Button>("CancelRunButton")!.IsEffectivelyEnabled);
        Assert.Equal(2, window.FindControl<ItemsControl>("ItemsList")!.ItemCount);
        window.Close();
    });

    // ---- 꾸러미 ----

    private string Sql(string name, string text)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static string[] SavedFiles(Rig rig)
    {
        var queries = Path.Combine(rig.Area.SqlFolder, "queries");
        return Directory.Exists(queries) ? Directory.GetFiles(queries, "*.md", SearchOption.AllDirectories) : [];
    }

    private sealed record Rig(
        WikiAutoRegisterViewModel Vm,
        WikiRegisterFlow Flow,
        SettingsService Settings,
        WikiRegisterService Service,
        WikiRegisterCommandTests.FakeDialogs Dialogs,
        WikiRegisterCommandTests.FakeGit Git,
        AutoRunner Runner,
        SqlWikiArea Area,
        WikiRegisterCommandTests.ConsentDialogs Consent);

    private static string Many(int count) => string.Concat(Enumerable.Range(1, count).Select(n => $"SELECT {n} AS N{n} FROM DUAL;\n"));

    private static List<WikiRunRequest> Ingests(Rig rig) => [.. rig.Runner.Requests.Where(r => r.Profile == WikiToolProfile.Ingest)];

    private static int QueryCount(WikiRunRequest ingest) => ingest.Prompt.Split(' ', '\n').Count(w => w.StartsWith("\"queries/", StringComparison.Ordinal));

    private static void Put(string folder, string relative, string text)
    {
        var path = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string SqdSample() => Path.Combine(AppContext.BaseDirectory, "TestData", "orange-workspace-sample.sqd");

    private static WikiAutoRegisterViewModel NewVm(Rig rig, IWikiTableReader tables) =>
        new(rig.Area, new SqlWikiConfig(1, "karpathy", "반품", ["m26"], "oracle", null, 600), "tester", new DateOnly(2026, 12, 16), false)
        {
            ConnectionId = Conn,
            Work = rig.Vm.Work,
            TableReader = tables,
            ShortMax = rig.Vm.ShortMax,
        };

    /// <summary>정해 둔 결과를 돌려주는 사전 읽기.</summary>
    private sealed class FakeTables : IWikiTableReader
    {
        public string? Reason { get; set; }

        public WikiTableRead Read { get; set; } = new([], 0);

        public List<(Guid? Connection, IReadOnlyCollection<string> Statements)> Calls { get; } = [];

        public string? BlockedReason(Guid? connectionId) => Reason;

        public Task<WikiTableRead> ReadAsync(Guid? connectionId, IReadOnlyCollection<string> statements, IProgress<(int Done, int Total)>? progress, CancellationToken ct)
        {
            Calls.Add((connectionId, statements));
            return Task.FromResult(Read);
        }
    }

    private Rig Make(bool claude = true, bool production = false, AiAccessLevel? access = null, bool consented = true, bool maskSetting = false,
        int parallel = 3, IReadOnlyList<string>? modules = null, IWikiTableReader? tables = null, int shortMax = 0)
    {
        var home = Path.Combine(_root, "반품");
        SqlWikiScaffold.Create(new SqlWikiSetup("반품", home, WikiAgentKind.ClaudeCode, WikiMode.Skill, "oracle", ["m26"], null, 600, null), new DateOnly(2026, 12, 15));
        var area = new SqlWikiArea(Guid.NewGuid(), "반품", home);
        var ai = new AiSettings
        {
            Driver = claude ? AiDriverKind.ClaudeCode : AiDriverKind.None,
            MaskLiterals = maskSetting,
            Wiki = new AiWikiSettings().WithArea(area).WithAreaFor(Conn, area.Id) with { Entries = [WikiRegisterCommandTests.SqlWikiEntry(area, consented)] },
        };
        var store = new InMemorySettingsStore { Current = new AppSettings { Ai = ai } };
        var settings = new SettingsService(store);
        settings.LoadAsync().GetAwaiter().GetResult();

        var git = new WikiRegisterCommandTests.FakeGit();
        var runner = new AutoRunner();
        var dialogs = new WikiRegisterCommandTests.FakeDialogs();
        var environment = production ? ConnectionEnvironment.Production : ConnectionEnvironment.Development;
        var profile = new ConnectionProfile("DEV", "scott", "db.example.com:1521/DEV", Id: Conn, Environment: environment, AiAccess: access);
        var service = new WikiRegisterService(settings, git, runner);
        var consent = new WikiRegisterCommandTests.ConsentDialogs();
        var gate = new WikiConsentGate(new WikiAttachFlow(new WikiFolderScanner(), settings, consent));
        var flow = new WikiRegisterFlow(settings, dialogs, new WikiFolderScanner(), service, runner, new PassMasker(), git, new FakeConnections([profile]), gate, tables: tables) { AutoShortMax = shortMax };
        var config = new SqlWikiConfig(1, "karpathy", "반품", modules ?? ["m26"], "oracle", null, AiWikiSettings.DefaultTimeoutSeconds);
        var vm = new WikiAutoRegisterViewModel(area, config, "tester", new DateOnly(2026, 12, 15), production)
        {
            MaxParallel = parallel,
            ShortMax = shortMax,
            ConnectionId = Conn,
            Work = flow.CreateAutoWork(area, config, profile, known: true),
        };
        return new Rig(vm, flow, settings, service, dialogs, git, runner, area, consent);
    }

    /// <summary>채우기는 고정 답, 넣기는 끝. 몇 번째 채우기를 실패시키거나(<see cref="FailFillOn"/>) 읽지 못할 답을 주게(<see cref="BadAnswer"/>) 할 수 있다.</summary>
    internal sealed class AutoRunner : IWikiAgentRunner
    {
        private static readonly string FillAnswer =
            "```" + SqlFillAnswer.Fence + "\n{\"question\":\"공장별 반품 건수\",\"description\":\"확정 건만\",\"module\":\"M26\",\"concepts\":[\"반품\"],\"newConcepts\":[]}\n```";

        private int _fills;
        private int _filling;

        public List<WikiRunRequest> Requests { get; } = [];

        /// <summary>n 번째 채우기(1부터)를 AiError 로 끝낸다.</summary>
        public Func<int, bool> FailFillOn { get; set; } = _ => false;

        public bool BadAnswer { get; set; }

        /// <summary>채우기의 답에 쓸 질문.</summary>
        public string Question { get; set; } = "공장별 반품 건수";

        public bool FailIngest { get; set; }

        public int MaxConcurrentFills { get; private set; }

        public Func<int, TimeSpan>? FillDelay { get; set; }

        public Action<int>? OnFill { get; set; }

        public Action? OnIngest { get; set; }

        public async IAsyncEnumerable<AiEvent> RunAsync(WikiRunRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            lock (Requests) Requests.Add(request);
            if (request.Profile != WikiToolProfile.ReadOnly)
            {
                OnIngest?.Invoke();
                await Task.Yield();
                yield return FailIngest ? new AiError("limit", null) : new AiFinal("ok", null, null);
                yield break;
            }

            var n = Interlocked.Increment(ref _fills);
            lock (Requests) MaxConcurrentFills = Math.Max(MaxConcurrentFills, ++_filling);
            try
            {
                OnFill?.Invoke(n);
                await Task.Yield();
                if (FillDelay is { } delay)
                {
                    await Task.Delay(delay(n), ct);
                }

                ct.ThrowIfCancellationRequested();
                yield return new AiStarted(null);
                yield return FailFillOn(n) ? new AiError("boom", null) : new AiFinal(BadAnswer ? "모르겠다" : FillAnswer.Replace("공장별 반품 건수", Question, StringComparison.Ordinal), null, null);
            }
            finally
            {
                lock (Requests) _filling--;
            }
        }
    }

    /// <summary>가리지 않는(그대로 돌려주는) 가림. 운영 접속 시험에서도 채우기가 돈다.</summary>
    private sealed class PassMasker : ISqlLiteralMasker
    {
        public LiteralVault CreateVault(string statementText) => new();

        public SqlMaskResult Mask(string sql, LiteralVault vault) => SqlMaskResult.Ok(sql);

        public SqlRestoreResult Restore(string sql, LiteralVault vault) => throw new NotSupportedException();

        public string MaskPredicate(string predicate, LiteralVault vault) => predicate;
    }

    private sealed class FakeConnections(IReadOnlyList<ConnectionProfile> profiles) : IConnectionStore
    {
        public Task<StoredDocument<ConnectionsDocument>> LoadAsync(CancellationToken ct) =>
            Task.FromResult(new StoredDocument<ConnectionsDocument>(new ConnectionsDocument { Profiles = profiles }));

        public Task SaveAsync(ConnectionsDocument document, CancellationToken ct) => Task.CompletedTask;
    }
}
