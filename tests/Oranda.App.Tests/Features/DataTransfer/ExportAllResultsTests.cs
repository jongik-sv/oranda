using System.IO.Compression;
using System.Xml.Linq;
using Oranda.App.Features.DataTransfer;
using Oranda.App.Features.ResultGrid;
using Oranda.Core.Execution;
using Oranda.Core.Grid;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Transfer;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.DataTransfer;

/// <summary>
/// F5 로 낸 여러 결과를 한 번에 내보내기: 「대상」 고르기(결과가 둘 이상일 때만), 선택한 셀 끄기, Excel 은 시트별 한 파일,
/// INSERT 는 주석 달린 묶음들의 한 파일, 그 밖은 결과마다 파일 하나, 한 결과가 실패해도 나머지는 남기고 알리기.
/// </summary>
[Collection("ExcelExportStatics")]
public sealed class ExportAllResultsTests : IDisposable
{
    private static readonly ResultColumn[] DeptCols =
    [
        new(0, "DEPTNO", "NUMBER", ColumnDataKind.Number) { BaseTable = "DEPT" },
        new(1, "DNAME", "VARCHAR2", ColumnDataKind.Text) { BaseTable = "DEPT" },
    ];

    private static readonly ResultColumn[] NoTableCols =
    [
        new(0, "N", "NUMBER", ColumnDataKind.Number),
    ];

    private static readonly DateTime Now = new(2026, 10, 25, 9, 8, 7);

    private readonly TempDirectory _dir = new("oranda-export-all-");
    private readonly List<string> _notes = [];
    private readonly List<string> _opened = [];
    private readonly Action<string>? _oldNotify = DataTransferCommands.Notify;
    private readonly Func<string, bool> _oldOpen = ExportRunner.OpenFile;
    private readonly string? _oldFolder = ExcelExportPlan.LastFolder;
    private readonly TransferFormat? _oldFormat = ExcelExportPlan.LastFormat;
    private readonly bool? _oldOpenAfter = ExcelExportPlan.LastOpenAfter;
    private readonly List<ResultGridModel> _grids = [];

    public ExportAllResultsTests()
    {
        Directory.CreateDirectory(_dir);
        DataTransferCommands.Notify = _notes.Add;
        ExportRunner.OpenFile = p => { _opened.Add(p); return true; };
        ExcelExportPlan.LastFolder = _dir;
        ExcelExportPlan.LastFormat = null;
        ExcelExportPlan.LastOpenAfter = null;
    }

