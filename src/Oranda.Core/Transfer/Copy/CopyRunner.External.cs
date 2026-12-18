using System.Diagnostics;
using System.Globalization;
using Oranda.Core.Execution;
using Oranda.Core.Transfer.Copy.ExternalLoad;

namespace Oranda.Core.Transfer.Copy;

/// <summary>
/// 외부 적재 도구로 테이블 하나 넣기(조정 결정 88·89, XL1·XL2). 사전 점검이 외부 도구로 정한 테이블(<see cref="CopyTablePlan.Load"/>)만 온다.
/// <para>
/// 흐름: 대상 트랜잭션 확정(정리 DELETE 가 도구의 잠금을 막지 않게) → 원본 읽기(마스킹·이식 값) → 임시 폴더에 데이터 파일 → 제어 파일 → 도구 실행
/// (이번에 만든 테이블 = direct path, 이미 있는 테이블 = 일반 경로) → 로그·bad 읽기 → 넣은 수·실패 행. 임시 폴더는 끝나면(실패·취소도) 지운다.
/// 비밀번호는 표준 입력(또는 현재 사용자만 읽는 임시 parfile)으로만 넘기고 로그·명령줄·예외 글에 넣지 않는다.
/// </para>
/// <para>
/// 실패(도구 실행 실패·실패 행 상한·인덱스를 못 쓰게 됨·넣은 수를 모름)면 그 테이블을 정리한 뒤 기본 방식으로 다시 넣는다(<see cref="ExternalEnd.Fallback"/>).
/// 이미 있는 테이블의 추가만 하기는 도구가 넣은 행을 가려 지울 수 없어 다시 하지 않고 실패로 둔다. 취소하면 도구 프로세스 트리를 끝낸다(실행기 몫).
/// 도구가 도는 동안은 일시 정지·대기 한도가 듣지 않는다(도구 한 번이 한 명령).
/// </para>
/// </summary>
public partial class CopyRunner
{
    internal const string PhaseExternal = "외부 도구";

    private enum ExternalEnd
    {
        /// <summary>도구가 넣고 확정했다(실패 행은 결과에 넣었다).</summary>
        Loaded,

        /// <summary>도구로 못 넣어 테이블을 정리했다: 부른 쪽이 기본 방식으로 다시 넣는다.</summary>
        Fallback,

        /// <summary>테이블이 실패했다(실패로 두었다).</summary>
        Failed,
    }

    /// <summary>외부 도구로 넣을 테이블인가(사전 점검이 정했고, 이 실행에 준비물과 쓸 수 있는 도구가 있다).</summary>
    private static bool UsesExternalTool(RunState run, CopyTablePlan plan) =>
        plan.Load == LoadMethod.ExternalTool && run.External is not null && run.Report.ExternalTool is { Usable: true } && !run.IsRetry;

