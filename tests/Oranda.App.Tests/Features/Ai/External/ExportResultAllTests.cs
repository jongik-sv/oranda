using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Oranda.App.Features.Ai.External.Run;
using Oranda.App.Features.DataTransfer;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Tests.Features.DataTransfer;
using Oranda.App.Tests.Features.SqlEditor;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Execution;
using Oranda.Core.Grid;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Transfer;
using Oranda.Language.Ai.Handlers.External;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.External;

/// <summary>
/// <c>export_result</c> 의 <c>all</c>(F5 로 낸 결과 전부)와 <c>sql</c>(INSERT 문) 형식: xlsx 는 결과마다 시트 하나인 한 통합 문서(탭 순서), sql 은 한 파일,
/// csv 는 결과마다 파일 하나(새 폴더 또는 그 이름이 없는 폴더), 결과마다의 줄(written/failed/skipped), 한 결과가 실패해도 나머지는 쓴다, 행 값은 돌려주지 않는다.
/// </summary>
[Collection("GridEditStatics")]
[Oranda.App.Tests.TestSupport.ResetUiLanguage]
public sealed class ExportResultAllTests : IDisposable
{
    private static readonly ResultColumn[] EmpCols =
    [
        new(0, "EMPNO", "NUMBER", ColumnDataKind.Number) { BaseTable = "EMP" },
        new(1, "ENAME", "VARCHAR2", ColumnDataKind.Text) { BaseTable = "EMP" },
    ];

    private static readonly ResultColumn[] DeptCols =
    [
        new(0, "DEPTNO", "NUMBER", ColumnDataKind.Number) { BaseTable = "DEPT" },
        new(1, "DNAME", "VARCHAR2", ColumnDataKind.Text) { BaseTable = "DEPT" },
    ];

    private static readonly ResultColumn[] NoTableCols = [new(0, "N", "NUMBER", ColumnDataKind.Number)];

    private readonly TempDirectory _dir = new("oranda-export-all-agent-");
    private readonly List<ResultGridModel> _grids = [];

    public ExportResultAllTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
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

    /// <summary>
    /// 서버 재실행 대신 질의 글로 고른 열·행을 실제 쓰기기로 쓰는 내보내기(xlsx 를 실제로 합쳐 본다). <c>bad_table</c> 은 조금 쓰다가 ORA-00942 로 실패한다.
    /// </summary>
    private sealed class QueryTransfer : IDataTransferService
    {
        private readonly DataTransferService _real = new(new FakeExecutionService(), new FakeMetadataProvider(), new Dialect(), new Converter());

        public List<(string Sql, ExportOptions Options)> Exports { get; } = [];

        /// <summary>쓰기 전에 기다릴 것(취소 시험): 질의 글, 취소 신호.</summary>
        public Func<string, CancellationToken, Task>? During { get; set; }

        public async Task<TransferSummary> ExportAsync(ISession s, SqlStatement query, IReadOnlyDictionary<string, BindValue> binds, ExportOptions options, Stream destination, IProgress<long>? progress, CancellationToken ct)
        {
            Exports.Add((query.Text, options));
            if (During is { } during)
            {
                await during(query.Text, ct);
            }

            if (query.Text.Contains("bad_table", StringComparison.OrdinalIgnoreCase))
            {
                await destination.WriteAsync("PARTIAL"u8.ToArray(), ct);
                throw new InvalidOperationException("ORA-00942: table or view does not exist");
            }

            var (cols, count) = query.Text.Contains("emp", StringComparison.OrdinalIgnoreCase) ? (EmpCols, 3)
                : query.Text.Contains("dept", StringComparison.OrdinalIgnoreCase) ? (DeptCols, 2)
                : (NoTableCols, 1);
            return await _real.ExportRowsAsync(cols, Rows(cols, count), options, destination, progress, ct);
        }

