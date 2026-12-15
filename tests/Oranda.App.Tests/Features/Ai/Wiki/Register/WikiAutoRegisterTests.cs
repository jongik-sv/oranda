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
using Oranda.Core.Settings;
using Oranda.Core.Storage;
using Oranda.Language.Ai.Wiki.Register;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Wiki.Register;

/// <summary>「SQL 파일로 자동 등록…」: 파일·탭을 문장으로 나눠 채우고 「검토 대기」로 저장한 뒤 넣기 한 번. 실제 git·claude·DB 는 부르지 않는다.</summary>
public sealed class WikiAutoRegisterTests : IDisposable
{
    private static readonly Guid Conn = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private static readonly string[] ControlNames = ["AddFilesButton", "AddTabsButton", "SourcesList", "ItemsList", "ProgressText", "SummaryText", "StartButton", "CancelRunButton"];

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
    public void Splits_tabs_and_drops_sqlplus_and_blank_statements()
    {
        var rig = Make();
        rig.Vm.ReadTabs = () => [new WikiAutoRegisterTab(Guid.NewGuid(), "탭1", "SET SERVEROUTPUT ON\nSELECT * FROM EMP;\n;\nSELECT * FROM DEPT;", Conn)];

        rig.Vm.AddTabsCommand.Execute(null);

        Assert.Equal("탭1", Assert.Single(rig.Vm.Sources).Label);
        Assert.Equal(["SELECT * FROM EMP", "SELECT * FROM DEPT"], rig.Vm.Items.Select(i => i.Sql));
    }

    [Fact]
    public void Tabs_of_other_connections_are_left_out()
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

        rig.Vm.AddTabsCommand.Execute(null);