    private async Task<ExternalEnd> LoadExternalAsync(RunState run, CopyTablePlan plan, TableState table, RowShape shape, long? estimated, CancellationToken ct)
    {
        var external = run.External!;
        var tool = run.Report.ExternalTool!;
        var name = CopyLoad.ToolName(tool.Kind);
        var fresh = CopyLoad.Fresh(plan);
        var direct = CopyLoad.Direct(plan);

        // 1. 정리(DELETE)·앞 테이블 적재분을 확정한다: 커밋 안 된 DELETE 의 잠금을 도구 세션이 끝없이 기다리지 않게.
        var commit = await ControlLoggedAsync(run, run.Target, CopyCommonStatements.Commit(), ct, $"{name} 적재 전 정리 확정");
        if (!RunState.Accept(commit, table, "외부 도구 적재 전에 정리를 확정하지 못했습니다", ct))
        {
            return ExternalEnd.Failed;
        }

        run.DeletesPersisted = true;
        var login = await external.TargetLogin(ct);
        if (login is null)
        {
            return await FallBackAsync(run, plan, table, "대상 접속 정보(비밀번호)를 다시 받지 못했습니다", ct);
        }

        if (ReadsPerTable(run) && !await BeginTableReadAsync(run, table, ct))
        {
            return ExternalEnd.Failed;
        }

        var columns = CopyLoad.Columns(plan, shape.CopyColumns, _sourceDbms, _targetDbms);
        if (Interlocked.Exchange(ref run.ExternalStaleCleaned, 1) == 0)
        {
            // 앱이 죽어 남은 예전 실행의 임시 폴더(하루 넘은 것)를 실행당 한 번 지운다.
            LoaderWorkspace.DeleteStale(external.WorkRoot, TimeSpan.FromDays(1));
        }

        var select = run.Builder.SourceSelect(table.Name, shape.CopyColumns, run.ReadPoint);
        run.LogStatement(run.Source, select.Sql, select.Binds);
        var streaming = Streams(external, tool);
        var chunkRows = !streaming && external.ChunkRows > 0 ? external.ChunkRows : long.MaxValue;
        var feed = streaming ? "파이프로 흘려 넣음(도구 한 번)"
            : chunkRows < long.MaxValue ? $"조각 {chunkRows.ToString("N0", CultureInfo.InvariantCulture)}행씩(쓰기와 적재를 겹침)" : "데이터 파일 하나";
        run.Log($"{name} 로 넣습니다({(direct ? "direct path" : "일반 경로")}{(direct && !fresh ? ", 이미 있는 테이블" : string.Empty)}) · {feed}");

        // 이미 있는 테이블의 direct path: 도구가 FK·CHECK 를 끄고 넣은 뒤 다시 켠다(REENABLE). 다시 켜지 못한 제약을 찾으려고 전에 꺼진 것을 적어 둔다.
        var disabledBefore = direct && !fresh ? await DisabledConstraintsAsync(run, plan, ct) : null;

        // 2. 원본 → 조각 데이터 파일 → 도구(결정 97). 조각 k 를 도구가 넣는 동안 조각 k+1 을 쓴다. 도구 실행은 한 번에 하나(같은 테이블 direct path 는 겹칠 수 없다).
        var started = Stopwatch.GetTimestamp();
        var maxFailed = run.Job.Options.MaxFailedRows;
        var lobFix = new LobFix();
        var pipe = new ChunkPipe(run, plan, table, shape, columns, tool, login, direct, streaming, maxFailed, estimated, ct);
        string? problem = null;
        try
        {
            var size = Math.Max(1, run.Job.Options.BatchSize);
            ExternalChunk? current = null;
            try
            {
                await foreach (var row in _bulk.StreamRowsAsync(run.Source, CopyCommonStatements.Query(select), select.Binds, SourceReadOptions(run), ct))
                {
                    var masked = shape.Apply(row);
                    table.SourceRows++;
                    if (current is null)
                    {
                        var (opened, openProblem) = await pipe.NewChunkAsync();
                        if (opened is null)
                        {
                            problem = openProblem ?? $"{name} 실행을 준비하지 못했습니다";
                            break; // 파이프: 도구가 파이프를 열기 전에 끝났다
                        }

                        current = opened;
                    }

                    if (shape.TryToPortable(masked, out var portable, out var error)
                        && current.Writer.TryWrite(portable, KeyTexts(shape, masked), out error))
                    {
                        lobFix.Note(columns, portable, shape, masked);
                    }
                    else
                    {
                        table.PendingFailed.Add(new FailedRow(table.Name, shape.KeyOf(masked), error!));
                        if (table.PendingFailed.Count > maxFailed)
                        {
                            await pipe.DrainAsync();
                            table.Fail($"외부 도구용 데이터 파일을 쓰다 실패 행이 상한({maxFailed.ToString("N0", CultureInfo.InvariantCulture)})을 넘었습니다.");
                            table.PendingFailed.Clear();
                            return ExternalEnd.Failed;
                        }
                    }

                    if (table.SourceRows % size == 0)
                    {
                        run.Progress(table.Name, table.SourceRows, estimated, PhaseLoad);
                    }

                    if (current.Writer.Records >= chunkRows)
                    {
                        problem = await pipe.HandAsync(current);
                        current = null;
                        if (problem is not null)
                        {
                            break; // 원본 읽기를 멈춘다(열거를 끝내면 질의도 닫힌다)
                        }
                    }
                }
            }
            catch (IOException ex) when (!ct.IsCancellationRequested && streaming && current is not null)
            {
                // 파이프에 쓰다 끊겼다: 도구가 먼저 끝났다(치명 오류·실패 행 상한 등). 도구의 결과로 판정한다.
                problem = await pipe.BrokenAsync(current, ex);
                current = null;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && (CopyErrors.IsServer(_errors, ex) || ex is IOException or UnauthorizedAccessException))
            {
                await pipe.DrainAsync();
                if (ReadPointFailure(run, table, ex) is { } failure)
                {
                    table.Fail(failure); // 같은 시점 읽기(PF2b): 그 시점으로 못 읽었다 — 지금 데이터로 바꿔 읽지 않는다
                    return ExternalEnd.Failed;
                }

                table.Fail((ex is IOException or UnauthorizedAccessException ? "외부 도구용 데이터 파일을 쓰지 못했습니다: " : "원본을 읽지 못했습니다: ") + SafeError(ex.Message));
                return ExternalEnd.Failed;
            }

            if (problem is null && current is not null)
            {
                problem = await pipe.HandAsync(current);
            }

            problem ??= await pipe.FinishAsync();
        }
        finally
        {
            await pipe.DrainAsync(); // 취소·예외로 나가도 도는 도구를 기다리고 조각 폴더를 지운다
            table.Times.AddReadTicks(pipe.WriteTicks);
            table.Times.AddWriteTicks(pipe.ToolTicks);
            table.Times.AddLoad(started); // 적재 구간 = 조각 쓰기 + 도구(겹침). 결과의 Times 로 나간다(#182)
            table.Pumped = true;
        }

        run.Log($"데이터 파일 {pipe.Records.ToString("N0", CultureInfo.InvariantCulture)}행 · 조각 {pipe.Chunks.ToString(CultureInfo.InvariantCulture)}개{(streaming ? "(파이프)" : string.Empty)}"
                + $" · 쓰기 {CopyLogText.Elapsed(Stopwatch.GetElapsedTime(0, pipe.WriteTicks))} · 도구 {CopyLogText.Elapsed(Stopwatch.GetElapsedTime(0, pipe.ToolTicks))}"
                + $" · 전체 {CopyLogText.Elapsed(Stopwatch.GetElapsedTime(started))}");

        // 3. 결과 판정
        if (problem is not null)
        {
            if (pipe.Loaded > 0 && plan.Rule.Action == TargetAction.AppendOnly && !fresh)
            {
                table.Fail($"{name} 적재가 실패했습니다({problem}). 추가만 하기라 도구가 넣은 {pipe.Loaded.ToString("N0", CultureInfo.InvariantCulture)}행이 남아 있어 기본 방식으로 다시 넣지 않았습니다.");
                table.Loaded = pipe.Loaded;
                table.PendingFailed.Clear();
                return ExternalEnd.Failed;
            }

            return await FallBackAsync(run, plan, table, $"{name} 적재가 실패했습니다({problem})", ct);
        }

        table.Loaded = pipe.Loaded;
        await FixLobNullsAsync(run, plan, table, shape, lobFix, ct);
        if (direct && !fresh)
        {
            await CheckReenabledAsync(run, plan, table, disabledBefore, ct);
        }

        // 도구가 커밋했다: 실패 행을 결과에 넣는다(기본 방식의 테이블마다 커밋과 같다). 변환 실패·도구 거절 행 수를 세어 결과를 「일부 실패」로.
        table.FailedRows += table.PendingFailed.Count;
        foreach (var failed in table.PendingFailed.Take(20))
        {
            run.Log($"실패 행: {failed.Error}", CopyLogKind.Error);
        }

        await ConfirmFailedRowsAsync(run, table);
        table.Note($"외부 도구({name})로 넣었습니다.");
        table.LoadCompleted = table.Outcome != CopyOutcome.Failed;
        return ExternalEnd.Loaded;
    }