        public Task<TransferSummary> ExportRowsAsync(IReadOnlyList<ResultColumn> columns, IAsyncEnumerable<IReadOnlyList<object?>> rows, ExportOptions options, Stream destination, IProgress<long>? progress, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<TransferSummary> ImportAsync(ISession s, ImportOptions options, Stream source, IProgress<long>? progress, CancellationToken ct) =>
            throw new NotSupportedException();

        private static async IAsyncEnumerable<IReadOnlyList<object?>> Rows(ResultColumn[] cols, int count)
        {
            await Task.Yield();
            for (var i = 0; i < count; i++)
            {
                yield return cols.Select(c => c.Kind == ColumnDataKind.Number ? (object?)(decimal)(i + 10) : "v" + i).ToArray();
            }
        }
    }

    /// <summary>FOR UPDATE 가 든 글만 거부하는 가드(결과마다 거르는지 본다).</summary>
    private sealed class SelectiveGuard : IExternalSelectGuard
    {
        public List<string> Checked { get; } = [];

        public ValueTask<ExternalSelectCheck> CheckAsync(ISession db, string sql, ExternalSelectOptions options, CancellationToken ct)
        {
            Checked.Add(sql);
            return ValueTask.FromResult(sql.Contains("for update", StringComparison.OrdinalIgnoreCase)
                ? new ExternalSelectCheck(ExternalSelectRefusal.Unsafe, "sql_unsafe", "no", null)
                : new ExternalSelectCheck(ExternalSelectRefusal.None, null, null, null));
        }
    }

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed record Setup(RunTabHandlerTests.Env Env, ExportResultHandler Export, QueryTransfer Transfer, SelectiveGuard Guard) : IDisposable
    {
        public void Dispose() => Env.Dispose();
    }

    private async Task<ResultGridModel> GridAsync(ResultColumn[] cols)
    {
        var m = new ResultGridModel(new ExportDialogTests.MemResult(cols, [cols.Select(_ => (object?)1m).ToArray()]), pageSize: 500);
        await m.LoadFirstPageAsync();
        _grids.Add(m);
        return m;
    }

    /// <summary>탭 하나와 그 결과들(제목, 질의 — null 이면 다시 실행할 수 없는 결과, 열).</summary>
    private Task<Setup> SetupAsync(params (string Title, string? Sql, ResultColumn[] Cols)[] results) => SetupAsync("SELECT n FROM sample_orders", results);

    /// <summary>탭 글이 <paramref name="text"/> 인 탭 하나와 그 결과들. 결과 번호는 목록 순서.</summary>
    private async Task<Setup> SetupAsync(string text, params (string Title, string? Sql, ResultColumn[] Cols)[] results)
    {
        var env = new RunTabHandlerTests.Env(text);
        var transfer = new QueryTransfer();
        var guard = new SelectiveGuard();
        var items = new List<ExportResultItem>();
        foreach (var (title, sql, cols) in results)
        {
            var source = sql is null ? null : new ExportSource(env.Rig.Session, new SqlStatement(sql, default, StatementKind.Query), new Dictionary<string, BindValue>());
            items.Add(new ExportResultItem(title, source, await GridAsync(cols)) { Index = items.Count });
        }

        var parts = new ExternalRunParts
        {
            Host = env.Rig.Host, Controller = env.Rig.Controller, Guard = guard, Transfer = transfer, OpenFolder = f => { env.Opened.Add(f); return Task.CompletedTask; },
        };
        var export = new ExportResultHandler(new NoServices()) { Parts = parts, Results = (_, _) => items };
        return new Setup(env, export, transfer, guard);
    }

    private static JsonObject Args(Setup s, string format, string path, bool all = true) =>
        new() { ["tab"] = s.Env.Tab.TabId.ToString(), ["format"] = format, ["out"] = path, ["all"] = all };

    private string[] Leftovers() => Directory.GetFiles(_dir, "*.part", SearchOption.AllDirectories);

