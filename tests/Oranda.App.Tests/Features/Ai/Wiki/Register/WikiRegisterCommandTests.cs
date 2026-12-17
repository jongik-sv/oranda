using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Ai.Wiki;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Connection;
using Oranda.Core.Text;
using Oranda.Core.Settings;
using Oranda.Core.Storage;
using Oranda.Language.Ai.Wiki.Register;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Wiki.Register;

/// <summary>「위키에 등록…」: 편집기에서 SQL 읽기, 채우기·저장·넣기 흐름, 창. 실제 git·claude·DB 는 부르지 않는다.</summary>
public sealed class WikiRegisterCommandTests : IDisposable
{
    private static readonly Guid Conn = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private static readonly string[] ControlNames = ["AreaBox", "QuestionBox", "ValuesGrid", "PreviewBox", "RegisterButton"];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "oranda-regcmd-" + Guid.NewGuid().ToString("N"));

    public WikiRegisterCommandTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    // ---- 편집기에서 읽기 ----

    [Fact]
    public void ReadEditor_uses_statement_at_caret()
    {
        const string Text = "SELECT 1 FROM DUAL;\nSELECT * FROM EMP;";
        var editor = new SqlEditorViewModel(Guid.NewGuid(), Text) { ConnectionProfileId = Conn };
        editor.CaretOffset = Text.IndexOf("EMP", StringComparison.Ordinal);

        var source = WikiRegisterFlow.ReadEditor(editor, out var notice);

        Assert.Null(notice);
        Assert.NotNull(source);
        Assert.Equal("SELECT * FROM EMP", source.Sql);
        Assert.Equal(Conn, source.ConnectionId);
        Assert.Null(source.WikiQuestion);
    }

    [Fact]
    public void ReadEditor_uses_selection()
    {
        const string Text = "SELECT 1 FROM DUAL;\nSELECT * FROM EMP WHERE DEPTNO = 10;";
        var editor = new SqlEditorViewModel(Guid.NewGuid(), Text);
        editor.SelectionStart = Text.IndexOf("SELECT * FROM EMP", StringComparison.Ordinal);
        editor.SelectionLength = "SELECT * FROM EMP".Length;

        var source = WikiRegisterFlow.ReadEditor(editor, out var notice);

        Assert.Null(notice);
        Assert.Equal("SELECT * FROM EMP", source!.Sql);
    }

    [Fact]
    public void ReadEditor_rejects_multi_piece_selection()
    {
        var editor = new SqlEditorViewModel(Guid.NewGuid(), "SELECT 1 FROM DUAL\nSELECT 2 FROM DUAL")
        {
            Surface = new PiecesSurface(new TextRange(0, 6), new TextRange(19, 6)),
            SelectionStart = 0,
            SelectionLength = 25,
        };

        var source = WikiRegisterFlow.ReadEditor(editor, out var notice);

        Assert.Null(source);
        Assert.Equal(SqlEditorViewModel.BlockSelectionNotice, notice);
    }

    [Fact]
    public void ReadEditor_rejects_empty_text()
    {
        var editor = new SqlEditorViewModel(Guid.NewGuid(), "   \n");

        Assert.Null(WikiRegisterFlow.ReadEditor(editor, out var notice));
        Assert.Equal(WikiText.L(RegisterText.NoSql), notice);
    }

    // ---- 흐름 ----

    [Fact]
    public async Task Run_saves_then_ingests()
    {
        var rig = Make(claude: true);
        var editor = rig.Editor("SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'P100'");

        await rig.Flow.RunAsync(editor, CancellationToken.None);

        Assert.Single(rig.Git.Calls, c => c.StartsWith("commit:register: ", StringComparison.Ordinal));
        var fill = Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.ReadOnly);
        Assert.Equal(WikiMode.Index, fill.Mode);
        Assert.Equal(rig.Area.SqlFolder, fill.Folder);
        Assert.Equal(WikiAgentKind.ClaudeCode, fill.Agent);
        Assert.Null(fill.ReadDirectories); // 주 위키 폴더가 없다
        Assert.Contains("'P100'", fill.Prompt, StringComparison.Ordinal); // 개발 접속·가림 설정 끔: 값을 가리지 않는 대화와 같다
        Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest);
        Assert.Equal([WikiText.L(RegisterText.Ingesting), WikiText.L(RegisterText.IngestDone)], rig.Dialogs.Notices.Select(n => n.Text));
        Assert.All(rig.Dialogs.Notices, n => Assert.Same(editor, n.Tab));
        Assert.Equal(0, rig.Consent.Confirms); // 확인해 둔 위키는 다시 묻지 않는다

        var saved = Directory.GetFiles(Path.Combine(rig.Area.SqlFolder, "queries", "m26"), "*.md");
        var doc = QueryDocumentFormat.Read(File.ReadAllText(Assert.Single(saved)))!;
        Assert.Equal("공장별 반품 건수", doc.Question); // AI 가 채운 질문
        Assert.Equal("m26", doc.Module);
        Assert.Contains(":PLANT_CD", doc.Sql, StringComparison.Ordinal);
        Assert.Equal("oracle", doc.Db);
        Assert.Equal("tester", doc.Author);
    }

    [Fact]
    public async Task Register_into_other_area_updates_last_area()
    {
        var rig = Make(claude: false);
        rig.Dialogs.Question = "물류 반품";
        rig.Dialogs.PickArea = rig.Other;

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR"), CancellationToken.None);

        var wiki = rig.Settings.Current.Ai.Wiki;
        Assert.Equal(rig.Other.Id, wiki.LastAreaId);
        Assert.Equal(rig.Area.Id, wiki.AreaByConnection[Conn]); // 체크하지 않았으니 이 접속의 기본 업무는 그대로
    }

    [Fact]
    public async Task Register_with_default_checked_sets_connection_area()
    {
        var rig = Make(claude: false);
        rig.Dialogs.Question = "물류 반품";
        rig.Dialogs.PickArea = rig.Other;
        rig.Dialogs.MakeDefault = true;

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR"), CancellationToken.None);

        var wiki = rig.Settings.Current.Ai.Wiki;
        Assert.Equal(rig.Other.Id, wiki.AreaByConnection[Conn]);
        Assert.Equal(rig.Other.Id, wiki.LastAreaId);
    }

    [Fact]
    public async Task Register_with_default_checked_moves_my_sql_only_to_the_new_area()
    {
        // 칩에서 「내 SQL 위키만」(반품 SQL 위키)을 골라 두었다. 물류를 이 접속의 기본으로 등록하면 물류 SQL 위키(확인한 항목)로 옮긴다.
        var rig = Make(claude: false);
        var otherEntries = new[]
        {
            new AiWikiEntry(Guid.NewGuid(), "물류 · SQL", rig.Other.SqlFolder, WikiMode.Index, null, WikiAgentKind.ClaudeCode, null),
            new AiWikiEntry(Guid.NewGuid(), "물류 · SQL 2", rig.Other.SqlFolder, WikiMode.Index, null, WikiAgentKind.ClaudeCode, "hash"),
        };
        var areaEntry = rig.Settings.Current.Ai.Wiki.Entries.Single();
        await rig.Settings.UpdateAsync(
            st => st with { Ai = st.Ai with { Wiki = st.Ai.Wiki.WithActive(Conn, areaEntry.Id) with { Entries = [.. st.Ai.Wiki.Entries, .. otherEntries] } } }, CancellationToken.None);
        rig.Dialogs.Question = "물류 반품";
        rig.Dialogs.PickArea = rig.Other;
        rig.Dialogs.MakeDefault = true;

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR"), CancellationToken.None);

        var wiki = rig.Settings.Current.Ai.Wiki;
        Assert.Equal(rig.Other.Id, wiki.AreaByConnection[Conn]);
        Assert.Equal(otherEntries[1].Id, wiki.ActiveFor(Conn)?.Id);
    }

    [Fact]
    public async Task Register_without_default_keeps_other_connections_scope()
    {
        // 접속 A 에서 기본으로 삼지 않고 물류에 등록했다: 접속 B(정해 둔 업무 없음)의 켠 업무·질문 범위는 그대로다.
        var connectionB = Guid.Parse("99999999-2222-3333-4444-555555555555");
        var rig = Make(claude: false);
        var before = rig.Settings.Current.Ai.Wiki;
        rig.Dialogs.Question = "물류 반품";
        rig.Dialogs.PickArea = rig.Other;

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR"), CancellationToken.None);

        var after = rig.Settings.Current.Ai.Wiki;
        Assert.Equal(rig.Other.Id, after.LastAreaId);
        Assert.Equal(before.AreasOnFor(connectionB), after.AreasOnFor(connectionB));
        Assert.Empty(after.AreasOnFor(connectionB));
        Assert.Equal([rig.Area], after.AreasOnFor(Conn));
        Assert.Null(after.ExplicitAreaFor(connectionB));
    }

    [Fact]
    public void WithDefaultArea_moves_only_an_area_entry_and_only_when_the_new_area_has_one()
    {
        var a = new SqlWikiArea(Guid.NewGuid(), "반품", "/example/a");
        var b = new SqlWikiArea(Guid.NewGuid(), "물류", "/example/b");
        var c = new SqlWikiArea(Guid.NewGuid(), "품질", "/example/c");
        var aSql = new AiWikiEntry(Guid.NewGuid(), "반품 · SQL", a.SqlFolder, WikiMode.Index, null, WikiAgentKind.ClaudeCode, null);
        var bSql = new AiWikiEntry(Guid.NewGuid(), "물류 · SQL", b.SqlFolder, WikiMode.Index, null, WikiAgentKind.ClaudeCode, null);
        var team = new AiWikiEntry(Guid.NewGuid(), "팀 위키", "/example/team", WikiMode.Index, null, WikiAgentKind.ClaudeCode, null);
        var wiki = new AiWikiSettings { Entries = [aSql, bSql, team], Areas = [a, b, c] }.WithAreaFor(Conn, a.Id);

        Assert.Equal(bSql.Id, WikiRegisterFlow.WithDefaultArea(wiki.WithActive(Conn, aSql.Id), Conn, b).ActiveFor(Conn)?.Id); // 업무 SQL 위키는 옮긴다
        Assert.Equal(aSql.Id, WikiRegisterFlow.WithDefaultArea(wiki.WithActive(Conn, aSql.Id), Conn, c).ActiveFor(Conn)?.Id); // 새 업무에 항목이 없으면 그대로
        Assert.Equal(team.Id, WikiRegisterFlow.WithDefaultArea(wiki.WithActive(Conn, team.Id), Conn, b).ActiveFor(Conn)?.Id); // 주 위키는 건드리지 않는다
        Assert.Null(WikiRegisterFlow.WithDefaultArea(wiki, Conn, b).ActiveFor(Conn)); // 「없음」 도 그대로
        Assert.Equal(b, WikiRegisterFlow.WithDefaultArea(wiki, Conn, b).ExplicitAreaFor(Conn));
    }

    // ---- 위키 답이 연 탭(2c 작업 6) ----

    [Fact]
    public async Task Register_from_wiki_tab_fills_question_and_source_wiki()
    {
        var origins = new WikiTabOrigins();
        var rig = Make(claude: false, origins: origins);
        var editor = rig.Editor("SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = :PLANT_CD");
        origins.Remember(editor.TabId, new WikiTabOrigin("공장별 반품 건수", "SELECT * FROM TB_RTN_HDR"));

        Assert.Equal("공장별 반품 건수", WikiRegisterFlow.ReadEditor(editor, out _, origins)!.WikiQuestion);

        await rig.Flow.RunAsync(editor, CancellationToken.None);

        Assert.Equal("공장별 반품 건수", rig.Dialogs.Shown!.Question); // 등록 창의 질문 칸이 미리 차 있다
        var doc = QueryDocumentFormat.Read(File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(rig.Area.SqlFolder, "queries", "m26"), "*.md"))))!;
        Assert.Equal("wiki", doc.Source);
        Assert.Equal("공장별 반품 건수", doc.Question);
    }

    [Fact]
    public async Task Register_from_plain_tab_keeps_source_editor()
    {
        var origins = new WikiTabOrigins();
        origins.Remember(Guid.NewGuid(), new WikiTabOrigin("다른 탭 질문", "SELECT 1 FROM DUAL"));
        var rig = Make(claude: false, origins: origins);
        rig.Dialogs.Question = "공장별 반품";
        var editor = rig.Editor("SELECT * FROM TB_RTN_HDR");

        Assert.Null(WikiRegisterFlow.ReadEditor(editor, out _, origins)!.WikiQuestion);

        await rig.Flow.RunAsync(editor, CancellationToken.None);

        var doc = QueryDocumentFormat.Read(File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(rig.Area.SqlFolder, "queries", "m26"), "*.md"))))!;
        Assert.Equal("editor", doc.Source);
        Assert.Equal("공장별 반품", doc.Question);
    }

    [Fact]
    public async Task Run_without_ai_skips_fill_and_ingest()
    {
        var rig = Make(claude: false);
        rig.Dialogs.Question = "공장별 반품";

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR"), CancellationToken.None);

        Assert.Empty(rig.Runner.Requests);
        Assert.Single(Directory.GetFiles(Path.Combine(rig.Area.SqlFolder, "queries", "m26"), "*.md"));
        Assert.False(rig.Dialogs.Shown!.IsFilling);
        Assert.Equal("", rig.Dialogs.Shown.FillStatus); // AI 이야기는 띠에 없다
        Assert.DoesNotContain(rig.Dialogs.Notices, n => n.Text == WikiText.L(RegisterText.Ingesting));
    }

    [Fact]
    public async Task Run_masks_literals_for_production_connection()
    {
        var rig = Make(claude: true, environment: ConnectionEnvironment.Production, masker: new MaskerFake());

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'P100'"), CancellationToken.None);

        var fill = Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.ReadOnly);
        Assert.DoesNotContain("P100", fill.Prompt, StringComparison.Ordinal);
        Assert.Contains(":v1", fill.Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_skips_fill_when_masking_is_impossible()
    {
        var rig = Make(claude: true, environment: ConnectionEnvironment.Production, masker: null);
        rig.Dialogs.Question = "공장별 반품";

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'P100'"), CancellationToken.None);

        Assert.DoesNotContain(rig.Runner.Requests, r => r.Profile == WikiToolProfile.ReadOnly);
        Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest); // 등록 파일은 값을 바인드로 바꿨다
    }

    [Fact]
    public async Task Run_skips_fill_when_connection_is_unknown()
    {
        var rig = Make(claude: true, masker: null, profiles: []);
        rig.Dialogs.Question = "공장별 반품";

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'P100'"), CancellationToken.None);

        Assert.DoesNotContain(rig.Runner.Requests, r => r.Profile == WikiToolProfile.ReadOnly); // 알 수 없는 접속은 가리는 쪽: 가림이 없으면 싣지 않는다
    }

    [Fact]
    public async Task Run_uses_main_wiki_folder_as_read_directory_and_tibero_db()
    {
        var main = Path.Combine(_root, "team-wiki");
        Directory.CreateDirectory(main);
        var rig = Make(claude: true, mainWiki: main, dbms: Dbms.Tibero);

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR"), CancellationToken.None);

        var fill = Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.ReadOnly);
        Assert.Equal([main], fill.ReadDirectories);
        Assert.Contains("DB: tibero", fill.Prompt, StringComparison.Ordinal);
        Assert.Equal("tibero", rig.Dialogs.Shown!.BuildDocument().Db);
    }

    [Fact]
    public async Task Run_refuses_to_register_when_ai_access_off()
    {
        var rig = Make(claude: true, access: AiAccessLevel.Off);
        rig.Dialogs.Question = "공장별 반품";
        var editor = rig.Editor("SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'P100'");

        await rig.Flow.RunAsync(editor, CancellationToken.None);

        Assert.Null(rig.Dialogs.Shown); // 등록 창을 열지 않는다
        Assert.Equal(0, rig.Dialogs.SetupCalls);
        Assert.Equal(0, rig.Consent.Confirms);
        Assert.Empty(rig.Runner.Requests); // 채우기도 넣기도 없다
        Assert.Empty(rig.Git.Calls);
        var queries = Path.Combine(rig.Area.SqlFolder, "queries");
        Assert.True(!Directory.Exists(queries) || Directory.GetFiles(queries, "*.md", SearchOption.AllDirectories).Length == 0); // 파일도 쓰지 않는다
        var notice = Assert.Single(rig.Dialogs.Notices);
        Assert.Equal(WikiText.L(RegisterText.AccessOffBlocked), notice.Text);
        Assert.Same(editor, notice.Tab);
        Assert.True(notice.Failure);
    }

    [Fact]
    public async Task Run_refuses_on_ai_access_off_even_when_the_ai_is_not_set_up()
    {
        var rig = Make(claude: false, access: AiAccessLevel.Off);
        rig.Dialogs.Question = "공장별 반품";

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR"), CancellationToken.None);

        Assert.Null(rig.Dialogs.Shown);
        Assert.Empty(rig.Git.Calls);
        Assert.Equal(WikiText.L(RegisterText.AccessOffBlocked), Assert.Single(rig.Dialogs.Notices).Text);
    }

    // ---- 위키 사용 확인(I2) ----

    [Fact]
    public async Task Run_with_an_unconfirmed_wiki_that_the_user_declines_sends_nothing_to_the_ai()
    {
        var rig = Make(claude: true, consented: false);
        rig.Consent.Accept = false;
        rig.Dialogs.Question = "공장별 반품";

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'P100'"), CancellationToken.None);

        Assert.Equal(1, rig.Consent.Confirms); // 한 번만 묻고 넣기에도 같은 답을 쓴다
        Assert.Empty(rig.Runner.Requests); // 채우기도 넣기도 없다
        Assert.Single(Directory.GetFiles(Path.Combine(rig.Area.SqlFolder, "queries", "m26"), "*.md")); // 파일은 저장한다
        var notice = Assert.Single(rig.Dialogs.Notices);
        Assert.Equal(WikiText.L(RegisterText.ConsentRefused), notice.Text);
        Assert.Equal("위키 사용 확인을 받지 못해 AI 채우기·정리를 건너뜁니다", RegisterText.ConsentRefused);
        Assert.False(notice.Failure);
    }

    [Fact]
    public async Task Run_with_an_unconfirmed_wiki_that_the_user_accepts_fills_and_ingests()
    {
        var rig = Make(claude: true, consented: false);
        rig.Consent.Accept = true;

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR"), CancellationToken.None);

        Assert.Equal(1, rig.Consent.Confirms);
        Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.ReadOnly);
        Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest);
    }

    [Fact]
    public async Task ReIngest_with_no_paths_is_skipped()
    {
        var rig = Make(claude: true);

        var outcome = await rig.Flow.ReIngestAsync(rig.Area, [], Conn, null, CancellationToken.None);

        Assert.Equal(WikiIngestState.Skipped, outcome.State);
        Assert.Empty(rig.Runner.Requests);
    }

    [Fact]
    public async Task ReIngest_runs_the_ingest_after_consent()
    {
        var rig = Make(claude: true, consented: false);
        rig.Consent.Accept = true;

        var file = Path.Combine(rig.Area.SqlFolder, "queries", "m26", "a.md");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "x");
        var outcome = await rig.Flow.ReIngestAsync(rig.Area, ["queries/m26/a.md", "../x.md"], Conn, null, CancellationToken.None);

        Assert.Equal(WikiIngestState.Done, outcome.State);
        Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest);
    }

    [Fact]
    public async Task ReIngest_drops_invalid_paths_and_skips_when_none_remain()
    {
        var rig = Make(claude: true);

        var outcome = await rig.Flow.ReIngestAsync(rig.Area, ["../x.md", "queries/m26/none.md"], Conn, null, CancellationToken.None);

        Assert.Equal(WikiIngestState.Skipped, outcome.State);
        Assert.Empty(rig.Runner.Requests);
    }

    [Fact]
    public async Task ReIngest_is_skipped_when_consent_is_refused()
    {
        var rig = Make(claude: true, consented: false);
        rig.Consent.Accept = false;
        var file = Path.Combine(rig.Area.SqlFolder, "queries", "m26", "a.md");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "x");

        var outcome = await rig.Flow.ReIngestAsync(rig.Area, ["queries/m26/a.md"], Conn, null, CancellationToken.None);

        Assert.Equal(WikiIngestState.Skipped, outcome.State);
        Assert.Empty(rig.Runner.Requests);
    }

    [Fact]
    public async Task ReIngest_is_skipped_when_ai_is_off()
    {
        var rig = Make(claude: false);
        var file = Path.Combine(rig.Area.SqlFolder, "queries", "m26", "a.md");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "x");

        var outcome = await rig.Flow.ReIngestAsync(rig.Area, ["queries/m26/a.md"], Conn, null, CancellationToken.None);

        Assert.Equal(WikiIngestState.Skipped, outcome.State);
        Assert.Empty(rig.Runner.Requests);
    }

    private static string PutQuery(SqlWikiArea area, string file, string sql)
    {
        var folder = Path.Combine(area.SqlFolder, "queries", "m26");
        Directory.CreateDirectory(folder);
        var doc = new QueryDocument("반품 건수", "", "m26", ["TB_RTN_HDR"], [], [], "tester", new DateOnly(2026, 12, 3), "editor", "oracle", QueryStatus.Personal, sql);
        File.WriteAllText(Path.Combine(folder, file), QueryDocumentFormat.Write(doc));
        return "queries/m26/" + file;
    }

    [Fact]
    public async Task Library_re_ingest_always_keeps_literal_files_from_the_ai_without_any_connection()
    {
        var rig = Make(claude: true, maskSetting: false, consented: false); // 전역 값 가림 꺼짐, 접속 없음, 아직 확인 전
        rig.Consent.Accept = true;
        var literal = PutQuery(rig.Area, "literal.md", "SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'P100'");

        var outcome = await rig.Flow.ReIngestAsync(rig.Area, [literal], null, CancellationToken.None);

        Assert.Equal(WikiIngestState.Skipped, outcome.State);
        Assert.Equal(WikiText.F(RegisterText.ValuesLeft, 1), outcome.Message);
        Assert.Empty(rig.Runner.Requests);
        Assert.Equal(0, rig.Consent.Confirms); // 보낼 파일이 없으면 위키 사용 확인을 묻지 않는다
    }

    [Fact]
    public async Task Library_re_ingest_sends_clean_files_and_drops_only_the_literal_ones()
    {
        var rig = Make(claude: true, maskSetting: false, access: AiAccessLevel.Off); // 접속의 AI 허용은 보지 않는다
        var clean = PutQuery(rig.Area, "clean.md", "SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = :PLANT_CD");
        var literal = PutQuery(rig.Area, "literal.md", "SELECT * FROM EMP WHERE DEPTNO = 10");
        var reports = new List<WikiIngestState>();

        var outcome = await rig.Flow.ReIngestAsync(rig.Area, [clean, literal], new SyncProgress(o => reports.Add(o.State)), CancellationToken.None);

        Assert.Equal(WikiIngestState.Done, outcome.State);
        Assert.StartsWith(WikiText.F(RegisterText.ValuesLeft, 1), outcome.Message, StringComparison.Ordinal);
        var ingest = Assert.Single(rig.Runner.Requests);
        Assert.Equal(WikiToolProfile.Ingest, ingest.Profile);
        Assert.Contains(clean, ingest.Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain(literal, ingest.Prompt, StringComparison.Ordinal);
        Assert.Equal([WikiIngestState.Running, WikiIngestState.Done], reports);
    }

    [Fact]
    public async Task Library_re_ingest_keeps_the_global_ai_off_gate()
    {
        var off = Make(claude: false);
        var file = PutQuery(off.Area, "clean.md", "SELECT * FROM TB_RTN_HDR");
        Assert.Equal(WikiIngestState.Skipped, (await off.Flow.ReIngestAsync(off.Area, [file], null, CancellationToken.None)).State);
        Assert.Empty(off.Runner.Requests);
    }

    [Fact]
    public async Task Library_re_ingest_asks_for_wiki_consent_and_skips_when_refused()
    {
        var refused = Make(claude: true, consented: false);
        refused.Consent.Accept = false;
        var file = PutQuery(refused.Area, "clean.md", "SELECT * FROM TB_RTN_HDR");
        var outcome = await refused.Flow.ReIngestAsync(refused.Area, [file], null, CancellationToken.None);
        Assert.Equal(WikiIngestState.Skipped, outcome.State);
        Assert.Equal(WikiText.L(RegisterText.ConsentRefused), outcome.Message);
        Assert.Equal(1, refused.Consent.Confirms);
        Assert.Empty(refused.Runner.Requests);

        Assert.Equal(WikiIngestState.Skipped, (await refused.Flow.ReIngestAsync(refused.Area, ["../x.md"], null, CancellationToken.None)).State);
    }

    // ---- 다시 생성 ----

    private static QueryDocument ReadQuery(SqlWikiArea area, string relative) => QueryDocumentFormat.Read(File.ReadAllText(Path.Combine(area.SqlFolder, relative)))!;

    private static void Restate(SqlWikiArea area, string relative, QueryStatus status) =>
        File.WriteAllText(Path.Combine(area.SqlFolder, relative), QueryDocumentFormat.Write(ReadQuery(area, relative) with { Status = status, Question = "앞의 질문" }));

    [Fact]
    public async Task Regenerate_rewrites_the_texts_and_leaves_the_sql_and_shared_queries_alone()
    {
        var rig = Make(claude: true, masker: new MaskerFake());
        await rig.Settings.UpdateAsync(s => s with { Ai = s.Ai with { Wiki = s.Ai.Wiki with { RegisterModel = "claude-sonnet-5-5" } } });
        var mine = PutQuery(rig.Area, "mine.md", "SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'P100'");
        var shared = PutQuery(rig.Area, "shared.md", "SELECT * FROM DEPT");
        Restate(rig.Area, mine, QueryStatus.Personal);
        Restate(rig.Area, shared, QueryStatus.Shared);
        var before = ReadQuery(rig.Area, mine);

        var outcome = await rig.Flow.RegenerateAsync(rig.Area, [mine, shared], null, CancellationToken.None);

        Assert.Equal((1, 0, 1, false), (outcome.Done, outcome.Failed, outcome.Left, outcome.Stopped)); // 값이 든 파일은 정리에 보내지 않는다
        var after = ReadQuery(rig.Area, mine);
        Assert.Equal(("공장별 반품 건수", "확정 건만", QueryStatus.PendingReview), (after.Question, after.Description, after.Status));
        Assert.Equal((before.Sql, before.Author, before.Created, before.Module), (after.Sql, after.Author, after.Created, after.Module));
        Assert.Equal("앞의 질문", ReadQuery(rig.Area, shared).Question);
        var fill = Assert.Single(rig.Runner.Requests);
        Assert.Equal("claude-sonnet-5-5", fill.Model);
        Assert.DoesNotContain("P100", fill.Prompt, StringComparison.Ordinal); // 접속을 모르므로 늘 가린다
        Assert.Contains("commit:regenerate: 공장별 반품 건수", rig.Git.Calls);
    }

    [Fact]
    public async Task Regenerate_ingests_queries_without_values()
    {
        var rig = Make(claude: true, masker: new MaskerFake());
        var clean = PutQuery(rig.Area, "clean.md", "SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = :PLANT_CD");
        var steps = new List<WikiRegenerateStep>();

        var outcome = await rig.Flow.RegenerateAsync(rig.Area, [clean], new SyncSteps(steps.Add), CancellationToken.None);

        Assert.Equal((1, 0, 0), (outcome.Done, outcome.Failed, outcome.Left));
        Assert.Equal([WikiToolProfile.ReadOnly, WikiToolProfile.Ingest], rig.Runner.Requests.Select(r => r.Profile));
        Assert.Contains(clean, rig.Runner.Requests[1].Prompt, StringComparison.Ordinal);
        Assert.Equal([new WikiRegenerateStep(1, 1, false), new WikiRegenerateStep(1, 1, true)], steps);
    }

    [Fact]
    public async Task Regenerate_does_nothing_without_ai_or_consent()
    {
        var off = Make(claude: false);
        var file = PutQuery(off.Area, "a.md", "SELECT * FROM DEPT");
        Assert.Equal(new WikiRegenerateOutcome(0, 0, RegisterText.NoAiRegenerate), await off.Flow.RegenerateAsync(off.Area, [file], null, CancellationToken.None));
    }

    [Fact]
    public async Task Regenerate_stops_when_consent_is_refused()
    {
        var rig = Make(claude: true, masker: new MaskerFake(), consented: false);
        rig.Consent.Accept = false;
        var file = PutQuery(rig.Area, "a.md", "SELECT * FROM DEPT");

        var outcome = await rig.Flow.RegenerateAsync(rig.Area, [file], null, CancellationToken.None);

        Assert.Equal((0, RegisterText.ConsentRefused), (outcome.Done, outcome.Note));
        Assert.Empty(rig.Runner.Requests);
        Assert.Equal("반품 건수", ReadQuery(rig.Area, file).Question);
    }

    [Fact]
    public async Task Cancelled_regenerate_says_it_stopped()
    {
        var rig = Make(claude: true, masker: new MaskerFake());
        var file = PutQuery(rig.Area, "a.md", "SELECT * FROM DEPT");
        using var stop = new CancellationTokenSource();

        var outcome = await rig.Flow.RegenerateAsync(rig.Area, [file], new SyncSteps(_ => stop.Cancel()), stop.Token);

        Assert.True(outcome.Stopped || outcome.Done == 1); // 멈춤이 늦으면 한 건은 끝날 수 있다
        Assert.Equal(outcome.Done, rig.Runner.Requests.Count(r => r.Profile == WikiToolProfile.Ingest)); // 저장한 것만 정리한다
    }

    private sealed class SyncSteps(Action<WikiRegenerateStep> report) : IProgress<WikiRegenerateStep>
    {
        public void Report(WikiRegenerateStep value) => report(value);
    }

    private sealed class SyncProgress(Action<WikiIngestOutcome> report) : IProgress<WikiIngestOutcome>
    {
        public void Report(WikiIngestOutcome value) => report(value);
    }

    [Fact]
    public async Task Run_without_a_wiki_entry_for_the_area_skips_fill_and_ingest()
    {
        var rig = Make(claude: true, wikiEntry: false);
        rig.Dialogs.Question = "공장별 반품";

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR"), CancellationToken.None);

        Assert.Empty(rig.Runner.Requests);
        Assert.Equal(0, rig.Consent.Confirms);
        Assert.Equal(WikiText.L(RegisterText.ConsentRefused), Assert.Single(rig.Dialogs.Notices).Text);
    }

    [Fact]
    public async Task Run_without_ai_does_not_ask_for_wiki_consent()
    {
        var rig = Make(claude: false, consented: false);
        rig.Dialogs.Question = "공장별 반품";

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR"), CancellationToken.None);

        Assert.Equal(0, rig.Consent.Confirms);
    }

    // ---- 값을 가리는 접속은 값이 남은 쿼리를 넣지 않는다(I1) ----

    [Fact]
    public async Task Run_on_a_masking_connection_leaves_a_query_with_remaining_literals_out_of_the_ingest()
    {
        var rig = Make(claude: true, masker: new MaskerFake(), maskSetting: true);

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'P100' AND USE_YN = 'Y'"), CancellationToken.None); // 'Y' 는 기본 해제라 남는다

        var saved = QueryDocumentFormat.Read(File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(rig.Area.SqlFolder, "queries", "m26"), "*.md"))))!;
        Assert.Contains("'Y'", saved.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest);
        Assert.Single(rig.Git.Calls, c => c.StartsWith("commit:register: ", StringComparison.Ordinal)); // 저장·기록은 한다
        Assert.Equal([WikiText.F(RegisterText.ValuesLeft, 1)], rig.Dialogs.Notices.Select(n => n.Text));
    }

    [Fact]
    public async Task Run_on_a_masking_connection_leaves_a_query_with_a_value_comment_out_of_the_ingest()
    {
        var rig = Make(claude: true, environment: ConnectionEnvironment.Production, masker: new MaskerFake());

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR -- 공장 100 만\nWHERE PLANT_CD = 'P100'"), CancellationToken.None);

        Assert.DoesNotContain(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest);
        Assert.Contains(WikiText.F(RegisterText.ValuesLeft, 1), rig.Dialogs.Notices.Select(n => n.Text));
    }

    [Fact]
    public async Task Run_on_a_non_masking_connection_ingests_a_query_with_literals()
    {
        var rig = Make(claude: true);

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR WHERE USE_YN = 'Y'"), CancellationToken.None);

        Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest);
    }

    // ---- git 이 없는 폴더(C1) ----

    [Fact]
    public async Task Run_without_git_in_the_sql_folder_saves_and_skips_the_ingest_with_a_notice()
    {
        var rig = Make(claude: true);
        rig.Git.IsRepo = false;

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR"), CancellationToken.None);

        Assert.Single(Directory.GetFiles(Path.Combine(rig.Area.SqlFolder, "queries", "m26"), "*.md"));
        Assert.Empty(rig.Git.Calls);
        Assert.DoesNotContain(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest);
        var notice = Assert.Single(rig.Dialogs.Notices);
        Assert.Equal(WikiText.L(RegisterText.NoRepository), notice.Text);
        Assert.False(notice.Failure);
    }

    // ---- 주 위키 폴더(M6) ----

    [Fact]
    public async Task Run_does_not_open_a_main_wiki_folder_that_is_not_an_attached_wiki()
    {
        var main = Path.Combine(_root, "team-wiki");
        Directory.CreateDirectory(main);
        var rig = Make(claude: true, mainWiki: main, mainWikiEntry: false);

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR"), CancellationToken.None);

        var fill = Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.ReadOnly);
        Assert.Null(fill.ReadDirectories);
        Assert.DoesNotContain(main, fill.Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_does_not_open_a_main_wiki_folder_that_does_not_exist()
    {
        var main = Path.Combine(_root, "gone-wiki");
        var rig = Make(claude: true, mainWiki: main);

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR"), CancellationToken.None);

        Assert.Null(Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.ReadOnly).ReadDirectories);
    }

    [Fact]
    public Task Replacing_selected_area_keeps_area_and_module_untouched() => HeadlessHost.Run(async () =>
    {
        var area = new SqlWikiArea(Guid.NewGuid(), "반품", ReadyHome("반품"));
        var config = new SqlWikiConfig(1, "karpathy", "반품", ["m26"], "oracle", null, AiWikiSettings.DefaultTimeoutSeconds);
        var otherHome = Path.Combine(_root, "반품2");
        Directory.CreateDirectory(Path.Combine(otherHome, SqlWikiLayout.FolderName));
        File.WriteAllText(Path.Combine(otherHome, SqlWikiLayout.FolderName, SqlWikiLayout.ConfigFile), SqlWikiConfig.Write(config with { Modules = ["x1", "x2"] }));
        var moved = area with { Home = otherHome }; // 같은 업무(id)를 다른 홈으로 다시 연결
        var vm = new WikiRegisterViewModel(
            new WikiRegisterSource("SELECT * FROM TB_RTN_HDR", Conn, "DEV", "oracle", false, null), area, [area], config, "tester", new DateOnly(2026, 12, 15))
        {
            AddArea = _ => Task.FromResult<SqlWikiArea?>(moved),
        };
        var window = new WikiRegisterWindow { DataContext = vm };
        window.Show();
        await Task.Yield();
        HeadlessHost.Settle(window);

        await vm.AddAreaCommand.ExecuteAsync(null);
        HeadlessHost.Settle(window);

        Assert.NotNull(vm.Area);
        Assert.Equal(moved, vm.Area);
        Assert.Equal([moved], vm.Areas);
        Assert.Same(vm.Area, window.FindControl<ComboBox>("AreaBox")!.SelectedItem);
        Assert.Equal(["x1", "x2"], vm.Modules);
        Assert.Equal("x1", vm.Module);
        Assert.False(vm.IsUserEdited(WikiRegisterViewModel.ModuleField)); // 목록이 바뀌며 다시 써 넣은 값은 사람이 고친 것이 아니다
        Assert.False(vm.AreaMissing);

        vm.Area = null!; // 고르기가 항목을 잃으면 null 을 써 넣는다
        Assert.Equal(moved, vm.Area);
        window.Close();
    });

    [Fact]
    public async Task Cancel_saves_nothing_and_skips_notices()
    {
        var rig = Make(claude: true);
        rig.Dialogs.Cancel = true;

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR"), CancellationToken.None);

        Assert.Empty(rig.Git.Calls);
        Assert.Empty(rig.Dialogs.Notices);
        Assert.DoesNotContain(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest);
    }

    [Fact]
    public async Task Closed_tab_gets_no_notice()
    {
        var rig = Make(claude: true);
        rig.Dialogs.TabOpen = false;

        await rig.Flow.RunAsync(rig.Editor("SELECT * FROM TB_RTN_HDR"), CancellationToken.None);

        Assert.Single(rig.Runner.Requests, r => r.Profile == WikiToolProfile.Ingest); // 넣기는 한다
        Assert.Empty(rig.Dialogs.Notices);
    }

    [Fact]
    public Task Window_renders_headless() => HeadlessHost.Run(async () =>
    {
        var home = ReadyHome("반품");
        var area = new SqlWikiArea(Guid.NewGuid(), "반품", home);
        var config = new SqlWikiConfig(1, "karpathy", "반품", ["m26"], "oracle", null, AiWikiSettings.DefaultTimeoutSeconds);
        var vm = new WikiRegisterViewModel(
            new WikiRegisterSource("SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'P100'", Conn, "DEV", "oracle", false, null), area, [area], config, "tester", new DateOnly(2026, 12, 15));
        var window = new WikiRegisterWindow { DataContext = vm };
        window.Show();
        await Task.Yield();
        HeadlessHost.Settle(window);

        foreach (var name in ControlNames)
        {
            Assert.NotNull(window.FindControl<Control>(name));
        }

        Assert.False(window.FindControl<Button>("RegisterButton")!.IsEffectivelyEnabled); // 질문이 비었다
        vm.Question = "공장별 반품";
        HeadlessHost.Settle(window);
        Assert.True(window.FindControl<Button>("RegisterButton")!.IsEffectivelyEnabled);
        Assert.Contains("question: 공장별 반품", window.FindControl<TextBox>("PreviewBox")!.Text, StringComparison.Ordinal);
        window.Close();
    });

    [Fact]
    public Task Make_default_box_is_hidden_without_a_connection() => HeadlessHost.Run(async () =>
    {
        var home = ReadyHome("반품");
        var area = new SqlWikiArea(Guid.NewGuid(), "반품", home);
        var config = new SqlWikiConfig(1, "karpathy", "반품", ["m26"], "oracle", null, AiWikiSettings.DefaultTimeoutSeconds);
        foreach (var (connection, visible) in new (Guid?, bool)[] { (Conn, true), (null, false), (Guid.Empty, false) })
        {
            var vm = new WikiRegisterViewModel(
                new WikiRegisterSource("SELECT * FROM TB_RTN_HDR", connection, null, "oracle", false, null), area, [area], config, "tester", new DateOnly(2026, 12, 15));
            Assert.Equal(visible, vm.CanMakeDefault);
            var window = new WikiRegisterWindow { DataContext = vm };
            window.Show();
            await Task.Yield();
            HeadlessHost.Settle(window);
            Assert.Equal(visible, window.FindControl<CheckBox>("MakeDefaultBox")!.IsVisible);
            window.Close();
        }
    });

    // ---- 꾸러미 ----

    private string ReadyHome(string name)
    {
        var home = Path.Combine(_root, name);
        SqlWikiScaffold.Create(new SqlWikiSetup(name, home, WikiAgentKind.ClaudeCode, WikiMode.Skill, "oracle", ["m26"], null, 600, null), new DateOnly(2026, 12, 15));
        return home;
    }

    private sealed record Rig(WikiRegisterFlow Flow, FakeDialogs Dialogs, FakeGit Git, FakeRunner Runner, SqlWikiArea Area, ConsentDialogs Consent, SettingsService Settings, SqlWikiArea Other)
    {
#pragma warning disable CA1822 // 꾸러미에서 부르는 쪽이 읽기 쉽게 인스턴스로 둔다.
        public SqlEditorViewModel Editor(string text) => new(Guid.NewGuid(), text) { ConnectionProfileId = Conn };
#pragma warning restore CA1822
    }

    private Rig Make(
        bool claude,
        ConnectionEnvironment environment = ConnectionEnvironment.Development,
        ISqlLiteralMasker? masker = null,
        IReadOnlyList<ConnectionProfile>? profiles = null,
        string? mainWiki = null,
        Dbms dbms = Dbms.Oracle,
        AiAccessLevel? access = null,
        bool consented = true,
        bool wikiEntry = true,
        bool mainWikiEntry = true,
        bool maskSetting = false,
        WikiTabOrigins? origins = null)
    {
        var home = ReadyHome("반품");
        if (mainWiki is not null)
        {
            var path = Path.Combine(home, SqlWikiLayout.FolderName, SqlWikiLayout.ConfigFile);
            var config = SqlWikiConfig.Read(File.ReadAllText(path))!;
            File.WriteAllText(path, SqlWikiConfig.Write(config with { MainWikiFolder = mainWiki }));
        }

        var area = new SqlWikiArea(Guid.NewGuid(), "반품", home);
        var other = new SqlWikiArea(Guid.NewGuid(), "물류", ReadyHome("물류"));
        List<AiWikiEntry> entries = wikiEntry ? [SqlWikiEntry(area, consented)] : [];
        if (mainWiki is not null && mainWikiEntry)
        {
            entries.Add(new AiWikiEntry(Guid.NewGuid(), "팀 위키", mainWiki, WikiMode.Index, null, WikiAgentKind.ClaudeCode, null));
        }

        var ai = new AiSettings
        {
            Driver = claude ? AiDriverKind.ClaudeCode : AiDriverKind.None,
            MaskLiterals = maskSetting,
            Wiki = new AiWikiSettings().WithArea(area).WithArea(other).WithAreaFor(Conn, area.Id) with { Entries = entries },
        };
        var store = new InMemorySettingsStore { Current = new AppSettings { Ai = ai } };
        var settings = new SettingsService(store);
        settings.LoadAsync().GetAwaiter().GetResult();

        var git = new FakeGit();
        var runner = new FakeRunner();
        var dialogs = new FakeDialogs();
        var consent = new ConsentDialogs();
        var connections = new FakeConnections(profiles ?? [new ConnectionProfile("DEV", "scott", "db.example.com:1521/DEV", Id: Conn, Environment: environment, AiAccess: access, Dbms: dbms)]);
        var service = new WikiRegisterService(settings, git, runner);
        var gate = new WikiConsentGate(new WikiAttachFlow(new WikiFolderScanner(), settings, consent));
        var flow = new WikiRegisterFlow(settings, dialogs, new WikiFolderScanner(), service, runner, masker, git, connections, gate, origins);
        return new Rig(flow, dialogs, git, runner, area, consent, settings, other);
    }

    /// <summary>업무 준비가 더하는 「&lt;업무&gt; · SQL」 위키 항목(① 스킬 /sql). <paramref name="consented"/> 면 지금 폴더의 지문으로 확인해 둔 항목.</summary>
    internal static AiWikiEntry SqlWikiEntry(SqlWikiArea area, bool consented)
    {
        var scan = new WikiFolderScanner().Scan(area.SqlFolder);
        var skill = scan.Skills.First(k => k.Agent == WikiAgentKind.ClaudeCode && k.Name == "sql");
        var hash = consented ? WikiConsent.Fingerprint(scan.Folder, WikiMode.Skill, skill, null) : null;
        return new AiWikiEntry(Guid.NewGuid(), area.Name + " · SQL", scan.Folder, WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, hash);
    }

    /// <summary>위키 사용 확인 창(진짜 <see cref="WikiAttachFlow.EnsureConsentAsync"/> 가 띄운다)의 가짜: 뜬 횟수를 세고 <see cref="Accept"/> 로 답한다.</summary>
    internal sealed class ConsentDialogs : IWikiDialogs
    {
        public int Confirms { get; private set; }

        public bool Accept { get; set; }

        public Task<string?> PickFolderAsync(CancellationToken ct, string? title = null) => Task.FromResult<string?>(null);

        public Task<WikiMethodChoice?> ChooseMethodAsync(WikiMethodRequest request, CancellationToken ct) => Task.FromResult<WikiMethodChoice?>(null);

        public Task<bool> ConfirmAsync(WikiConsentRequest request, CancellationToken ct)
        {
            Confirms++;
            return Task.FromResult(Accept);
        }

        public Task<string?> RenameAsync(WikiRenameRequest request, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<int?> ChooseTimeoutAsync(int currentSeconds, CancellationToken ct) => Task.FromResult<int?>(null);
    }

    internal sealed class FakeDialogs : IWikiRegisterDialogs
    {
        public List<(SqlEditorViewModel Tab, string Text, bool Failure)> Notices { get; } = [];

        public WikiRegisterViewModel? Shown { get; private set; }

        public string? Question { get; set; }

        public bool Cancel { get; set; }

        public SqlWikiArea? PickArea { get; set; }

        public bool MakeDefault { get; set; }

        public bool TabOpen { get; set; } = true;

        public int SetupCalls { get; private set; }

        public SqlWikiSetupResult? SetupResult { get; init; }

        public Task<SqlWikiSetupResult?> SetupAsync(SqlWikiSetupRequest request, CancellationToken ct)
        {
            SetupCalls++;
            return Task.FromResult(SetupResult);
        }

        public Task<string?> PickSqlFolderAsync(TopLevel? owner, CancellationToken ct) => Task.FromResult<string?>(null);

        /// <summary>폴더로 만든 뒤 연 자동 등록 창(업무, 접속, 폴더).</summary>
        public List<(SqlWikiArea Area, Guid? ConnectionId, string? Folder)> Imports { get; } = [];

        public void OpenAutoRegister(SqlWikiArea area, Guid? connectionId, string? folder) => Imports.Add((area, connectionId, folder));

        public Task<IReadOnlyList<string>> PickSqlFilesAsync(Avalonia.Controls.TopLevel? owner, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);

        public IReadOnlyList<WikiAutoRegisterTab> OpenSqlTabs() => [];

        public async Task<WikiRegisterResult?> RegisterAsync(WikiRegisterViewModel model, CancellationToken ct)
        {
            Shown = model;
            var until = DateTime.UtcNow.AddSeconds(10);
            while (model.IsFilling && DateTime.UtcNow < until)
            {
                await Task.Delay(10, ct);
            }

            if (Cancel)
            {
                return null;
            }

            if (Question is not null)
            {
                model.Question = Question;
            }

            if (PickArea is { } pick)
            {
                model.Area = pick;
            }

            model.MakeDefaultForConnection = MakeDefault;
            return model.CanRegister ? new WikiRegisterResult(model.BuildDocument(), model.Area, model.MakeDefaultForConnection) : null;
        }

        public bool IsOpen(SqlEditorViewModel tab) => TabOpen;

        public void Notify(SqlEditorViewModel tab, string text, bool failure) => Notices.Add((tab, text, failure));

        public List<(string Text, bool Failure)> Messages { get; } = [];

        public void Message(string text, bool failure) => Messages.Add((text, failure));
    }

    internal sealed class FakeGit : ILocalGit
    {
        public List<string> Calls { get; } = [];

        public Task<GitOutcome> InitAsync(string folder, CancellationToken ct) => Task.FromResult(new GitOutcome(true, ""));

        public Task<GitOutcome> CommitAllAsync(string folder, string message, string author, CancellationToken ct)
        {
            lock (Calls) Calls.Add("commit:" + message);
            return Task.FromResult(new GitOutcome(true, ""));
        }

        public Task<GitOutcome> ResetHardAsync(string folder, CancellationToken ct) => Task.FromResult(new GitOutcome(true, ""));

        public bool IsRepo { get; set; } = true;

        public Task<bool> IsRepositoryAsync(string folder) => Task.FromResult(IsRepo);

        public Task<GitOutcome> RestoreAsync(string folder, string relativePath, CancellationToken ct)
        {
            lock (Calls) Calls.Add("restore:" + relativePath);
            return Task.FromResult(new GitOutcome(true, ""));
        }

        public Task<string?> UserNameAsync(CancellationToken ct) => Task.FromResult<string?>("tester");
    }

    internal sealed class FakeRunner : IWikiAgentRunner
    {
        private static readonly string FillAnswer =
            "```" + SqlFillAnswer.Fence + "\n{\"question\":\"공장별 반품 건수\",\"description\":\"확정 건만\",\"module\":\"M26\",\"concepts\":[\"반품\"],\"newConcepts\":[]}\n```";

        public List<WikiRunRequest> Requests { get; } = [];

        public async IAsyncEnumerable<AiEvent> RunAsync(WikiRunRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            lock (Requests) Requests.Add(request);
            await Task.Yield();
            yield return new AiStarted(null);
            yield return new AiFinal(request.Profile == WikiToolProfile.ReadOnly ? FillAnswer : "ok", null, null);
        }
    }

    private sealed class FakeConnections(IReadOnlyList<ConnectionProfile> profiles) : IConnectionStore
    {
        public Task<StoredDocument<ConnectionsDocument>> LoadAsync(CancellationToken ct) =>
            Task.FromResult(new StoredDocument<ConnectionsDocument>(new ConnectionsDocument { Profiles = profiles }));

        public Task SaveAsync(ConnectionsDocument document, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>작은따옴표 문자열을 <c>:v1</c>… 로 가리는 시험용 가림.</summary>
    private sealed class MaskerFake : ISqlLiteralMasker
    {
        public LiteralVault CreateVault(string statementText) => new();

        public SqlMaskResult Mask(string sql, LiteralVault vault)
        {
            var n = 0;
            return SqlMaskResult.Ok(System.Text.RegularExpressions.Regex.Replace(sql, "'[^']*'", _ => ":v" + ++n));
        }

        public SqlRestoreResult Restore(string sql, LiteralVault vault) => throw new NotSupportedException();

        public string MaskPredicate(string predicate, LiteralVault vault) => predicate;
    }

    private sealed class PiecesSurface(params TextRange[] pieces) : IEditorSurface
    {
        public int CursorCount => 1;

        public bool HasExtraSelection => false;

        public IReadOnlyList<TextRange> SelectionSegments { get; } = pieces;

        public int FirstVisibleLine => 1;

        public void Cut()
        {
        }

        public void Copy()
        {
        }

        public void Paste()
        {
        }

        public void SelectAll()
        {
        }

        public void SelectRange(int start, int length)
        {
        }

        public void ScrollToLine(int line)
        {
        }

        public void Fold(FoldAction action)
        {
        }

        public void AddCursor(int direction)
        {
        }

        public void ShowFind(bool replace)
        {
        }

        public void FocusEditor()
        {
        }
    }
}