    /// <summary>파이프로 흘려 넣는가(결정 98): 설정이 파이프이고 SQL*Loader·Windows 일 때만.</summary>
    private static bool Streams(CopyExternalLoad external, ExternalToolInfo tool) =>
        external.Feed == LoaderFeed.Pipe && tool.Kind == ExternalLoaderKind.SqlLoader && OperatingSystem.IsWindows();

    /// <summary>도구 로그에서 속도를 보는 줄(경로·바인드 배열·읽기 버퍼·걸린 시간)만 한 줄로.</summary>
    internal static string ToolSummary(string? logText)
    {
        if (string.IsNullOrEmpty(logText))
        {
            return string.Empty;
        }

        string[] wanted = ["Path used", "Bind array", "Space allocated for bind array", "Read   buffer bytes", "Elapsed time", "CPU time"];
        var picked = logText.Split('\n')
            .Select(l => l.Trim())
            .Where(l => wanted.Any(w => l.StartsWith(w, StringComparison.OrdinalIgnoreCase)))
            .Select(l => string.Join(' ', l.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
        return string.Join(" · ", picked);
    }

    /// <summary>작업 로그에 남길 도구 출력: 표준 출력·표준 오류·로그 파일(각 앞 4,000자), 비밀번호 자리는 가린다.</summary>
    internal static string ToolOutput(ExternalProcessResult result, string? logText, string? password)
    {
        static string Part(string title, string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return $"[{title}] (없음)";
            }

            var t = text.Trim();
            return $"[{title}]\n" + (t.Length > 4000 ? t[..4000] + " …(잘림)" : t);
        }

        var all = string.Join("\n", Part("표준 출력", result.StandardOutput), Part("표준 오류", result.StandardError), Part("로그 파일", logText));
        return string.IsNullOrEmpty(password) ? all : all.Replace(password, SqlLoaderCommand.PasswordMask, StringComparison.Ordinal);
    }

    /// <summary>도구 결과에서 실패로 볼 이유(없으면 null): 실행 실패 종료 코드·넣은 수를 모름·실패 행 상한·인덱스를 못 쓰게 됨.</summary>
    private static string? ExternalProblem(ExternalLoaderKind kind, ExternalProcessResult result, LoaderLogResult log, int convertFailed, int maxFailed)
    {
        if (result.TimedOut)
        {
            return "시간 제한";
        }

        if (!ExternalLoadControl.ExitOk(kind, result.ExitCode))
        {
            return $"종료 코드 {result.ExitCode.ToString(CultureInfo.InvariantCulture)}" + (log.Fatal.Count > 0 ? " — " + SafeError(string.Join(" ", log.Fatal.Take(4))) : string.Empty);
        }

        if (log.Loaded is null)
        {
            return "로그에서 넣은 행 수를 읽지 못함";
        }

        if (log.ErrorLimitHit || convertFailed + log.Rejected > maxFailed)
        {
            return $"실패 행이 상한({maxFailed.ToString("N0", CultureInfo.InvariantCulture)})을 넘음";
        }

        return log.UnusableIndexes.Count > 0 ? "인덱스를 못 쓰게 됨: " + string.Join(", ", log.UnusableIndexes) : null;
    }

    /// <summary>
    /// 도구로 못 넣었다: 그 테이블을 다시 정리(기본 방식이 지우는 범위, 이번에 만든 테이블은 전부)한 뒤 기본 방식으로 넣게 돌려준다.
    /// 정리할 수 없는 테이블(이미 있는 테이블의 추가만 하기)·정리 실패면 실패로 둔다.
    /// </summary>
    private async Task<ExternalEnd> FallBackAsync(RunState run, CopyTablePlan plan, TableState table, string reason, CancellationToken ct)
    {
        table.PendingFailed.Clear();
        table.SourceRows = 0;
        table.Loaded = 0;
        if (CopyLoad.Direct(plan) && !CopyLoad.Fresh(plan) && await TruncateAfterDirectAsync(run, plan, ct))
        {
            run.Notices.Add($"{table.Name}: {reason}. 테이블을 비운 뒤(TRUNCATE — direct path 가 못 쓰게 둔 인덱스도 되살림) 기본 방식으로 다시 넣습니다.");
            table.Note(reason + " — 기본 방식으로 다시 넣었습니다.");
            return ExternalEnd.Fallback;
        }

        var delete = run.Builder.TargetDelete(table.Name);
        var options = run.HistoryOptions;
        if (delete is null && CopyLoad.Fresh(plan))
        {
            // 이번 실행이 만든 테이블은 사전 점검에 정리 문장이 없다: 도구가 넣다 만 행을 비우는 DELETE 는 테이블을 만든 승인의 일부로 본다
            // (WHERE 없는 DELETE 확인 게이트에 막히지 않게, #177).
            delete = new SqlWithBinds($"DELETE FROM {CopyCommonStatements.Qualified(TargetOwnerOf(plan), plan.Rule.Table)}", new Dictionary<string, BindValue>(StringComparer.Ordinal));
            var confirmed = new HashSet<string>(run.HistoryOptions.PreConfirmed ?? new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal)
            {
                CopyCommonStatements.Delete(delete).Text,
            };
            options = run.HistoryOptions with { PreConfirmed = confirmed };
        }

        if (delete is null)
        {
            if (plan.Rule.Action == TargetAction.AppendOnly)
            {
                // 도구가 아무것도 넣지 않았으면(넣기 전에 실패) 기본 방식으로 넣어도 겹치지 않는다.
                run.Notices.Add($"{table.Name}: {reason}. 기본 방식으로 넣습니다.");
                table.Note(reason + " — 기본 방식으로 넣었습니다.");
                return ExternalEnd.Fallback;
            }

            table.Fail(reason + ".");
            return ExternalEnd.Failed;
        }

        var r = await ExecuteLoggedAsync(run, run.Target, CopyCommonStatements.Delete(delete), delete.Binds, ct, options);
        if (r.Status != ExecutionStatus.Succeeded)
        {
            table.Fail($"{reason}. 기본 방식으로 다시 넣으려고 정리(DELETE)했지만 실패했습니다: {Describe(r)}");
            return ExternalEnd.Failed;
        }

        run.Notices.Add($"{table.Name}: {reason}. 테이블을 정리한 뒤 기본 방식으로 다시 넣습니다.");
        table.Note(reason + " — 기본 방식으로 다시 넣었습니다.");
        return ExternalEnd.Fallback;
    }

    /// <summary>대상 테이블의 꺼진 제약 이름(이미 있는 테이블의 direct path 전·후 비교용). 읽지 못하면 null(비교하지 않는다).</summary>
    private async Task<HashSet<string>?> DisabledConstraintsAsync(RunState run, CopyTablePlan plan, CancellationToken ct)
    {
        try
        {
            var rows = await RowsAsync(run, run.Target,
                CopyCommonStatements.Query("SELECT CONSTRAINT_NAME FROM ALL_CONSTRAINTS WHERE OWNER = :OWN AND TABLE_NAME = :TBL AND STATUS = 'DISABLED'"),
                new Dictionary<string, BindValue>(StringComparer.Ordinal)
                {
                    ["OWN"] = new(BindDataType.Varchar2, TargetOwnerOf(plan)),
                    ["TBL"] = new(BindDataType.Varchar2, plan.Rule.Table),
                }, ct);
            return rows.Select(r => Convert.ToString(r[0], CultureInfo.InvariantCulture) ?? string.Empty).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (CopyErrors.IsServer(_errors, ex))
        {
            run.Log($"꺼진 제약을 읽지 못했습니다(direct path 뒤 다시 켜졌는지 확인하지 않음): {SafeError(ex.Message)}", CopyLogKind.Warning);
            return null;
        }
    }

    /// <summary>
    /// 이미 있는 테이블의 direct path 뒤: 도구가 끈 FK·CHECK 가 다시 켜졌는지 본다(결정 96). 다시 켜지 못한 제약(검증 실패 등)이 있으면
    /// 결과를 「일부 실패」로 두고 알린다 — 사용자가 고친 뒤 <c>ALTER TABLE … ENABLE CONSTRAINT</c> 로 켠다.
    /// </summary>
    private async Task CheckReenabledAsync(RunState run, CopyTablePlan plan, TableState table, HashSet<string>? before, CancellationToken ct)
    {
        if (before is null || await DisabledConstraintsAsync(run, plan, ct) is not { } after)
        {
            return;
        }

        var left = after.Except(before, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (left.Count == 0)
        {
            return;
        }

        var names = string.Join(", ", left);
        table.Degrade($"direct path 적재 뒤 다시 켜지 못한 제약이 있습니다: {names}. 데이터를 확인한 뒤 ALTER TABLE … ENABLE CONSTRAINT 로 켜세요.");
        run.Notices.Add($"{table.Name}: direct path 적재 뒤 제약 {names} 이(가) 꺼진 채 남았습니다(다시 켤 때 검증 실패).");
    }

    /// <summary>
    /// 이미 있는 테이블에 direct path 로 넣다 실패했을 때의 정리: <c>TRUNCATE</c> 는 도구가 못 쓰게 둔 인덱스도 다시 쓸 수 있게 만든다
    /// (DELETE 는 못 쓰는 고유 인덱스에 막힌다). 이 실행의 정리가 이미 테이블 전체를 비웠으므로 지우는 범위는 같다. 실패하면 false(부른 쪽이 DELETE 로 다시 한다).
    /// </summary>
    private async Task<bool> TruncateAfterDirectAsync(RunState run, CopyTablePlan plan, CancellationToken ct)
    {
        var stmt = CopyCommonStatements.RecreateDdl($"TRUNCATE TABLE {CopyCommonStatements.Qualified(TargetOwnerOf(plan), plan.Rule.Table)}");
        var confirmed = new HashSet<string>(run.HistoryOptions.PreConfirmed ?? new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal) { stmt.Text };
        var r = await ExecuteLoggedAsync(run, run.Target, stmt, new Dictionary<string, BindValue>(StringComparer.Ordinal), ct,
                                         run.HistoryOptions with { PreConfirmed = confirmed });
        return r.Status == ExecutionStatus.Succeeded;
    }

    private static string TargetOwnerOf(CopyTablePlan plan) => plan.Target.Table.Owner;

    private static IReadOnlyList<string?> KeyTexts(RowShape shape, object?[] row)
    {
        var key = shape.KeyOf(row);
        return [.. shape.KeyNames.Select(k => key.TryGetValue(k, out var v) ? v : null)];
    }

    private static Dictionary<string, string?> KeyOf(RowShape shape, IReadOnlyList<string?> texts)
    {
        var key = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var i = 0; i < shape.KeyNames.Count && i < texts.Count; i++)
        {
            key[shape.KeyNames[i]] = texts[i];
        }

        return key;
    }
}