    [Fact]
    public Task Xlsx_all_writes_one_workbook_with_a_sheet_per_result_in_tab_order() => Ui.Run(async () =>
    {
        using var s = await SetupAsync(("EMP", "SELECT * FROM emp", EmpCols), ("DEPT", "SELECT * FROM dept", DeptCols));
        var path = Path.Combine(_dir, "all.xlsx");

        var output = await s.Export.ExecuteAsync(s.Env.Call(Args(s, "xlsx", path)), CancellationToken.None);

        Assert.False(output.IsError, output.ErrorMessage);
        var result = output.Result!;
        Assert.Equal("written", result["status"]!.GetValue<string>());
        Assert.Equal(path, result["path"]!.GetValue<string>());
        Assert.Equal(5, result["rows"]!.GetValue<long>());
        Assert.Equal(5, output.RowCount);
        Assert.Equal(2, result["written"]!.GetValue<int>());
        Assert.Equal(0, result["failed"]!.GetValue<int>());
        var lines = result["results"]!.AsArray();
        Assert.Equal(["EMP", "DEPT"], lines.Select(l => l!["sheet"]!.GetValue<string>()));
        Assert.Equal([3L, 2L], lines.Select(l => l!["rows"]!.GetValue<long>()));
        Assert.All(lines, l => Assert.Equal("written", l!["status"]!.GetValue<string>()));
        Assert.DoesNotContain("row_values", result.ToJsonString(), StringComparison.Ordinal); // 행 값은 돌려주지 않는다

        Assert.Equal(["EMP", "DEPT"], ReadSheets(path).Select(x => x.Name));
        Assert.Contains(">ENAME<", ReadSheets(path)[0].Xml, StringComparison.Ordinal);
        Assert.Contains(">DNAME<", ReadSheets(path)[1].Xml, StringComparison.Ordinal);
        Assert.Equal(["SELECT * FROM emp", "SELECT * FROM dept"], s.Guard.Checked); // 다시 읽는 문장마다 가드
        Assert.Empty(Leftovers());
        Assert.False(s.Env.Rig.State.IsBusy(s.Env.Rig.Session.Id));
        Assert.Equal($"저장함 · {path} · 결과 2개 · 5행", s.Env.Tab.AgentBar!.Headline);
    });

