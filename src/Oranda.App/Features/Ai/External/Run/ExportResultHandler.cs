using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.External.Editor;
using Oranda.App.Features.DataTransfer;
using Oranda.App.Features.Execution;
using Oranda.App.Features.SqlEditor;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;
using Oranda.Core.Execution;
using Oranda.Core.Sessions;
using Oranda.Core.Transfer;
using Oranda.Language.Errors;

namespace Oranda.App.Features.Ai.External.Run;

/// <summary>
/// <c>export_result</c>(계획 agent-cli-phase2 §3.1, 결정 E-26): 탭 결과의 질의를 서버에서 다시 읽어 전체 행을 새 xlsx·csv·sql(INSERT) 파일에 앱이 직접 쓴다. 행 값은 LLM 에 가지 않는다.
/// <list type="bullet">
/// <item>관문: 허가 안 접속·<see cref="AgentGrantPolicy.MayExecute"/> → 결과 → <see cref="ExportSource"/>(<see cref="DataTransferCommands.ForResult"/>) → 문장 가드 다시.
/// 내보내기의 다시 실행은 실행 엔진을 편집기 출처·이력 없음으로 지난다(§6 #1) — 그래서 가드가 그 앞에서 반드시 본다.</item>
/// <item>파일: 절대 경로, 부모 폴더 있음, 확장자 = 형식, 이미 있으면 <c>file_exists</c>(덮지 않음). 같은 폴더의 임시 이름에 쓰고 끝나면 바꿔 넣는다. 실패·취소면 임시 파일을 지운다.</item>
/// <item>행 한도·시간 상한 없음. 띠 「파일로 저장 중 … N행 [취소]」 와 CLI 끊김(ct)으로 멈춘다. 끝나면 「저장함 · 경로 · N행 [폴더 열기] [닫기]」, 메시지 창 「[에이전트] …」.</item>
/// <item><c>all</c>: 탭의 질의 결과 전부(내보내기 대화상자의 「모든 결과」 와 같은 규칙, <see cref="ExportAllWriter"/>) — xlsx 는 결과마다 시트 하나인 한 통합 문서, sql 은 한 파일,
/// csv 는 결과마다 파일 하나(<c>out</c> = 새 폴더이거나 그 이름의 파일이 없는 폴더). 쓰기 전에 결과마다 다시 실행할 수 있는지·바인드·문장 가드를 보고, 걸린 결과는 건너뛴다(<c>skipped</c>).
/// 쓰다 실패한 결과는 <c>failed</c> 로 알리고 나머지는 쓴다. 그리드 행으로 대신 쓰지 않는다(다시 실행과 가드를 지나는 행만).</item>
/// <item>sql(INSERT) 대상 표: 결과의 표. 집계·여러 테이블 결과(<see cref="ExportOrigin"/>)는 짐작하지 않는다 — <c>table</c>(all 이면 <c>tables</c>, 결과 번호·제목 → 이름)이 없으면
/// <c>table_required</c>(한 결과면 쓰기 전에 실패, all 이면 그 결과만 <c>skipped</c>). 에이전트는 사용자에게 대상 표를 묻는다(2026-12-11).</item>
/// </list>
/// </summary>
[OrandaService(typeof(IAppToolHandler))]
public sealed class ExportResultHandler(IServiceProvider services) : IAppToolHandler
{
    private readonly IServiceProvider _services = services ?? throw new ArgumentNullException(nameof(services));

    public string ToolName => AppToolNames.ExportResult;

    /// <summary>부품(시험이 바꾼다). 기본은 셸 컨테이너에서 처음 쓸 때.</summary>
    internal ExternalRunParts? Parts { get; set; }

    /// <summary><c>all</c> 이 내보낼 결과들(탭, 그 탭의 세션 → 탭 순서의 결과). 시험이 바꾼다. 기본은 결과 영역의 질의 결과 탭(<c>DataTransferCommands.ResultsOf</c>, 대화상자의 「모든 결과」 와 같은 목록).</summary>
    internal Func<SqlEditorViewModel, ISession, IReadOnlyList<ExportResultItem>>? Results { get; set; }