    public void Dispose()
    {
        DataTransferCommands.Notify = _oldNotify;
        ExportRunner.OpenFile = _oldOpen;
        ExcelExportPlan.LastFolder = _oldFolder;
        ExcelExportPlan.LastFormat = _oldFormat;
        ExcelExportPlan.LastOpenAfter = _oldOpenAfter;
        foreach (var g in _grids)
        {
            g.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        try
        {
            _dir.Dispose();
        }
        catch (IOException)
        {
            // 임시 폴더 정리 실패는 무시한다.
        }
    }

    private async Task<ResultGridModel> GridAsync(ResultColumn[] cols, int rows)
    {
        var data = Enumerable.Range(0, rows).Select(i => cols.Select(c => c.Kind == ColumnDataKind.Number ? (object?)(decimal)(i + 10) : "v" + i).ToArray()).ToArray();
        var m = new ResultGridModel(new ExportDialogTests.MemResult(cols, data), pageSize: 500);
        await m.LoadFirstPageAsync();
        _grids.Add(m);
        return m;
    }

    private static ExportSource Source(string sql) =>
        new(new ExportDialogTests.StubSession(), new SqlStatement(sql, default, StatementKind.Query), new Dictionary<string, BindValue>());

    /// <summary>결과 셋: 결과 1 = EMP 3행, 결과 2 = DEPT 2행, 결과 3 = 표를 모르는 1행.</summary>
    private async Task<List<ExportResultItem>> ThreeAsync(params string[] titles)
    {
        var emp = await GridAsync(ExportDialogTests.Cols, 3);
        var dept = await GridAsync(DeptCols, 2);
        var other = await GridAsync(NoTableCols, 1);
        titles = titles.Length == 3 ? titles : ["결과 1", "결과 2", "결과 3"];
        return
        [
            new(titles[0], Source("SELECT *\n  FROM emp"), emp),
            new(titles[1], Source("SELECT * FROM dept"), dept),
            new(titles[2], Source("SELECT 1 n FROM dual"), other),
        ];
    }

    private static ExportDialogViewModel Dialog(IDataTransferService service, List<ExportResultItem> results, TransferFormat format, bool openAfter = false) =>
        new(service, results[0].Source, results[0].Grid, format, openAfter, Now, results);

    // ---- 고르기 ----

    [Fact]
    public async Task The_target_choice_appears_only_with_more_than_one_result()
    {
        var results = await ThreeAsync();
        using var one = Dialog(new ExportDialogTests.RecordingTransfer(), results.Take(1).ToList(), TransferFormat.Csv);
        Assert.False(one.HasMultipleResults);
        one.IsAllResults = true;
        Assert.False(one.ExportAll);

        using var none = new ExportDialogViewModel(new ExportDialogTests.RecordingTransfer(), results[0].Source, results[0].Grid, TransferFormat.Csv, now: Now);
        Assert.False(none.HasMultipleResults);

        using var three = Dialog(new ExportDialogTests.RecordingTransfer(), results, TransferFormat.Csv);
        Assert.True(three.HasMultipleResults);
        Assert.True(three.IsThisResult);
        Assert.Contains("3개", three.AllResultsLabel, StringComparison.Ordinal);
        three.IsAllResults = true;
        Assert.True(three.ExportAll);
        Assert.False(three.IsThisResult);
    }

    [Fact]
    public async Task All_results_disables_selected_cells_and_moves_the_scope_off_it()
    {
        var results = await ThreeAsync();
        results[0].Grid.SelectCell(new GridCell(0, 0));
        results[0].Grid.ExtendTo(new GridCell(1, 1));
        using var vm = Dialog(new ExportDialogTests.RecordingTransfer(), results, TransferFormat.Csv);
        vm.IsSelection = true;
        Assert.True(vm.SelectionEnabled);

        vm.IsAllResults = true;

        Assert.False(vm.SelectionEnabled);
        Assert.NotEqual(ExcelExportScope.Selection, vm.Scope);
        Assert.True(vm.IsAllRows); // 전체 행·불러온 행은 모든 결과에 그대로 쓴다
        Assert.Contains("결과마다", vm.LoadedLabel, StringComparison.Ordinal);

        vm.IsThisResult = true;
        Assert.True(vm.SelectionEnabled);
        Assert.Contains("3행", vm.LoadedLabel, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Per_file_formats_turn_the_save_location_into_a_folder_and_back()
    {
        var results = await ThreeAsync();
        using var vm = Dialog(new ExportDialogTests.RecordingTransfer(), results, TransferFormat.Csv);
        Assert.Equal(Path.Combine(_dir, "EMP_20261025_090807.csv"), vm.FilePath);

        vm.IsAllResults = true;
        Assert.True(vm.IsFolderTarget);
        Assert.Equal(_dir, vm.FilePath);
        Assert.Null(vm.PathError);
        Assert.True(vm.ShowFolderHint);

        vm.Format = TransferFormat.Xlsx; // 한 파일에 모으는 형식은 다시 파일(모든 결과의 기본 이름)
        Assert.False(vm.IsFolderTarget);
        Assert.Equal(Path.Combine(_dir, "조회결과_20261025_090807.xlsx"), vm.FilePath);
        Assert.False(vm.ShowSheetName);

        vm.IsThisResult = true;
        Assert.Equal(Path.Combine(_dir, "EMP_20261025_090807.xlsx"), vm.FilePath);
        Assert.True(vm.ShowSheetName);

        vm.Format = TransferFormat.Insert;
        Assert.True(vm.ShowInsertTableBox);
        vm.IsAllResults = true;
        Assert.False(vm.ShowInsertTableBox);
        Assert.True(vm.ShowInsertTables);
        Assert.Equal(["결과 1", "결과 2", "결과 3"], vm.InsertTargets.Select(t => t.Title));
        Assert.Equal(["EMP", "DEPT", ""], vm.InsertTargets.Select(t => t.Name)); // 결과 3(SELECT 1 n FROM dual)은 계산식 열 → 비워 둔다

        vm.Format = TransferFormat.Json;
        Assert.True(vm.IsFolderTarget);
        vm.FilePath = Path.Combine(_dir, "없는폴더");
        Assert.Contains("폴더가 없습니다", vm.PathError, StringComparison.Ordinal);
        Assert.False(vm.StartCommand.CanExecute(null));
    }

    [Fact]
    public Task Results_come_from_the_query_tabs_in_order_and_only_plain_queries_are_rerun() => Oranda.App.Tests.Features.SqlEditor.Ui.Run(() =>
    {
        var tabs = new Oranda.App.Features.Execution.ResultTabsViewModel();
        var emp = tabs.AddQuery(new ExportDialogTests.MemResult(ExportDialogTests.Cols, []), "결과 1", new SqlStatement("SELECT * FROM emp", default, StatementKind.Query) { Verb = "SELECT" });
        tabs.AddMessage("메시지", "1행이 갱신되었습니다.", isError: false);
        tabs.AddQuery(new ExportDialogTests.MemResult(DeptCols, []), "부모: DEPT", new SqlStatement("SELECT * FROM dept", default, StatementKind.Query), closable: true);
        tabs.AddQuery(new ExportDialogTests.MemResult(NoTableCols, []), ":C", new SqlStatement("BEGIN OPEN :c FOR SELECT 1 n FROM dual; END;", default, StatementKind.PlSql));
        var dept = tabs.AddQuery(new ExportDialogTests.MemResult(DeptCols, []), "결과 2", new SqlStatement("SELECT * FROM dept", default, StatementKind.Query) { Verb = "SELECT" });
        var session = new ExportDialogTests.StubSession();

        var items = DataTransferCommands.ResultsOf(tabs, null, session, dept.Pane!.Model!);

        Assert.NotNull(items);
        Assert.Equal(["결과 1", ":C", "결과 2"], items.Select(i => i.Title)); // 메시지·외래키 따라가기 탭은 빠진다
        Assert.Same(emp.Pane!.Model, items[0].Grid);
        Assert.NotNull(items[0].Source);
        Assert.Null(items[1].Source); // REF CURSOR 의 문장은 PL/SQL 블록이라 다시 실행하지 않는다
        Assert.Equal("SELECT * FROM dept", items[2].Source!.Query.Text);
        Assert.Contains("OPEN :c", items[1].StatementText, StringComparison.Ordinal);

        // 세션을 모르면 다시 읽을 질의가 없다. 내보내기를 연 그리드가 이 결과 영역에 없으면 고를 수 없다.
        Assert.All(DataTransferCommands.ResultsOf(tabs, null, null, dept.Pane.Model!)!, i => Assert.Null(i.Source));
        var stranger = new ResultGridModel(new ExportDialogTests.MemResult(DeptCols, []));
        Assert.Null(DataTransferCommands.ResultsOf(tabs, null, session, stranger));
        tabs.Clear();
    });

    // ---- 이름 규칙 ----

    [Fact]
    public void Sheet_names_are_sanitized_capped_unique_and_in_order()
    {
        var names = XlsxWorkbookMerger.SheetNames(
            ["결과 1", "a/b:c*?[x]", "  ", "RESULT", "result", new string('가', 40), "History", "결과 1"],
            i => "결과 " + i);

        Assert.Equal("결과 1", names[0]);
        Assert.Equal("a_b_c___x_", names[1]);
        Assert.Equal("결과 3", names[2]); // 빈 제목은 번호
        Assert.Equal("RESULT", names[3]);
        Assert.Equal("result (2)", names[4]); // 대소문자 무시로 겹침
        Assert.Equal(new string('가', 31), names[5]);
        Assert.Equal("History_", names[6]);
        Assert.Equal("결과 1 (2)", names[7]);
        Assert.All(names, n => Assert.True(n.Length <= 31));
    }

    [Fact]
    public void File_names_follow_the_tab_titles_and_stay_unique()
    {
        var names = ExportAllPlan.FileNames(["결과 1", "결과 1", "a:b", " ", "RESULT 1"], ".csv");
        Assert.Equal(["결과 1.csv", "결과 1 (2).csv", "a_b.csv", "결과_4.csv", "RESULT 1.csv"], names);
        Assert.Equal(["X.csv", "x (2).csv"], ExportAllPlan.FileNames(["X", "x"], ".csv"));
    }

    // ---- 쓰기 ----

    [Fact]
    public async Task Excel_writes_one_workbook_with_one_sheet_per_result_in_tab_order()
    {
        var results = await ThreeAsync("결과 1", "부서:목록", "결과 1");
        var service = RealTransfer();
        using var vm = Dialog(service, results, TransferFormat.Xlsx, openAfter: true);
        vm.IsAllResults = true;
        vm.IsLoadedRows = true;
        var finished = 0;
        vm.Finished += (_, _) => finished++;

        await vm.StartAsync();

        Assert.False(vm.StatusIsError, vm.Status);
        Assert.Equal(1, finished);
        Assert.Equal(6, vm.RowCount);
        var path = Path.Combine(_dir, "조회결과_20261025_090807.xlsx");
        Assert.Equal([path], _opened);
        var sheets = ReadSheets(path);
        Assert.Equal(["결과 1", "부서_목록", "결과 1 (2)"], sheets.Select(s => s.Name));
        Assert.Contains(">NAME<", sheets[0].Xml, StringComparison.Ordinal);
        Assert.Contains(">DNAME<", sheets[1].Xml, StringComparison.Ordinal);
        Assert.Contains(">N<", sheets[2].Xml, StringComparison.Ordinal);
        Assert.Contains(_notes, n => n.Contains("결과 3개", StringComparison.Ordinal));
        Assert.Empty(Directory.GetFiles(_dir).Where(f => !f.EndsWith(".xlsx", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Insert_writes_one_file_with_a_commented_block_per_result_in_order()
    {
        var results = await ThreeAsync();
        using var vm = Dialog(RealTransfer(), results, TransferFormat.Insert);
        vm.IsAllResults = true;
        vm.IsLoadedRows = true;
        Confirm(vm);

        await vm.StartAsync();

        Assert.False(vm.StatusIsError, vm.Status);
        var text = await File.ReadAllTextAsync(Path.Combine(_dir, "조회결과_20261025_090807.sql"));
        var c1 = text.IndexOf("-- 결과 1: SELECT * FROM emp\n", StringComparison.Ordinal);
        var i1 = text.IndexOf("INSERT INTO EMP (", StringComparison.Ordinal);
        var c2 = text.IndexOf("-- 결과 2: SELECT * FROM dept\n", StringComparison.Ordinal);
        var i2 = text.IndexOf("INSERT INTO DEPT (", StringComparison.Ordinal);
        var c3 = text.IndexOf("-- 결과 3: SELECT 1 n FROM dual\n-- 원본: 계산식 결과(계산식 열) — 대상 테이블은 사용자가 지정함\n", StringComparison.Ordinal);
        var i3 = text.IndexOf("INSERT INTO EMP_SUM (", StringComparison.Ordinal);
        Assert.True(c1 == 0 && c1 < i1 && i1 < c2 && c2 < i2 && i2 < c3 && c3 < i3, text);
        Assert.Equal(3, CountOf(text, "INSERT INTO EMP ("));
        Assert.Equal(2, CountOf(text, "INSERT INTO DEPT ("));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Per_file_formats_write_one_file_per_result_with_unique_names_and_open_the_folder()
    {
        var results = await ThreeAsync("결과 1", "결과 1", "a:b");
        using var vm = Dialog(RealTransfer(), results, TransferFormat.Csv, openAfter: true);
        vm.IsAllResults = true;
        vm.IsLoadedRows = true;

        await vm.StartAsync();

        Assert.False(vm.StatusIsError, vm.Status);
        var files = Directory.GetFiles(_dir).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["a_b.csv", "결과 1 (2).csv", "결과 1.csv"], files);
        Assert.Contains("DNAME", await File.ReadAllTextAsync(Path.Combine(_dir, "결과 1 (2).csv")), StringComparison.Ordinal);
        Assert.Equal([_dir], _opened);
        Assert.Equal(_dir, ExcelExportPlan.LastFolder);
        Assert.Equal(TransferFormat.Csv, ExcelExportPlan.LastFormat);

        // 다시 내보내면 같은 이름이 있다고 미리 알린다(덮어쓰기는 단일 내보내기처럼 막지 않는다).
        using var again = Dialog(RealTransfer(), results, TransferFormat.Csv);
        again.IsAllResults = true;
        Assert.Contains("덮어씁니다", again.PathWarning, StringComparison.Ordinal);
        Assert.True(again.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task All_rows_reruns_each_statement_in_turn_and_falls_back_to_grid_rows_without_a_query()
    {
        var results = await ThreeAsync();
        results[2] = results[2] with { Source = null }; // REF CURSOR 처럼 다시 실행할 수 없는 결과
        var service = new ExportDialogTests.RecordingTransfer();
        using var vm = Dialog(service, results, TransferFormat.Json);
        vm.IsAllResults = true;
        Assert.True(vm.IsAllRows);

        await vm.StartAsync();

        Assert.Equal(2, service.ServerExports);
        Assert.Equal(["N"], service.RowsColumns!.Select(c => c.Name));
        Assert.Equal(3, Directory.GetFiles(_dir).Length);
        Assert.Contains("결과 3", vm.Status, StringComparison.Ordinal);
        Assert.Contains("그리드에 불러온 행", vm.Status, StringComparison.Ordinal);
        Assert.Equal(15, vm.RowCount); // 7 + 7 + 1
    }

    [Theory]
    [InlineData(TransferFormat.Insert)]
    [InlineData(TransferFormat.Xlsx)]
    [InlineData(TransferFormat.Csv)]
    public async Task One_failing_result_is_reported_while_the_others_are_written(TransferFormat format)
    {
        var results = await ThreeAsync();
        using var vm = Dialog(new FailingTransfer(RealTransfer(), "DEPT"), results, format);
        vm.IsAllResults = true;
        vm.IsLoadedRows = true;
        Confirm(vm);
        var finished = 0;
        vm.Finished += (_, _) => finished++;

        await vm.StartAsync();

        Assert.True(vm.StatusIsError);
        Assert.Contains("내보내지 못한 결과: 결과 2: ORA-00942", vm.Status, StringComparison.Ordinal);
        Assert.Equal(0, finished); // 창을 남겨 빠진 결과를 보인다
        Assert.Equal(4, vm.RowCount);
        switch (format)
        {
            case TransferFormat.Insert:
                var text = await File.ReadAllTextAsync(vm.FilePath);
                Assert.Equal(3, CountOf(text, "INSERT INTO EMP ("));
                Assert.Equal(0, CountOf(text, "DEPT ("));
                Assert.DoesNotContain("PARTIAL", text, StringComparison.Ordinal); // 쓰다 만 줄은 잘라 낸다
                Assert.Contains("-- 결과 2: SELECT * FROM dept\n-- 내보내지 못함: ORA-00942", text, StringComparison.Ordinal);
                Assert.Equal(1, CountOf(text, "INSERT INTO EMP_SUM ("));
                break;
            case TransferFormat.Xlsx:
                Assert.Equal(["결과 1", "결과 3"], ReadSheets(vm.FilePath).Select(s => s.Name));
                break;
            default:
                Assert.Equal(["결과 1.csv", "결과 3.csv"], Directory.GetFiles(_dir).Select(Path.GetFileName).Order(StringComparer.Ordinal));
                break;
        }
    }

    [Fact]
    public async Task When_every_result_fails_nothing_is_left_behind()
    {
        var results = await ThreeAsync();
        var service = new ExportDialogTests.RecordingTransfer { Throw = new InvalidOperationException("ORA-01031: 권한이 불충분합니다") };
        using var vm = Dialog(service, results, TransferFormat.Insert);
        vm.IsAllResults = true;
        Confirm(vm);

        await vm.StartAsync();

        Assert.True(vm.StatusIsError);
        Assert.Contains("ORA-01031", vm.Status, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_dir));
        Assert.Null(ExcelExportPlan.LastFormat);
    }

    // ---- 집계·여러 테이블 결과의 INSERT 확인(2026-12-11) ----

    [Fact]
    public async Task All_results_insert_marks_derived_results_and_waits_for_names_and_the_check()
    {
        var results = await ThreeAsync();
        results[1] = results[1] with { Source = Source("SELECT deptno, SUM(sal) total_sal FROM emp GROUP BY deptno") };
        using var vm = Dialog(RealTransfer(), results, TransferFormat.Insert);
        vm.IsAllResults = true;

        Assert.True(vm.ShowInsertTables);
        Assert.True(vm.ShowAllDerivedConfirm);
        Assert.Equal([false, true, true], vm.InsertTargets.Select(t => t.IsDerived));
        Assert.Equal(["EMP", "", ""], vm.InsertTargets.Select(t => t.Name)); // 표 하나의 결과는 지금처럼 기본 이름(고칠 수 있다)
        Assert.Equal("⚠ 집계(SUM)·GROUP BY", vm.InsertTargets[1].Mark);
        Assert.Contains("DNAME ← SUM(sal)", vm.InsertTargets[1].Columns, StringComparison.Ordinal);
        Assert.Equal(string.Empty, vm.InsertTargets[0].Mark);
        Assert.False(vm.Confirmed);
        Assert.False(vm.StartCommand.CanExecute(null));

        vm.InsertTargets[1].Name = "DEPT_SUM";
        vm.InsertTargets[2].Name = "EMP_SUM";
        Assert.False(vm.StartCommand.CanExecute(null)); // 이름만으로는 안 된다
        vm.Confirmed = true;
        Assert.True(vm.StartCommand.CanExecute(null));
        vm.InsertTargets[2].Name = " ";
        Assert.False(vm.StartCommand.CanExecute(null)); // ⚠ 결과 이름은 비울 수 없다
        vm.InsertTargets[2].Name = "EMP_SUM";
        vm.InsertTargets[0].Name = "EMP_COPY";
        vm.IsLoadedRows = true;

        await vm.StartAsync();

        Assert.False(vm.StatusIsError, vm.Status);
        var text = await File.ReadAllTextAsync(vm.FilePath);
        Assert.Equal(3, CountOf(text, "INSERT INTO EMP_COPY ("));
        Assert.Equal(2, CountOf(text, "INSERT INTO DEPT_SUM ("));
        Assert.Contains("-- 결과 2: SELECT deptno, SUM(sal) total_sal FROM emp GROUP BY deptno\n-- 원본: 합계 결과(SUM, GROUP BY) — 대상 테이블은 사용자가 지정함\nINSERT INTO DEPT_SUM (", text, StringComparison.Ordinal);
        Assert.Equal(2, CountOf(text, "-- 원본: ")); // 표 하나의 결과에는 붙이지 않는다

        // 이 결과로 돌아가면 다시 체크해야 한다(확인한 대상이 바뀌었다).
        vm.IsThisResult = true;
        Assert.False(vm.Confirmed);
    }

    [Fact]
    public async Task All_results_insert_without_derived_results_needs_no_check()
    {
        var results = (await ThreeAsync()).Take(2).ToList();
        using var vm = Dialog(RealTransfer(), results, TransferFormat.Insert);
        vm.IsAllResults = true;

        Assert.False(vm.ShowAllDerivedConfirm);
        Assert.True(vm.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task Chat_export_prefill_does_not_tick_the_confirm_box()
    {
        var results = await ThreeAsync();
        using var vm = DataTransferCommands.CreateDialog(new ExportDialogTests.RecordingTransfer(), results[2].Source, results[2].Grid, TransferFormat.Insert, results, all: true);

        Assert.True(vm.IsAllResults);
        Assert.False(vm.Confirmed);
        Assert.True(vm.ShowAllDerivedConfirm);
        Assert.False(vm.StartCommand.CanExecute(null));

        using var single = DataTransferCommands.CreateDialog(new ExportDialogTests.RecordingTransfer(), results[2].Source, results[2].Grid, TransferFormat.Insert, results, all: false);
        Assert.True(single.ShowDerivedWarning);
        Assert.False(single.Confirmed);
        Assert.Equal(string.Empty, single.InsertTableName);
        Assert.False(single.StartCommand.CanExecute(null));
    }

    // ---- 도우미 ----

    /// <summary>INSERT 모든 결과: ⚠ 결과(결과 3 = 계산식 열)에 이름을 넣고 「확인했습니다」 를 체크한다.</summary>
    private static void Confirm(ExportDialogViewModel vm)
    {
        foreach (var target in vm.InsertTargets.Where(t => t.IsDerived))
        {
            target.Name = "EMP_SUM";
        }

        vm.Confirmed = true;
    }

    private static int CountOf(string text, string part)
    {
        var n = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal))
        {
            n++;
        }

        return n;
    }

    private static List<(string Name, string Xml)> ReadSheets(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        XNamespace main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace pkg = "http://schemas.openxmlformats.org/package/2006/relationships";
        XDocument Load(string name)
        {
            using var s = zip.GetEntry(name)!.Open();
            return XDocument.Load(s);
        }

        var rels = Load("xl/_rels/workbook.xml.rels").Root!.Elements(pkg + "Relationship").ToDictionary(r => (string)r.Attribute("Id")!, r => (string)r.Attribute("Target")!);
        Assert.NotNull(zip.GetEntry("xl/styles.xml"));
        Assert.NotNull(zip.GetEntry("[Content_Types].xml"));
        return Load("xl/workbook.xml").Descendants(main + "sheet").Select(s =>
        {
            using var r = new StreamReader(zip.GetEntry("xl/" + rels[(string)s.Attribute(rel + "id")!])!.Open());
            return ((string)s.Attribute("name")!, r.ReadToEnd());
        }).ToList();
    }

    /// <summary>실제 쓰기기를 쓰는 내보내기 서비스(그리드 행 쓰기는 DB 를 부르지 않는다).</summary>
    internal static DataTransferService RealTransfer() =>
        new(new FakeExecutionService(), new FakeMetadataProvider(), new Dialect(), new Converter());

    /// <summary>열의 기준 표가 <paramref name="table"/> 인 결과에서 조금 쓰다가 실패한다.</summary>
    private sealed class FailingTransfer(IDataTransferService inner, string table) : IDataTransferService
    {
        public Task<TransferSummary> ExportAsync(ISession s, SqlStatement query, IReadOnlyDictionary<string, BindValue> binds, ExportOptions options, Stream destination, IProgress<long>? progress, CancellationToken ct) =>
            inner.ExportAsync(s, query, binds, options, destination, progress, ct);

        public async Task<TransferSummary> ExportRowsAsync(IReadOnlyList<ResultColumn> columns, IAsyncEnumerable<IReadOnlyList<object?>> rows, ExportOptions options, Stream destination, IProgress<long>? progress, CancellationToken ct)
        {
            if (columns.Any(c => c.BaseTable == table))
            {
                await destination.WriteAsync("PARTIAL"u8.ToArray(), ct);
                throw new InvalidOperationException("ORA-00942: 테이블 또는 뷰가 존재하지 않습니다\n(두 줄)");
            }

            return await inner.ExportRowsAsync(columns, rows, options, destination, progress, ct);
        }

        public Task<TransferSummary> ImportAsync(ISession s, ImportOptions options, Stream source, IProgress<long>? progress, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    internal sealed class Dialect : IDataTransferDialect
    {
        public string SelectRow(IReadOnlyList<string> literals) => string.Join(", ", literals);

        public string SavepointStatement(string name) => "SAVEPOINT " + name;

        public string RollbackToSavepointStatement(string name) => "ROLLBACK TO " + name;
    }

    internal sealed class Converter : IImportValueConverter
    {
        public ColumnDataKind KindOf(string dataType) => ColumnDataKind.Text;

        public string ToLiteral(ColumnInfo column, object? cell) => "NULL";

        public bool TryConvert(ColumnInfo column, object? cell, out string literal, out string? reason)
        {
            literal = "NULL";
            reason = null;
            return true;
        }
    }
}