    [Fact]
    public Task Sql_single_writes_insert_statements_with_the_grid_table_name() => Ui.Run(async () =>
    {
        using var s = await SetupAsync();
        Assert.False((await s.Env.RunAsync()).IsError); // 탭의 결과 하나(SELECT n FROM sample_orders)
        var path = Path.Combine(_dir, "one.sql");

        var output = await s.Export.ExecuteAsync(s.Env.Call(Args(s, "sql", path, all: false)), CancellationToken.None);

        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Equal("written", output.Result!["status"]!.GetValue<string>());
        Assert.Null(output.Result["results"]); // 한 결과는 예전 모양 그대로
        var (_, options) = Assert.Single(s.Transfer.Exports);
        Assert.Equal(TransferFormat.Insert, options.Format);
        Assert.Equal("TABLE_NAME", options.InsertTableName); // 열에 기준 표가 없다
        Assert.Contains("INSERT INTO TABLE_NAME", await File.ReadAllTextAsync(path), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("path_invalid", (await s.Export.ExecuteAsync(s.Env.Call(Args(s, "sql", Path.Combine(_dir, "one.csv"), all: false)), CancellationToken.None)).ErrorCode);
        Assert.Empty(Leftovers());
    });

    [Fact]
    public Task Sql_single_of_an_aggregated_result_needs_a_table_and_writes_it_with_an_origin_comment() => Ui.Run(async () =>
    {
        using var s = await SetupAsync("SELECT deptno, SUM(sal) total_sal FROM emp GROUP BY deptno");
        Assert.False((await s.Env.RunAsync()).IsError);
        var path = Path.Combine(_dir, "sum.sql");

        var refused = await s.Export.ExecuteAsync(s.Env.Call(Args(s, "sql", path, all: false)), CancellationToken.None);

        Assert.Equal("table_required", refused.ErrorCode);
        Assert.Contains("aggregate (SUM), GROUP BY", refused.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Ask the user", refused.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(s.Transfer.Exports); // 쓰기 전에 실패
        Assert.False(File.Exists(path));

        var args = Args(s, "sql", path, all: false);
        args["table"] = "DEPT_SAL";
        var output = await s.Export.ExecuteAsync(s.Env.Call(args), CancellationToken.None);

        Assert.False(output.IsError, output.ErrorMessage);
        var (_, options) = Assert.Single(s.Transfer.Exports);
        Assert.Equal("DEPT_SAL", options.InsertTableName);
        Assert.StartsWith("-- 원본: 합계 결과(SUM, GROUP BY) — 대상 테이블은 사용자가 지정함\nINSERT INTO DEPT_SAL (", await File.ReadAllTextAsync(path), StringComparison.Ordinal);
        Assert.Empty(Leftovers());
    });

    [Fact]
    public Task Sql_single_of_a_plain_result_keeps_the_table_and_accepts_another() => Ui.Run(async () =>
    {
        using var s = await SetupAsync();
        Assert.False((await s.Env.RunAsync()).IsError);
        var path = Path.Combine(_dir, "named.sql");
        var args = Args(s, "sql", path, all: false);
        args["table"] = "EMP_COPY";

        var output = await s.Export.ExecuteAsync(s.Env.Call(args), CancellationToken.None);

        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Equal("EMP_COPY", Assert.Single(s.Transfer.Exports).Options.InsertTableName);
        Assert.StartsWith("INSERT INTO EMP_COPY (", await File.ReadAllTextAsync(path), StringComparison.Ordinal); // 표 하나의 결과에는 주석이 없다
    });

    [Fact]
    public Task Sql_all_skips_a_derived_result_without_a_table_and_writes_it_with_tables() => Ui.Run(async () =>
    {
        using var s = await SetupAsync(("EMP", "SELECT * FROM emp", EmpCols), ("CNT", "SELECT deptno, COUNT(*) FROM dept GROUP BY deptno", DeptCols));
        var path = Path.Combine(_dir, "mixed.sql");

        var output = await s.Export.ExecuteAsync(s.Env.Call(Args(s, "sql", path)), CancellationToken.None);

        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Equal(1, output.Result!["written"]!.GetValue<int>());
        Assert.Equal(1, output.Result["skipped"]!.GetValue<int>());
        var line = output.Result["results"]!.AsArray()[1]!;
        Assert.Equal(1, line["index"]!.GetValue<int>());
        Assert.Equal("skipped", line["status"]!.GetValue<string>());
        Assert.Equal("table_required", line["code"]!.GetValue<string>());
        Assert.Contains("tables", line["error"]!.GetValue<string>(), StringComparison.Ordinal);
        var text = await File.ReadAllTextAsync(path);
        Assert.Contains("INSERT INTO EMP", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CNT", text, StringComparison.Ordinal);

        var byIndex = Path.Combine(_dir, "mixed2.sql");
        var args = Args(s, "sql", byIndex);
        args["tables"] = new JsonObject { ["1"] = "DEPT_CNT" };
        var named = await s.Export.ExecuteAsync(s.Env.Call(args), CancellationToken.None);

        Assert.False(named.IsError, named.ErrorMessage);
        Assert.Equal(2, named.Result!["written"]!.GetValue<int>());
        Assert.Equal(["EMP", "DEPT_CNT"], named.Result["results"]!.AsArray().Select(l => l!["table"]!.GetValue<string>()));
        Assert.Contains("-- CNT: SELECT deptno, COUNT(*) FROM dept GROUP BY deptno\n-- 원본: 합계 결과(COUNT, GROUP BY) — 대상 테이블은 사용자가 지정함\nINSERT INTO DEPT_CNT (",
            await File.ReadAllTextAsync(byIndex), StringComparison.Ordinal);

        var byTitle = Path.Combine(_dir, "mixed3.sql");
        args = Args(s, "sql", byTitle);
        args["tables"] = new JsonObject { ["cnt"] = "DEPT_CNT2" };
        Assert.Equal(2, (await s.Export.ExecuteAsync(s.Env.Call(args), CancellationToken.None)).Result!["written"]!.GetValue<int>());
        Assert.Contains("INSERT INTO DEPT_CNT2 (", await File.ReadAllTextAsync(byTitle), StringComparison.Ordinal);

        args = Args(s, "sql", Path.Combine(_dir, "bad-tables.sql"));
        args["tables"] = new JsonArray("DEPT_CNT");
        Assert.Equal("invalid_arguments", (await s.Export.ExecuteAsync(s.Env.Call(args), CancellationToken.None)).ErrorCode);
        Assert.Empty(Leftovers());
    });

    [Fact]
    public Task Sql_all_of_only_derived_results_without_tables_fails_with_table_required() => Ui.Run(async () =>
    {
        using var s = await SetupAsync(("U", "SELECT empno FROM emp UNION SELECT deptno FROM dept", EmpCols));
        var path = Path.Combine(_dir, "u.sql");

        var output = await s.Export.ExecuteAsync(s.Env.Call(Args(s, "sql", path)), CancellationToken.None);

        Assert.Equal("table_required", output.ErrorCode);
        Assert.False(File.Exists(path));

        var xlsx = await s.Export.ExecuteAsync(s.Env.Call(Args(s, "xlsx", Path.Combine(_dir, "u.xlsx"))), CancellationToken.None);
        Assert.False(xlsx.IsError, xlsx.ErrorMessage); // 표 이름이 필요 없는 형식은 그대로
    });

    [Fact]
    public Task Sql_all_writes_one_file_with_a_commented_block_per_result() => Ui.Run(async () =>
    {
        using var s = await SetupAsync(("EMP", "SELECT * FROM emp", EmpCols), ("DEPT", "SELECT * FROM dept", DeptCols));
        var path = Path.Combine(_dir, "all.sql");

        var output = await s.Export.ExecuteAsync(s.Env.Call(Args(s, "sql", path)), CancellationToken.None);

        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Equal(["EMP", "DEPT"], output.Result!["results"]!.AsArray().Select(l => l!["table"]!.GetValue<string>()));
        var text = await File.ReadAllTextAsync(path);
        var emp = text.IndexOf("-- EMP: SELECT * FROM emp", StringComparison.Ordinal);
        var dept = text.IndexOf("-- DEPT: SELECT * FROM dept", StringComparison.Ordinal);
        Assert.True(emp >= 0 && dept > emp, text);
        Assert.Contains("INSERT INTO EMP", text[emp..dept], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("INSERT INTO DEPT", text[dept..], StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Leftovers());
    });

    [Fact]
    public Task Csv_all_writes_one_file_per_result_into_a_new_folder_and_never_overwrites() => Ui.Run(async () =>
    {
        using var s = await SetupAsync(("EMP", "SELECT * FROM emp", EmpCols), ("DEPT", "SELECT * FROM dept", DeptCols));
        var folder = Path.Combine(_dir, "out");

        var output = await s.Export.ExecuteAsync(s.Env.Call(Args(s, "csv", folder)), CancellationToken.None);

        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Equal(folder, output.Result!["path"]!.GetValue<string>());
        Assert.Equal([Path.Combine(folder, "EMP.csv"), Path.Combine(folder, "DEPT.csv")],
            output.Result["results"]!.AsArray().Select(l => l!["file"]!.GetValue<string>()));
        Assert.Equal(["DEPT.csv", "EMP.csv"], Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Contains("ENAME", await File.ReadAllTextAsync(Path.Combine(folder, "EMP.csv")), StringComparison.Ordinal);
        Assert.Equal([folder], await OpenFolderAsync(s));

        // 같은 폴더에 다시: 같은 이름이 있으므로 쓰기 전에 거절하고 아무것도 바꾸지 않는다.
        var before = await File.ReadAllTextAsync(Path.Combine(folder, "EMP.csv"));
        s.Transfer.Exports.Clear();
        var again = await s.Export.ExecuteAsync(s.Env.Call(Args(s, "csv", folder)), CancellationToken.None);
        Assert.Equal("file_exists", again.ErrorCode);
        Assert.Contains("EMP.csv", again.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(s.Transfer.Exports);
        Assert.Equal(before, await File.ReadAllTextAsync(Path.Combine(folder, "EMP.csv")));
        Assert.Empty(Leftovers());
    });

    [Fact]
    public Task Csv_all_folder_rules() => Ui.Run(async () =>
    {
        using var s = await SetupAsync(("EMP", "SELECT * FROM emp", EmpCols));
        var file = Path.Combine(_dir, "plain.csv");
        await File.WriteAllTextAsync(file, "keep");
        var empty = Path.Combine(_dir, "empty");
        Directory.CreateDirectory(empty);

        Assert.Equal("file_exists", (await s.Export.ExecuteAsync(s.Env.Call(Args(s, "csv", file)), CancellationToken.None)).ErrorCode); // 파일은 폴더가 아니다
        Assert.Equal("path_invalid", (await s.Export.ExecuteAsync(s.Env.Call(Args(s, "csv", "out")), CancellationToken.None)).ErrorCode);
        Assert.Equal("path_invalid", (await s.Export.ExecuteAsync(s.Env.Call(Args(s, "csv", Path.Combine(_dir, "no", "out"))), CancellationToken.None)).ErrorCode);
        Assert.Equal("path_invalid", (await s.Export.ExecuteAsync(s.Env.Call(Args(s, "xlsx", Path.Combine(_dir, "all.csv"))), CancellationToken.None)).ErrorCode);
        Assert.Empty(s.Transfer.Exports);
        Assert.Equal("keep", await File.ReadAllTextAsync(file));

        var output = await s.Export.ExecuteAsync(s.Env.Call(Args(s, "csv", empty)), CancellationToken.None); // 비어 있는 폴더는 쓴다
        Assert.False(output.IsError, output.ErrorMessage);
        Assert.True(File.Exists(Path.Combine(empty, "EMP.csv")));
    });

    [Fact]
    public Task A_failing_or_refused_result_is_reported_and_the_rest_are_written() => Ui.Run(async () =>
    {
        using var s = await SetupAsync(
            ("EMP", "SELECT * FROM emp", EmpCols),
            ("BAD", "SELECT * FROM bad_table", NoTableCols),
            ("커서", null, NoTableCols),
            ("LOCK", "SELECT * FROM dept FOR UPDATE", DeptCols),
            ("DEPT", "SELECT * FROM dept", DeptCols));
        var path = Path.Combine(_dir, "mixed.xlsx");

        var output = await s.Export.ExecuteAsync(s.Env.Call(Args(s, "xlsx", path)), CancellationToken.None);

        Assert.False(output.IsError, output.ErrorMessage);
        var result = output.Result!;
        Assert.Equal(2, result["written"]!.GetValue<int>());
        Assert.Equal(1, result["failed"]!.GetValue<int>());
        Assert.Equal(2, result["skipped"]!.GetValue<int>());
        var lines = result["results"]!.AsArray();
        Assert.Equal(["EMP", "BAD", "커서", "LOCK", "DEPT"], lines.Select(l => l!["title"]!.GetValue<string>()));
        Assert.Equal(["written", "failed", "skipped", "skipped", "written"], lines.Select(l => l!["status"]!.GetValue<string>()));
        Assert.Equal("tool_failed", lines[1]!["code"]!.GetValue<string>());
        Assert.Equal("The export failed (ORA-00942).", lines[1]!["error"]!.GetValue<string>()); // 오류 번호만, 원문은 기록에
        Assert.Equal("sql_not_single_query", lines[2]!["code"]!.GetValue<string>());
        Assert.Equal("sql_unsafe", lines[3]!["code"]!.GetValue<string>());
        Assert.Equal(["SELECT * FROM emp", "SELECT * FROM bad_table"], s.Transfer.Exports.Take(2).Select(e => e.Sql)); // 거른 결과는 서버에 보내지 않는다
        Assert.DoesNotContain(s.Transfer.Exports, e => e.Sql.Contains("FOR UPDATE", StringComparison.Ordinal));
        Assert.Equal(["EMP", "DEPT"], ReadSheets(path).Select(x => x.Name));
        Assert.Contains("못 쓴 결과 3개", s.Env.Tab.AgentBar!.Headline, StringComparison.Ordinal);
        Assert.Empty(Leftovers());
    });

    [Fact]
    public Task Nothing_written_when_every_result_fails_or_there_is_none() => Ui.Run(async () =>
    {
        using var s = await SetupAsync(("BAD", "SELECT * FROM bad_table", NoTableCols));
        var path = Path.Combine(_dir, "bad.sql");

        var failed = await s.Export.ExecuteAsync(s.Env.Call(Args(s, "sql", path)), CancellationToken.None);
        Assert.Equal("tool_failed", failed.ErrorCode);
        Assert.Contains("BAD (ORA-00942)", failed.ErrorMessage, StringComparison.Ordinal);
        Assert.False(File.Exists(path));
        var folder = Path.Combine(_dir, "bad-out");
        Assert.Equal("tool_failed", (await s.Export.ExecuteAsync(s.Env.Call(Args(s, "csv", folder)), CancellationToken.None)).ErrorCode);
        Assert.False(Directory.Exists(folder)); // 이번에 만든 빈 폴더는 지운다
        Assert.Empty(Leftovers());

        using var none = await SetupAsync();
        Assert.Equal("no_result", (await none.Export.ExecuteAsync(none.Env.Call(Args(none, "xlsx", Path.Combine(_dir, "none.xlsx"))), CancellationToken.None)).ErrorCode);
    });

    [Fact]
    public Task Cancel_from_the_bar_removes_every_file_and_the_folder_it_made() => Ui.Run(async () =>
    {
        using var s = await SetupAsync(("EMP", "SELECT * FROM emp", EmpCols), ("DEPT", "SELECT * FROM dept", DeptCols));
        var second = new TaskCompletionSource();
        s.Transfer.During = async (sql, ct) =>
        {
            if (sql.Contains("dept", StringComparison.Ordinal))
            {
                second.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
        };
        var folder = Path.Combine(_dir, "canceled");

        var run = s.Export.ExecuteAsync(s.Env.Call(Args(s, "csv", folder)), CancellationToken.None).AsTask();
        await second.Task; // 첫 결과는 다 썼고 둘째를 쓰는 중
        Assert.True(s.Env.Rig.State.IsBusy(s.Env.Rig.Session.Id));
        s.Env.Tab.AgentBar!.DiscardCommand.Execute(null);
        var output = await run;

        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Equal("canceled", output.Result!["status"]!.GetValue<string>());
        Assert.False(Directory.Exists(folder)); // 쓴 결과의 임시 파일과 이번에 만든 폴더까지 지운다
        Assert.Empty(Leftovers());
        Assert.False(s.Env.Rig.State.IsBusy(s.Env.Rig.Session.Id));
    });

    private static async Task<List<string>> OpenFolderAsync(Setup s)
    {
        await s.Env.Tab.AgentBar!.AcceptCommand.ExecuteAsync(null);
        return s.Env.Opened;
    }

    private static List<(string Name, string Xml)> ReadSheets(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        XNamespace main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace pkg = "http://schemas.openxmlformats.org/package/2006/relationships";
        XDocument Load(string name)
        {
            using var stream = zip.GetEntry(name)!.Open();
            return XDocument.Load(stream);
        }

        var rels = Load("xl/_rels/workbook.xml.rels").Root!.Elements(pkg + "Relationship").ToDictionary(r => (string)r.Attribute("Id")!, r => (string)r.Attribute("Target")!);
        return Load("xl/workbook.xml").Descendants(main + "sheet").Select(x =>
        {
            using var r = new StreamReader(zip.GetEntry("xl/" + rels[(string)x.Attribute(rel + "id")!])!.Open());
            return ((string)x.Attribute("name")!, r.ReadToEnd());
        }).ToList();
    }

    private sealed class Dialect : IDataTransferDialect
    {
        public string SelectRow(IReadOnlyList<string> literals) => string.Join(", ", literals);

        public string SavepointStatement(string name) => "SAVEPOINT " + name;

        public string RollbackToSavepointStatement(string name) => "ROLLBACK TO " + name;
    }

    private sealed class Converter : IImportValueConverter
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