    public ValueTask<AgentToolOutput> ExecuteAsync(AppToolInvocation invocation, CancellationToken ct) => AppToolOutputs.Guard(async () =>
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var args = invocation.Arguments;
        var tabId = AppToolArgs.RequiredText(args, AppFields.Tab);
        var format = AppToolArgs.RequiredText(args, AppFields.Format).Trim().ToLowerInvariant();
        if (!AppToolValues.ExportFormats.All.Contains(format))
        {
            throw new AppToolArgumentException(AppFields.Format, "must be xlsx, csv or sql");
        }

        var output = AppToolArgs.RequiredText(args, AppFields.Out);
        var index = AppToolArgs.Number(args, AppFields.Index, -1, 0);
        var sheet = AppToolArgs.Text(args, AppFields.Sheet);
        var all = AppToolArgs.Flag(args, AppFields.All, false);
        var table = AppToolArgs.Text(args, AppFields.Table) is { } t && !string.IsNullOrWhiteSpace(t) ? t.Trim() : null;
        var tables = TablesOf(args);
        if ((all && format == AppToolValues.ExportFormats.Csv ? CheckFolder(output) : CheckPath(output, format)) is { } bad)
        {
            return bad;
        }

        if ((Parts ??= ExternalRunParts.From(_services)) is not { Transfer: not null } parts)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.NotImplemented, ExternalRunText.NoTransfer);
        }

        var request = new Request(invocation, tabId, format, Path.GetFullPath(output), index, sheet, all, Results ?? DefaultResults) { Table = table, Tables = tables };
        return await ExternalRunSupport.OnUiAsync(() => ExportAsync(parts, request, ct)).ConfigureAwait(false);
    });

    private sealed record Request(AppToolInvocation Invocation, string TabId, string Format, string Out, int Index, string? Sheet, bool All,
        Func<SqlEditorViewModel, ISession, IReadOnlyList<ExportResultItem>> Results)
    {
        /// <summary>sql: 한 결과의 INSERT 대상 표(<c>table</c>). 없으면 null.</summary>
        public string? Table { get; init; }

        /// <summary>sql + all: 결과 번호·제목 → 표 이름(<c>tables</c>).</summary>
        public Dictionary<string, string> Tables { get; init; } = [];

        /// <summary>all 의 결과 하나에 정한 표 이름: 결과 번호, 없으면 결과 탭 제목(대소문자 무시)으로 찾는다. 없으면 null.</summary>
        public string? TableFor(ExportResultItem item) =>
            (item.Index >= 0 && Tables.TryGetValue(item.Index.ToString(System.Globalization.CultureInfo.InvariantCulture), out var byIndex) ? byIndex : null)
            ?? Tables.FirstOrDefault(kv => string.Equals(kv.Key, item.Title, StringComparison.OrdinalIgnoreCase)).Value;
    }

    /// <summary><c>tables</c> 인자: 결과 번호·제목 → 표 이름(빈 이름은 뺀다). 객체가 아니거나 값이 글이 아니면 인자 오류.</summary>
    private static Dictionary<string, string> TablesOf(JsonObject args)
    {
        if (!args.TryGetPropertyValue(AppFields.Tables, out var node) || node is null)
        {
            return new Dictionary<string, string>();
        }

        if (node is not JsonObject map)
        {
            throw new AppToolArgumentException(AppFields.Tables, "must be an object of result index (or title) to table name");
        }

        var tables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in map)
        {
            if (value is not JsonValue v || !v.TryGetValue<string>(out var name))
            {
                throw new AppToolArgumentException(AppFields.Tables, "must map each result to a table name string");
            }

            if (!string.IsNullOrWhiteSpace(name))
            {
                tables[key.Trim()] = name.Trim();
            }
        }

        return tables;
    }

    /// <summary>집계·여러 테이블 결과인데 표 이름이 없으면 <c>table_required</c> 거부, 아니면 null.</summary>
    private static AgentToolOutput? TableRequired(Oranda.Language.Editing.ResultOrigin origin, string? table, bool all) =>
        origin.IsDerived && table is null
            ? AppToolOutputs.Deny(AgentErrorCodes.TableRequired, ExternalRunText.TableRequired(ExternalRunText.OriginReasons(origin), all))
            : null;

    private static IReadOnlyList<ExportResultItem> DefaultResults(SqlEditorViewModel tab, ISession session) =>
        tab.ResultPane is ResultTabsViewModel pane ? DataTransferCommands.ResultsOf(pane, tab.Binds, session) : [];

    /// <summary>도구의 형식 글 → 쓰기 형식(<c>sql</c> 은 INSERT 문).</summary>
    private static TransferFormat FormatOf(string format) => format switch
    {
        AppToolValues.ExportFormats.Xlsx => TransferFormat.Xlsx,
        AppToolValues.ExportFormats.Sql => TransferFormat.Insert,
        _ => TransferFormat.Csv,
    };

    /// <summary>경로 규칙(§3.1 「파일」). 맞으면 null.</summary>
    internal static AgentToolOutput? CheckPath(string path, string format)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return AppToolOutputs.Deny(AgentErrorCodes.PathInvalid, ExternalRunText.RelativePath);
        }

        if (!string.Equals(Path.GetExtension(path), "." + format, StringComparison.OrdinalIgnoreCase))
        {
            return AppToolOutputs.Deny(AgentErrorCodes.PathInvalid, ExternalRunText.WrongExtension(format));
        }

        if (Path.GetDirectoryName(Path.GetFullPath(path)) is not { Length: > 0 } folder || !Directory.Exists(folder))
        {
            return AppToolOutputs.Deny(AgentErrorCodes.PathInvalid, ExternalRunText.NoFolder);
        }

        return File.Exists(path) || Directory.Exists(path) ? AppToolOutputs.Deny(AgentErrorCodes.FileExists, ExternalRunText.Exists) : null;
    }

    /// <summary>
    /// <c>all</c> + csv 의 폴더 규칙: 절대 경로, 파일이 아님(있으면 <c>file_exists</c>), 없으면 부모 폴더가 있어야 한다(쓸 때 만든다).
    /// 있는 폴더에 결과 파일 이름이 이미 있는지는 결과를 안 뒤에 본다. 맞으면 null.
    /// </summary>
    internal static AgentToolOutput? CheckFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return AppToolOutputs.Deny(AgentErrorCodes.PathInvalid, ExternalRunText.RelativePath);
        }

        if (File.Exists(path))
        {
            return AppToolOutputs.Deny(AgentErrorCodes.FileExists, ExternalRunText.OutIsFile);
        }

        if (Directory.Exists(path))
        {
            return null;
        }

        return Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } parent && Directory.Exists(parent)
            ? null
            : AppToolOutputs.Deny(AgentErrorCodes.PathInvalid, ExternalRunText.NoFolder);
    }

    private static async Task<AgentToolOutput> ExportAsync(ExternalRunParts parts, Request request, CancellationToken ct)
    {
        var target = ExternalRunSupport.Resolve(parts.Host, request.Invocation.Grant, request.TabId);
        var output = target.Denial ?? await ExportFromAsync(parts, request, target.Tab!, ct).ConfigureAwait(true);
        return ExternalRunSupport.WithProfile(output, target.Tab);
    }

    private static async Task<AgentToolOutput> ExportFromAsync(ExternalRunParts parts, Request request, SqlEditorViewModel tab, CancellationToken ct)
    {
        var controller = parts.Controller;
        if (parts.MissingConnection(tab) is not null || controller.SessionFor(tab) is not { } session)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.Connection, ExternalEditorText.NotConnected);
        }

        if (controller.State.IsBusy(session.Id))
        {
            return AppToolOutputs.Deny(AgentErrorCodes.TabBusy, ExternalRunText.Busy);
        }

        if (request.All)
        {
            return await ExportAllFromAsync(parts, request, tab, session, ct).ConfigureAwait(true);
        }

        if (DataTransferCommands.ForResult(tab, request.Index, session) is not { } source)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.NoResult, ExternalRunText.NoResultGrid);
        }

        if (source.Query.Kind != StatementKind.Query)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.SqlNotSingleQuery, ExternalRunText.ResultNotSelect);
        }

        if (source.BindProblem is not null)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.InvalidArguments, ExternalRunText.MissingBinds);
        }

        // 서버에 보낼 글 그대로(그리드 열 순서로 감싼 글이면 그것) 다시 본다: 사람이 실행한 결과일 수도 있다.
        var query = source.QueryInColumnOrder();
        var check = await parts.Guard.CheckAsync(session, query.Text, ExternalRunSupport.GuardOptions, ct).ConfigureAwait(true);
        if (!check.Allowed)
        {
            return ExternalRunSupport.Refusal(check);
        }

        // sql: 집계·여러 테이블 결과는 대상 표를 짐작하지 않는다(원래 문장 글로 판정 — 열 순서로 감싼 글은 늘 인라인 뷰다). 쓰기 전에 실패.
        // 가드 뒤에 본다: 어차피 거부될 문장 때문에 사용자에게 표 이름을 묻지 않게.
        string? insertComment = null;
        if (FormatOf(request.Format) == TransferFormat.Insert)
        {
            var origin = ExportOrigin.Of(source.Query.Text, source.Columns);
            if (TableRequired(origin, request.Table, all: false) is { } required)
            {
                return required;
            }

            insertComment = ExportOrigin.Comment(origin);
        }

        return await WriteAsync(parts, request, tab, session, query, source, insertComment, ct).ConfigureAwait(true);
    }

    private static async Task<AgentToolOutput> WriteAsync(
        ExternalRunParts parts, Request request, SqlEditorViewModel tab, ISession session, SqlStatement query, ExportSource source, string? insertComment, CancellationToken ct)
    {
        var client = ExternalRunSupport.ClientName(request.Invocation.Client);
        using var human = new CancellationTokenSource();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, human.Token);
        long written = 0;
        var (bar, saving, progress) = ShowSaving(tab, client, human, () => Interlocked.Read(ref written), rows => Interlocked.Exchange(ref written, rows));
        var format = FormatOf(request.Format);
        var options = new ExportOptions(format)
        {
            SheetName = string.IsNullOrWhiteSpace(request.Sheet) ? null : request.Sheet.Trim(),
            InsertTableName = format == TransferFormat.Insert ? request.Table ?? source.SuggestedTableName ?? "TABLE_NAME" : null,
            InsertComment = format == TransferFormat.Insert ? insertComment : null,
        };
        var folder = Path.GetDirectoryName(request.Out)!;
        var temp = TempPath(request.Out);
        var clock = Stopwatch.StartNew();
        var transfer = parts.Transfer!;
        TransferSummary? summary = null;
        Exception? failure = null;
        var exists = false;
        // 내보내는 동안 그 세션을 「실행 중」으로 잡는다: 사람의 F5·다른 run_tab 이 같은 연결에 끼어들지 않고(tab_busy), 실행 취소 명령도 이 일을 끊는다.
        var state = parts.Controller.State;
        state.BeginRun(session.Id, parts.Host.WorkspaceOf(tab));
        using var cancelHook = state.RegisterCancel(session.Id, human.Cancel);
        try
        {
            summary = await Task.Run(
                async () =>
                {
                    await using var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    return await transfer.ExportAsync(session, query, source.Binds, options, stream, progress, stop.Token).ConfigureAwait(false);
                },
                CancellationToken.None).ConfigureAwait(true);
            exists = !TryMove(temp, request.Out);
        }
        catch (Exception ex) when (ex is OperationCanceledException || stop.IsCancellationRequested)
        {
            // 취소: 아래에서 임시 파일을 지운다.
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            state.EndRun(session.Id);
            bar.Remove(saving);
            TryDelete(temp);
        }

        ct.ThrowIfCancellationRequested();
        var rows = summary?.Rows ?? Interlocked.Read(ref written);
        var log = parts.Controller.Log;
        if (exists)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.FileExists, ExternalRunText.Exists);
        }

        if (failure is not null)
        {
            ExternalRunSupport.ShowStatus(tab, new AgentBarItem(AgentBarItemKind.Notice, () => ExternalRunText.SaveFailed(client)));
            log.AddMessage(MessageKind.Warning, ExternalRunText.LogSaved(client, request.Out, rows, "failed"));
            return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, ExternalRunText.ExportFailed(DbErrorClassification.CodeOf(failure))) with
            {
                LogDetail = failure.GetType().Name + ": " + failure.Message,
            };
        }

        var done = summary is not null;
        var status = done ? AppToolValues.ExportStatus.Written : AppToolValues.ExportStatus.Canceled;
        var json = new JsonObject
        {
            ["status"] = status,
            ["path"] = done ? request.Out : null,
            ["rows"] = rows,
            ["bytes"] = done ? new FileInfo(request.Out).Length : 0,
            ["elapsed_ms"] = clock.ElapsedMilliseconds,
        };
        if (done)
        {
            ShowSaved(parts, tab, () => ExternalRunText.Saved(request.Out, rows), folder);
        }
        else
        {
            ExternalRunSupport.ShowStatus(tab, new AgentBarItem(AgentBarItemKind.Notice, () => ExternalRunText.SaveCanceled(client)));
        }

        log.AddMessage(MessageKind.Info, ExternalRunText.LogSaved(client, request.Out, rows, status));
        return AppToolOutputs.OkWithRows(json, rows);
    }

    // ---- all: 탭의 질의 결과 전부 ----

    /// <summary>
    /// 결과마다 쓰기 전에 본다: 다시 실행할 수 있는 조회 결과인가 → 바인드 값 → 문장 가드(서버에 보낼 글 그대로). 걸린 결과는 건너뛰고 그 이유(도구 거부 글)를 남긴다.
    /// 모두 걸리면 첫 거부를 그대로 돌려준다(한 결과 내보내기와 같은 코드). csv 는 폴더에 같은 이름이 있으면 쓰기 전에 <c>file_exists</c>.
    /// </summary>
    private static async Task<AgentToolOutput> ExportAllFromAsync(ExternalRunParts parts, Request request, SqlEditorViewModel tab, ISession session, CancellationToken ct)
    {
        var items = request.Results(tab, session);
        if (items.Count == 0)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.NoResult, ExternalRunText.NoResults);
        }

        var ready = new List<ExportResultItem>();
        var skipped = new Dictionary<ExportResultItem, AgentToolOutput>(ReferenceEqualityComparer.Instance);
        var insert = FormatOf(request.Format) == TransferFormat.Insert;
        foreach (var item in items)
        {
            AgentToolOutput? refusal = null;
            var named = insert ? request.TableFor(item) : null;
            if (item.Source is not { } source || source.Query.Kind != StatementKind.Query)
            {
                refusal = AppToolOutputs.Deny(AgentErrorCodes.SqlNotSingleQuery, ExternalRunText.ResultNotSelect);
            }
            else if (source.BindProblem is not null)
            {
                refusal = AppToolOutputs.Deny(AgentErrorCodes.InvalidArguments, ExternalRunText.MissingBinds);
            }
            else
            {
                var check = await parts.Guard.CheckAsync(session, source.QueryInColumnOrder().Text, ExternalRunSupport.GuardOptions, ct).ConfigureAwait(true);
                refusal = check.Allowed ? null : ExternalRunSupport.Refusal(check);

                // 가드를 지난 결과만: 집계·여러 테이블 결과에 이름이 없으면 그 결과만 건너뛴다(다른 결과는 쓴다).
                if (refusal is null && insert)
                {
                    refusal = TableRequired(ExportOrigin.Of(item), named, all: true);
                }
            }

            if (refusal is null)
            {
                // 정한 이름은 쓰기 사본에만 싣는다(건너뛴 결과의 표는 원래 항목으로 찾는다).
                ready.Add(named is null ? item : item with { InsertTableName = named });
            }
            else
            {
                skipped[item] = refusal;
            }
        }

        if (ready.Count == 0)
        {
            return skipped[items[0]];
        }

        var format = FormatOf(request.Format);
        if (format == TransferFormat.Csv && Directory.Exists(request.Out))
        {
            var names = ExportAllPlan.FileNames(ready.Select(r => (string?)r.Title).ToList(), ExportDialogViewModel.Extension(format));
            if (names.FirstOrDefault(n => File.Exists(Path.Combine(request.Out, n)) || Directory.Exists(Path.Combine(request.Out, n))) is { } taken)
            {
                return AppToolOutputs.Deny(AgentErrorCodes.FileExists, ExternalRunText.ExistsInFolder(taken));
            }
        }

        return await WriteAllAsync(parts, request, tab, session, items, ready, skipped, ct).ConfigureAwait(true);
    }

    /// <summary>
    /// 결과들을 <see cref="ExportAllWriter"/> 로 쓴다(서버에서 차례로 다시 읽음). 파일은 같은 폴더의 임시 이름에 쓰고 끝나면 바꿔 넣는다(덮지 않음).
    /// 취소·실패면 임시 파일과 이번에 만든 빈 폴더를 지운다.
    /// </summary>
    private static async Task<AgentToolOutput> WriteAllAsync(ExternalRunParts parts, Request request, SqlEditorViewModel tab, ISession session,
        IReadOnlyList<ExportResultItem> items, List<ExportResultItem> ready, Dictionary<ExportResultItem, AgentToolOutput> skipped, CancellationToken ct)
    {
        var client = ExternalRunSupport.ClientName(request.Invocation.Client);
        using var human = new CancellationTokenSource();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, human.Token);
        long written = 0;
        var (bar, saving, progress) = ShowSaving(tab, client, human, () => Interlocked.Read(ref written), rows => Interlocked.Exchange(ref written, rows));
        var format = FormatOf(request.Format);
        var options = new ExportOptions(format);
        var clock = Stopwatch.StartNew();
        var transfer = parts.Transfer!;
        var temps = new List<string>();
        var moved = new List<string>();
        var collided = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var createdFolder = false;
        var canceled = false;
        var exists = false;
        Exception? failure = null;

        // 결과 하나: 그 결과의 질의를 탭 세션에서 다시 읽는다(가드가 본 글 그대로). 서버 오류는 그 결과의 실패로 남기고 다음 결과로 간다.
        var writer = new ExportAllWriter(
            ready,
            (item, opts, destination, step, token) =>
                Task.Run(() => transfer.ExportAsync(session, item.Source!.QueryInColumnOrder(), item.Source.Binds, opts, destination, step, token), CancellationToken.None),
            _ => !stop.IsCancellationRequested,
            progress);
        Stream Open(string temp)
        {
            temps.Add(temp);
            return new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous);
        }

        var state = parts.Controller.State;
        state.BeginRun(session.Id, parts.Host.WorkspaceOf(tab));
        using var cancelHook = state.RegisterCancel(session.Id, human.Cancel);
        try
        {
            if (format == TransferFormat.Xlsx)
            {
                var temp = TempPath(request.Out);
                if (await writer.WorkbookAsync(options, () => Open(temp), stop.Token).ConfigureAwait(true))
                {
                    exists = !TryMove(temp, request.Out);
                }
            }
            else if (format == TransferFormat.Insert)
            {
                var temp = TempPath(request.Out);
                await using (var fs = Open(temp))
                {
                    await writer.InsertAsync(options, fs, stop.Token).ConfigureAwait(true);
                }

                if (writer.Written > 0)
                {
                    exists = !TryMove(temp, request.Out);
                }
            }
            else
            {
                if (!Directory.Exists(request.Out))
                {
                    Directory.CreateDirectory(request.Out);
                    createdFolder = true;
                }

                var pending = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                await writer.PerFileAsync(
                    options,
                    name =>
                    {
                        var temp = TempPath(Path.Combine(request.Out, name));
                        pending[name] = temp;
                        return Open(temp);
                    },
                    name => pending.Remove(name),
                    stop.Token).ConfigureAwait(true);
                foreach (var (name, temp) in pending)
                {
                    var path = Path.Combine(request.Out, name);
                    if (TryMove(temp, path))
                    {
                        moved.Add(path);
                    }
                    else
                    {
                        collided.Add(name); // 그사이 같은 이름이 생겼다: 덮지 않고 그 결과만 실패로
                    }
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException || stop.IsCancellationRequested)
        {
            canceled = true;
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            state.EndRun(session.Id);
            bar.Remove(saving);
            foreach (var temp in temps)
            {
                TryDelete(temp);
            }

            if (createdFolder && moved.Count == 0)
            {
                TryDeleteEmptyFolder(request.Out);
            }
        }

        ct.ThrowIfCancellationRequested();
        var log = parts.Controller.Log;
        if (exists)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.FileExists, ExternalRunText.Exists);
        }

        if (failure is not null)
        {
            ExternalRunSupport.ShowStatus(tab, new AgentBarItem(AgentBarItemKind.Notice, () => ExternalRunText.SaveFailed(client)));
            log.AddMessage(MessageKind.Warning, ExternalRunText.LogSavedAll(client, request.Out, 0, writer.Total, "failed"));
            return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, ExternalRunText.ExportFailed(DbErrorClassification.CodeOf(failure))) with
            {
                LogDetail = failure.GetType().Name + ": " + failure.Message,
            };
        }

        if (canceled)
        {
            ExternalRunSupport.ShowStatus(tab, new AgentBarItem(AgentBarItemKind.Notice, () => ExternalRunText.SaveCanceled(client)));
            log.AddMessage(MessageKind.Info, ExternalRunText.LogSavedAll(client, request.Out, 0, writer.Total, AppToolValues.ExportStatus.Canceled));
            return AppToolOutputs.OkWithRows(
                new JsonObject
                {
                    ["status"] = AppToolValues.ExportStatus.Canceled,
                    ["path"] = null,
                    ["rows"] = writer.Total,
                    ["bytes"] = 0,
                    ["elapsed_ms"] = clock.ElapsedMilliseconds,
                },
                writer.Total);
        }

        // 결과마다 한 줄(탭 순서): 건너뛴 결과는 그 거부, 쓴 결과는 시트·표·파일 이름과 행 수, 실패는 코드만(원문은 메시지 창 기록에).
        var lines = new JsonArray();
        var nameField = format switch { TransferFormat.Xlsx => "sheet", TransferFormat.Insert => "table", _ => "file" };
        int ok = 0, failed = 0, notRun = 0;
        long total = 0;
        var details = new List<string>();
        var next = 0;
        foreach (var item in items)
        {
            if (skipped.TryGetValue(item, out var refusal))
            {
                notRun++;
                lines.Add(new JsonObject
                {
                    ["index"] = item.Index >= 0 ? item.Index : null,
                    ["title"] = item.Title,
                    ["rows"] = 0,
                    ["status"] = AppToolValues.ExportPartStatus.Skipped,
                    ["code"] = refusal.ErrorCode,
                    ["error"] = refusal.ErrorMessage,
                });
                continue;
            }

            var part = writer.Parts[next++];
            var line = new JsonObject
            {
                ["index"] = item.Index >= 0 ? item.Index : null,
                ["title"] = part.Title,
                [nameField] = format == TransferFormat.Csv ? Path.Combine(request.Out, part.Name) : part.Name,
            };
            if (part.Written && !collided.Contains(part.Name))
            {
                ok++;
                total += part.Rows;
                line["rows"] = part.Rows;
                line["status"] = AppToolValues.ExportPartStatus.Written;
            }
            else
            {
                failed++;
                var exist = part.Written;
                var code = exist ? null : DbErrorClassification.CodeOf(part.Error);
                line["rows"] = 0;
                line["status"] = AppToolValues.ExportPartStatus.Failed;
                line["code"] = exist ? AgentErrorCodes.FileExists : AgentErrorCodes.ToolFailed;
                line["error"] = exist ? ExternalRunText.ExistsInFolder(part.Name) : ExternalRunText.ExportFailed(code);
                details.Add(part.Title + " (" + (exist ? AgentErrorCodes.FileExists : code ?? AgentErrorCodes.ToolFailed) + ")");
            }

            lines.Add(line);
        }

        if (ok == 0)
        {
            ExternalRunSupport.ShowStatus(tab, new AgentBarItem(AgentBarItemKind.Notice, () => ExternalRunText.SaveFailed(client)));
            log.AddMessage(MessageKind.Warning, ExternalRunText.LogSavedAll(client, request.Out, 0, 0, "failed"));
            return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, ExternalRunText.ExportAllFailed(string.Join(", ", details))) with
            {
                LogDetail = string.Join("; ", writer.Parts.Where(p => p.Error is not null).Select(p => p.Title + ": " + p.Error!.GetType().Name + ": " + p.Error.Message)),
            };
        }

        var bytes = format == TransferFormat.Csv ? moved.Sum(p => new FileInfo(p).Length) : new FileInfo(request.Out).Length;
        var json = new JsonObject
        {
            ["status"] = AppToolValues.ExportStatus.Written,
            ["path"] = request.Out,
            ["rows"] = total,
            ["bytes"] = bytes,
            ["elapsed_ms"] = clock.ElapsedMilliseconds,
            ["written"] = ok,
            ["failed"] = failed,
            ["skipped"] = notRun,
            ["results"] = lines,
        };
        var folder = format == TransferFormat.Csv ? request.Out : Path.GetDirectoryName(request.Out)!;
        ShowSaved(parts, tab, () => ExternalRunText.SavedAll(request.Out, ok, total, failed + notRun), folder);
        log.AddMessage(failed + notRun > 0 ? MessageKind.Warning : MessageKind.Info, ExternalRunText.LogSavedAll(client, request.Out, ok, total, AppToolValues.ExportStatus.Written));
        return AppToolOutputs.OkWithRows(json, total);
    }

    // ---- 띠·파일 ----

    /// <summary>띠 「파일로 저장 중 … N행 [취소]」 와 그 행 수를 고치는 진행.</summary>
    private static (AgentEditorBarViewModel Bar, AgentBarItem Saving, IProgress<long> Progress) ShowSaving(
        SqlEditorViewModel tab, string client, CancellationTokenSource human, Func<long> read, Action<long> write)
    {
        var saving = new AgentBarItem(AgentBarItemKind.Notice, () => ExternalRunText.Saving(client, read()))
        {
            DiscardText = () => ExternalRunText.Cancel,
            Discard = () => human.Cancel(),
        };
        var bar = ExternalRunSupport.ShowStatus(tab, saving);
        var progress = new Progress<long>(rows =>
        {
            write(rows);
            if (ReferenceEquals(bar.Current, saving))
            {
                bar.Refresh();
            }
        });
        return (bar, saving, progress);
    }

    /// <summary>띠 「저장함 · … [폴더 열기] [닫기]」.</summary>
    private static void ShowSaved(ExternalRunParts parts, SqlEditorViewModel tab, Func<string> headline, string folder) =>
        ExternalRunSupport.ShowStatus(tab, new AgentBarItem(AgentBarItemKind.Notice, headline)
        {
            AcceptText = () => ExternalRunText.OpenFolder,
            Accept = async () =>
            {
                await parts.OpenFolder(folder).ConfigureAwait(true);
                return null;
            },
            DiscardText = () => ExternalRunText.Close,
        });

    /// <summary>쓸 파일 옆의 임시 이름(숨김, <c>.part</c>).</summary>
    private static string TempPath(string path) =>
        Path.Combine(Path.GetDirectoryName(path)!, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N")[..8] + ".part");

    /// <summary>임시 파일을 제 이름으로 바꿔 넣는다. 그사이 같은 이름이 생겼으면 덮지 않고 false.</summary>
    private static bool TryMove(string temp, string path)
    {
        try
        {
            File.Move(temp, path, overwrite: false);
            return true;
        }
        catch (IOException) when (File.Exists(path) || Directory.Exists(path))
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteEmptyFolder(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            {
                Directory.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