        Assert.Equal(["개발"], rig.Vm.Sources.Select(s => s.Label));
        Assert.Equal(["SELECT * FROM DEPT"], rig.Vm.Items.Select(i => i.Sql));
        Assert.Equal("다른 접속의 탭 3개는 뺐습니다", rig.Vm.Summary);
    }

    [Fact]
    public void Window_without_connection_takes_only_tabs_without_connection()
    {
        var rig = Make();
        var vm = new WikiAutoRegisterViewModel(rig.Area, new SqlWikiConfig(1, "karpathy", "반품", ["m26"], "oracle", null, 600), "tester", new DateOnly(2026, 12, 15), false)
        {
            ReadTabs = () =>
            [
                new WikiAutoRegisterTab(Guid.NewGuid(), "개발", "SELECT * FROM DEPT", Conn),
                new WikiAutoRegisterTab(Guid.NewGuid(), "접속 없음", "SELECT * FROM EMP", null),
            ],
        };

        vm.AddTabsCommand.Execute(null);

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
    public void Non_queries_do_not_count_toward_the_cap()
    {
        var rig = Make(claude: false);
        var text = "INSERT INTO EMP (EMPNO) VALUES (1);\nDELETE FROM DEPT;\n" + string.Concat(Enumerable.Range(1, 50).Select(n => $"SELECT {n} AS N{n} FROM DUAL;\n"));
        rig.Vm.AddFiles([Sql("cap.sql", text)]);

        Assert.Equal(2, rig.Vm.Items.Count(i => i.Skip == "쿼리 아님"));
        Assert.Equal(50, rig.Vm.Items.Count(i => i.Skip is null));
    }

    [Fact]
    public async Task Caps_at_fifty()
    {
        var rig = Make(claude: false);
        rig.Vm.AddFiles([Sql("many.sql", string.Concat(Enumerable.Range(1, 60).Select(n => $"SELECT {n} AS N{n} FROM DUAL;\n")))]);

        Assert.Equal(60, rig.Vm.Items.Count);
        Assert.Equal(50, rig.Vm.Items.Count(i => i.Skip is null));
        Assert.All(rig.Vm.Items.Skip(50), i => Assert.Equal("50건 넘음", i.Skip));
        Assert.Equal(50, WikiAutoRegisterViewModel.MaxPerRun);

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Equal(50, SavedFiles(rig).Length);
        Assert.Equal("50/50", rig.Vm.Progress);
        Assert.All(rig.Vm.Items.Skip(50), i => Assert.Null(i.Skip)); // 남은 10건은 다음 시작에서 처리한다
        Assert.True(rig.Vm.StartCommand.CanExecute(null));

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Equal(60, SavedFiles(rig).Length);
        Assert.Equal("10/10", rig.Vm.Progress);
        Assert.False(rig.Vm.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task Second_run_ingests_only_new_paths()
    {
        var rig = Make();
        rig.Vm.AddFiles([Sql("many.sql", string.Concat(Enumerable.Range(1, 52).Select(n => $"SELECT {n} AS N{n} FROM DUAL;\n")))]);

        await rig.Vm.RunAsync(CancellationToken.None);
        await rig.Vm.RunAsync(CancellationToken.None);

        var ingests = rig.Runner.Requests.Where(r => r.Profile == WikiToolProfile.Ingest).ToList();
        Assert.Equal(2, ingests.Count);
        var second = ingests[1].Prompt.Split(' ', '\n').Count(w => w.StartsWith("\"queries/", StringComparison.Ordinal));
        Assert.Equal(2, second);
        Assert.All(rig.Vm.Items.Skip(50), i => Assert.Contains(i.SavedPath!, ingests[1].Prompt, StringComparison.Ordinal));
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
        Assert.False(rig.Vm.StartCommand.CanExecute(null));

        await rig.Vm.RunAsync(CancellationToken.None);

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
    public async Task Failed_fill_still_saves_with_placeholder_question()
    {
        var rig = Make();
        rig.Runner.FailFill = true;
        rig.Vm.AddFiles([Sql("a.sql", "SELECT   EMPNO,\n       ENAME\n  FROM EMP\n WHERE DEPTNO = 10\n   AND JOB = 'CLERK'")]);

        await rig.Vm.RunAsync(CancellationToken.None);

        var doc = QueryDocumentFormat.Read(File.ReadAllText(Assert.Single(SavedFiles(rig))))!;
        Assert.Equal("검토 필요: SELECT EMPNO, ENAME FROM EMP WHERE DEPTN", doc.Question); // 앞 40자, 공백 하나로
        Assert.StartsWith("검토 필요: SELECT ", doc.Question, StringComparison.Ordinal);
        Assert.Equal("m26", doc.Module); // 설정의 첫 모듈
        Assert.Equal(QueryStatus.PendingReview, doc.Status);
        Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest);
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
        var rig = Make();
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
        vm.AddTabs([new WikiAutoRegisterTab(Guid.NewGuid(), "다른 접속", "SELECT * FROM EMP", Guid.NewGuid())]);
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
    public async Task Unconfirmed_wiki_declined_at_start_sends_nothing_to_the_ai_but_saves()
    {
        var rig = Make(consented: false);
        rig.Consent.Accept = false;
        rig.Vm.AddFiles([Sql("a.sql", "SELECT * FROM EMP;\nSELECT * FROM DEPT;")]);

        await rig.Vm.RunAsync(CancellationToken.None);

        Assert.Equal(1, rig.Consent.Confirms); // 실행 시작에 한 번
        Assert.Empty(rig.Runner.Requests); // 채우기도 넣기도 없다
        Assert.Equal(2, SavedFiles(rig).Length);
        Assert.Contains(WikiText.L(RegisterText.ConsentRefused), rig.Vm.Summary, StringComparison.Ordinal);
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

    private Rig Make(bool claude = true, bool production = false, AiAccessLevel? access = null, bool consented = true, bool maskSetting = false)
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
        var flow = new WikiRegisterFlow(settings, dialogs, new WikiFolderScanner(), service, runner, new PassMasker(), git, new FakeConnections([profile]), gate);
        var config = new SqlWikiConfig(1, "karpathy", "반품", ["m26"], "oracle", null, AiWikiSettings.DefaultTimeoutSeconds);
        var vm = new WikiAutoRegisterViewModel(area, config, "tester", new DateOnly(2026, 12, 15), production)
        {
            ConnectionId = Conn,
            Work = flow.CreateAutoWork(area, config, profile, known: true),
        };
        return new Rig(vm, flow, settings, service, dialogs, git, runner, area, consent);
    }

    /// <summary>채우기는 고정 답(또는 <see cref="FailFill"/> 이면 AiError), 넣기는 끝. <see cref="OnFill"/> 은 n 번째 채우기를 시작할 때 부른다.</summary>
    internal sealed class AutoRunner : IWikiAgentRunner
    {
        private static readonly string FillAnswer =
            "```" + SqlFillAnswer.Fence + "\n{\"question\":\"공장별 반품 건수\",\"description\":\"확정 건만\",\"module\":\"M26\",\"concepts\":[\"반품\"],\"newConcepts\":[]}\n```";

        private int _fills;

        public List<WikiRunRequest> Requests { get; } = [];

        public bool FailFill { get; set; }

        public Action<int>? OnFill { get; set; }

        public async IAsyncEnumerable<AiEvent> RunAsync(WikiRunRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            lock (Requests) Requests.Add(request);
            if (request.Profile == WikiToolProfile.ReadOnly)
            {
                OnFill?.Invoke(Interlocked.Increment(ref _fills));
            }

            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            yield return new AiStarted(null);
            if (request.Profile == WikiToolProfile.ReadOnly && FailFill)
            {
                yield return new AiError("boom", null);
                yield break;
            }

            yield return new AiFinal(request.Profile == WikiToolProfile.ReadOnly ? FillAnswer : "ok", null, null);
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
