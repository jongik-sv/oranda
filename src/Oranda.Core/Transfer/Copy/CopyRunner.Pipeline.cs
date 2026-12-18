using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using Oranda.Core.Execution;

namespace Oranda.Core.Transfer.Copy;

/// <summary>
/// 테이블 하나의 적재 흐름(PF1): 원본 읽기 → 대상 쓰기, 멈춤 감시(결정 70)·테이블당 대기 한도(결정 73).
/// <para>
/// 기본은 읽기와 쓰기를 겹친다(결정 69, <see cref="PumpOverlappedAsync"/>): 읽기 작업이 원본 행을 배치로 묶어 크기가 정해진 채널에 넣고,
/// 쓰기 작업(부른 흐름)이 채널에서 꺼내 배치마다 보낸다. 세션은 그대로 원본 하나·대상 하나다(세션 명령 관문 D-041: 세션마다 명령 하나 —
/// 원본 세션은 읽기 작업만, 대상 세션은 쓰기 흐름만 쓴다). <see cref="CopyOptions.SerialReadWrite"/> 면 옛 동작 그대로 번갈아 한다(<see cref="PumpSeriallyAsync"/>).
/// </para>
/// <para>
/// 두 흐름 모두 표 세이브포인트·배치 세이브포인트·실패 행 상한·커밋 방식은 그대로다(배치는 쓰기 흐름 하나가 차례로 보낸다). 쓰기가 멈추면(상한 초과·거부)
/// 읽기를 취소하고, 읽기가 실패하면 쓰기는 지금 배치만 끝내고 남은 버퍼를 버린 뒤 부른 쪽이 표를 되돌린다. 끝날 때는 언제나 두 작업을 모두 기다려 예외를 관찰한다.
/// </para>
/// <para>
/// 뒤에 올 테이블 동시 복사(PF2: 레인 = 세션 한 쌍)는 레인마다 이 흐름(<see cref="PumpTableAsync"/>)을 그대로 쓴다. 세션은 지금 <see cref="RunState"/> 의 한 쌍이다.
/// </para>
/// </summary>
public partial class CopyRunner
{
    /// <summary>
    /// 채널에 기다리게 둘 배치 수(LOB 없는 테이블). 메모리에는 많아야 이 수 + 2 배치(읽는 중 하나·쓰는 중 하나)가 있다 — 옛 동작은 1 배치.
    /// 2 면 원본·대상 속도가 배치 하나 정도 흔들려도 서로 기다리지 않는다.
    /// </summary>
    internal const int BufferedBatches = 2;

    /// <summary>
    /// LOB(CLOB·NCLOB·BLOB) 열이 있는 테이블의 채널 배치 수. 대량 읽기는 LOB 를 통째로 메모리에 올리므로(<see cref="IBulkExecutionService.StreamRowsAsync"/>)
    /// 배치 하나가 클 수 있다: 겹치기에 꼭 필요한 하나만 둔다(많아야 3 배치 = 옛 동작의 3배, LOB 없는 테이블은 4배). 더 줄이려면 배치 크기를 줄인다.
    /// </summary>
    internal const int BufferedLobBatches = 1;

    /// <summary>
    /// 테이블 원본 읽기의 LOB 미리 받기 크기(<see cref="ExecutionOptions.LobPrefetchSize"/>, CLOB·NCLOB 글자 · BLOB 바이트, PF3).
    /// 이보다 짧은 LOB 은 행과 함께 와서 행마다 서버를 다시 부르지 않고, 긴 값만 옛 방식처럼 나머지를 따로 읽는다(긴 값은 옮기는 시간이 왕복보다 훨씬 길다).
    /// 메모리: 배치에 쌓이는 양은 그대로다(옛 동작도 LOB 을 끝까지 읽어 배치에 담았다, 배치 수 = <see cref="BufferedLobBatches"/>).
    /// 더해지는 것은 원본 드라이버의 행 버퍼뿐이고 드라이버가 왕복 한 번 양에 상한을 둔다(Oracle 32MB). 64K 는 업무 테이블 LOB 대부분을 덮는 크기다.
    /// <see cref="CopyOptions.NoLobPrefetch"/> 면 넘기지 않는다.
    /// </summary>
    internal const int LobPrefetchSize = 64 * 1024;

    /// <summary>멈춤 감시 시각. 시험이 줄인다(실행기 인스턴스마다라 시험끼리 섞이지 않는다).</summary>
    internal CopyWatchTiming WatchTiming { get; set; } = CopyWatchTiming.Default;

    /// <summary>적재 흐름이 끝난 모양.</summary>
    private enum PumpEnd
    {
        /// <summary>끝까지 읽고 썼다(쓰기가 상한 초과 등으로 표를 실패로 두었을 수 있다 — 부른 쪽이 <see cref="TableState.Outcome"/> 를 본다).</summary>
        Done,

        /// <summary>원본 읽기가 서버 오류로 실패했다. 표를 되돌리고 실패로 두었다.</summary>
        ReadFailed,

        /// <summary>한 명령이 대기 한도를 넘어 취소했다(그 쪽 = <see cref="PumpResult.Side"/>). 표는 아직 되돌리지 않았다.</summary>
        WaitLimit,

        /// <summary>중지·대기 한도로 취소했는데 명령이 정해진 시간 안에 돌아오지 않았다(그 쪽 = <see cref="PumpResult.Side"/>).</summary>
        Stuck,
    }

    /// <param name="SourceHeld">
    /// <see cref="PumpEnd.Stuck"/> 이고 대상 명령이 돌아오지 않을 때, 원본 읽기도 <see cref="CopyWatchTiming.CancelGrace"/> 안에 끝나지 않았다
    /// (「읽기·쓰기 번갈아」면 멈춘 쓰기가 원본 커서를 쥔 채다): 원본 세션도 더 쓰지 않는다(리뷰 PF1-1).
    /// </param>
    private readonly record struct PumpResult(PumpEnd End, SideWatch? Side, bool SourceHeld = false);

    /// <summary>멈춤 감시가 보고하는 자리: 테이블·예상 건수·단계(적재 또는 대상 정리).</summary>
    private sealed record WatchScope(TableState Table, long? Estimated, string Phase);

    /// <summary>테이블 하나 적재에 필요한 것(문장·열 배치·예상 건수·일시 정지 신호).</summary>
    private sealed record TableLoad(CopyTablePlan Plan, TableState Table, RowShape Shape, SqlStatement Dml, SqlWithBinds Select,
                                    long? Estimated, CopyRunControl Control);

    /// <summary>읽기 작업이 남긴 실패(쓰기 흐름이 배치마다 본다).</summary>
    private sealed class ReadOutcome
    {
        private Exception? _error;

        public Exception? Error => Volatile.Read(ref _error);

        public void Fail(Exception error) => Volatile.Write(ref _error, error);
    }

    /// <summary>
    /// 테이블 하나를 읽고 쓴다(표 세이브포인트·읽기 시점은 부른 쪽이 이미 세웠다). 멈춤 감시를 함께 돌리고, 끝나면 감시를 멈추고 기다린다.
    /// 중지면 <see cref="OperationCanceledException"/> 이 그대로 올라간다(멈춘 명령이 돌아오지 않을 때만 <see cref="PumpEnd.Stuck"/>).
    /// </summary>
    private async Task<PumpResult> PumpTableAsync(RunState run, TableLoad load, CancellationToken ct)
    {
        var watch = new TableWatch(WaitLimit(run), ct);
        Task? abandoned = null;
        using var stopMonitor = new CancellationTokenSource();
        var monitor = MonitorAsync(run, new WatchScope(load.Table, load.Estimated, PhaseLoad), watch, stopMonitor.Token);
        try
        {
            var pump = run.Job.Options.SerialReadWrite ? PumpSeriallyAsync(run, load, watch, ct) : PumpOverlappedAsync(run, load, watch, ct);
            if (await Task.WhenAny(pump, watch.Stuck) != pump)
            {
                // 돌아오지 않는 명령을 더 기다리지 않는다. 남은 작업은 끝날 때 예외만 관찰한다(세션은 부른 쪽이 버린다).
                // 반대쪽 취소는 스레드 풀에서 보낸다(SideWatch.Cancel): 감시(취소 토큰)는 남은 작업이 끝난 뒤에 버린다 — 여기서 버리면
                // 취소가 닿기 전에 토큰이 사라져 꽉 찬 채널을 기다리는 읽기 작업이 원본 세션(명령 관문)을 쥔 채 남는다(리뷰 PF1-1).
                abandoned = pump;
                watch.CancelAll();
                ObserveLater(pump);
                var stuck = watch.StuckSide!;
                var sourceHeld = stuck.Side == CopyWaitSide.Target && !await CompletesWithin(watch.SourceReleased, WatchTiming.CancelGrace);
                return new PumpResult(PumpEnd.Stuck, stuck, sourceHeld);
            }

            return new PumpResult(await pump ? PumpEnd.Done : PumpEnd.ReadFailed, null);
        }
        catch (Exception) when (!ct.IsCancellationRequested && watch.LimitSide is { } side)
        {
            // 대기 한도로 취소한 명령이 어떤 모양으로 올라오든(취소 예외·취소 결과를 받은 Accept 의 취소 예외) 대기 한도 초과다.
            return new PumpResult(PumpEnd.WaitLimit, side);
        }
        finally
        {
            stopMonitor.Cancel();
            await monitor; // 감시는 예외를 올리지 않는다
            if (watch.Source.ShownMinute != 0 || watch.Target.ShownMinute != 0)
            {
                // 멈춤 표시가 남은 채 끝났다(대기 한도·중지): 표시를 지운다.
                run.ReportWaits(load.Table.Name, load.Table.SourceRows, load.Estimated, load.Table.Loaded, []);
            }

            EndProbe(run, watch.Target);
            DisposeWhenDone(watch, abandoned);
        }
    }

    /// <summary>작업 옵션의 테이블당 대기 한도(명령 하나). null = 없음.</summary>
    private TimeSpan? WaitLimit(RunState run) =>
        run.Job.Options.WaitLimitMinutes > 0 ? WatchTiming.LimitUnit * run.Job.Options.WaitLimitMinutes : null;

    /// <summary>감시를 버린다. 버린(돌아오지 않는) 작업이 있으면 그 작업이 끝난 뒤에 버린다(끝나지 않으면 토큰 몇 개가 남는다 — 세션도 버렸다).</summary>
    private static void DisposeWhenDone(TableWatch watch, Task? abandoned)
    {
        if (abandoned is null)
        {
            watch.Dispose();
            return;
        }

        _ = abandoned.ContinueWith(_ => watch.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary><paramref name="task"/> 가 <paramref name="within"/> 안에 끝나는가. 먼저 끝나면 기다리던 Delay 타이머를 취소한다(CA2027).</summary>
    private static async Task<bool> CompletesWithin(Task task, TimeSpan within)
    {
        using var delayCancel = new CancellationTokenSource();
        var completed = await Task.WhenAny(task, Task.Delay(within, delayCancel.Token)) == task;
        await delayCancel.CancelAsync();
        return completed;
    }

    /// <summary>
    /// 대상 명령 하나(대상 정리 DELETE·「테이블마다 커밋」의 COMMIT)를 적재와 같은 멈춤 감시 아래 보낸다(결정 70·73, 리뷰 PF1-4):
    /// 10초 넘게 응답이 없으면 멈춤 표시, 대기 한도를 넘으면 취소(취소가 예외로 올라오면 <see cref="PumpEnd.WaitLimit"/>, 「취소됨」 결과로 오면
    /// <see cref="PumpEnd.Done"/> 과 그 결과 — 부른 쪽이 <see cref="SideWatch.LimitHit"/> 로 본다), 취소한 명령이 <see cref="CopyWatchTiming.CancelGrace"/> 안에
    /// 돌아오지 않으면 <see cref="PumpEnd.Stuck"/>(부른 쪽이 세션을 버린다). 중지면 <see cref="OperationCanceledException"/> 이 그대로 올라간다.
    /// </summary>
    /// <param name="send">명령을 보낸다. 받은 토큰(실행 중지 + 대기 한도)으로 보낸다.</param>
    private async Task<(PumpEnd End, T? Result, SideWatch Side)> WatchTargetCommandAsync<T>(RunState run, TableState table, long? estimated, CopyWaitStep step,
                                                                                           Func<CancellationToken, Task<T>> send, CancellationToken ct)
    {
        var watch = new TableWatch(WaitLimit(run), ct, step);
        var side = watch.Target;
        Task? abandoned = null;
        using var stopMonitor = new CancellationTokenSource();
        var monitor = MonitorAsync(run, new WatchScope(table, estimated, side.Phase), watch, stopMonitor.Token);
        try
        {
            side.Busy();
            var command = send(side.Token);
            if (await Task.WhenAny(command, watch.Stuck) != command)
            {
                abandoned = command;
                ObserveLater(command);
                return (PumpEnd.Stuck, default, side);
            }

            // 대기 한도 취소가 예외 없이 「취소됨」 결과로 돌아오면(트랜잭션 제어) 부른 쪽이 결과와 Side.LimitHit 로 본다:
            // 한도를 넘는 순간 명령이 성공했을 수도 있어 결과를 보지 않고는 실패로 둘 수 없다.
            return (PumpEnd.Done, await command, side);
        }
        catch (Exception) when (!ct.IsCancellationRequested && side.LimitHit)
        {
            return (PumpEnd.WaitLimit, default, side);
        }
        finally
        {
            side.Idle();
            stopMonitor.Cancel();
            await monitor; // 감시는 예외를 올리지 않는다
            if (side.ShownMinute != 0)
            {
                run.ReportWaits(table.Name, table.SourceRows, estimated, table.Loaded, [], side.Phase);
            }

            EndProbe(run, side);
            DisposeWhenDone(watch, abandoned);
        }
    }

    /// <summary>
    /// 옛 동작(「읽기·쓰기 번갈아」): 원본 행을 읽다 배치가 차면 쓰기를 기다린 뒤 다시 읽는다. 끝까지 읽었거나 쓰기가 멈췄으면 true,
    /// 원본 읽기가 서버 오류로 실패해 표를 되돌렸으면 false.
    /// </summary>
    private async Task<bool> PumpSeriallyAsync(RunState run, TableLoad load, TableWatch watch, CancellationToken ct)
    {
        var (table, shape, dml, select) = (load.Table, load.Shape, load.Dml, load.Select);
        var batch = new List<object?[]>(run.Job.Options.BatchSize);
        var stop = false;
        try
        {
            watch.Source.Busy();
            await using var rows = _bulk.StreamRowsAsync(run.Source, CopyCommonStatements.Query(select), select.Binds, SourceReadOptions(run), watch.Source.Token)
                .GetAsyncEnumerator(CancellationToken.None); // 토큰은 호출 인자로 넘겼다
            while (await NextRowAsync(rows, table))
            {
                watch.Source.Touch();
                AddMasked(batch, shape, rows.Current, table);
                table.SourceRows++;
                if (batch.Count < run.Job.Options.BatchSize)
                {
                    continue;
                }

                // 쓰는 동안 원본은 다음 행을 기다리지 않는다(커서만 열려 있다): 원본 멈춤으로 보지 않는다.
                watch.Source.Idle();
                stop = !await FlushAsync(run, table, shape, dml, batch, load.Control, watch.Target, watch.Target.Token);
                batch.Clear();
                run.Progress(table.Name, table.SourceRows, load.Estimated, PhaseLoad, table.Loaded);
                if (stop)
                {
                    break;
                }

                watch.Source.Busy();
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && watch.LimitSide is null && CopyErrors.Server(_errors, ex) is { } error)
        {
            await ReadFailedAsync(run, table, ex, error, ct);
            return false;
        }
        finally
        {
            watch.Source.Idle();
            watch.ReleaseSource(); // 원본 커서를 닫았다(위 try 블록을 나가며 rows 를 버렸다)
        }

        if (!stop && batch.Count > 0)
        {
            await FlushAsync(run, table, shape, dml, batch, load.Control, watch.Target, watch.Target.Token);
        }

        return true;
    }

    /// <summary>
    /// 읽기·쓰기 겹치기(결정 69): 읽기 작업(스레드 풀)이 배치를 채널에 넣고 이 흐름이 꺼내 보낸다. 반환은 <see cref="PumpSeriallyAsync"/> 와 같다.
    /// 두 작업은 어느 길로 끝나든 둘 다 끝난 뒤 돌아온다(읽기 작업은 예외를 밖으로 내지 않고 <see cref="ReadOutcome"/> 에 남긴다).
    /// </summary>
    private async Task<bool> PumpOverlappedAsync(RunState run, TableLoad load, TableWatch watch, CancellationToken ct)
    {
        var table = load.Table;
        var channel = Channel.CreateBounded<List<object?[]>>(new BoundedChannelOptions(HasLob(load) ? BufferedLobBatches : BufferedBatches)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        var read = new ReadOutcome();

        // 원본 드라이버의 비동기 호출이 실제로는 스레드를 붙잡을 수 있어(동기 구현) 읽기는 스레드 풀에서 돌린다: 쓰기 흐름과 실제로 겹치게.
        var reading = Task.Run(async () =>
        {
            try
            {
                await ReadBatchesAsync(run, load, watch.Source, channel.Writer);
            }
            catch (Exception ex)
            {
                read.Fail(ex);
            }
            finally
            {
                watch.Source.Idle();
                channel.Writer.TryComplete();
                watch.ReleaseSource(); // 원본 커서를 닫았다(ReadBatchesAsync 가 rows 를 버렸다)
            }
        }, CancellationToken.None);

        bool stop;
        try
        {
            stop = await WriteBatchesAsync(run, load, watch.Target, channel.Reader, read);
        }
        catch
        {
            // 쓰기 쪽 예외(중지·대기 한도·예상 못 한 오류): 읽기를 멈추고 끝날 때까지 기다린 뒤 그대로 올린다.
            watch.Source.StopReading();
            await reading;
            throw;
        }

        if (stop)
        {
            // 쓰기가 표를 멈췄다(실패 행 상한·거부): 읽기도 멈춘다. 그 뒤의 읽기 오류(취소 포함)는 이 표의 결과와 상관없다.
            watch.Source.StopReading();
            await reading;
            return true;
        }

        await reading;
        if (read.Error is not { } error)
        {
            return true;
        }

        ct.ThrowIfCancellationRequested();
        if (watch.LimitSide is null && CopyErrors.Server(_errors, error) is { } dbError)
        {
            await ReadFailedAsync(run, table, error, dbError, ct);
            return false;
        }

        // 정책 거부·규칙 오류·대기 한도 취소: 옛 동작과 같은 곳(LoadTableAsync·PumpTableAsync)에서 받는다.
        ExceptionDispatchInfo.Capture(error).Throw();
        return false;
    }

    /// <summary>읽기 작업: 원본 행을 배치로 묶어 채널에 넣는다. 채널이 차서 기다리는 동안은 원본 멈춤으로 보지 않는다.</summary>
    private async Task ReadBatchesAsync(RunState run, TableLoad load, SideWatch reader, ChannelWriter<List<object?[]>> batches)
    {
        var size = run.Job.Options.BatchSize;
        var table = load.Table;
        var select = load.Select;
        var batch = new List<object?[]>(size);
        reader.Busy();
        await using var rows = _bulk.StreamRowsAsync(run.Source, CopyCommonStatements.Query(select), select.Binds, SourceReadOptions(run), reader.Token)
            .GetAsyncEnumerator(CancellationToken.None); // 토큰은 호출 인자로 넘겼다
        while (await NextRowAsync(rows, table))
        {
            reader.Touch();
            AddMasked(batch, load.Shape, rows.Current, table);
            table.SourceRows++; // 읽기 작업만 바꾼다(쓰기 흐름·감시는 진행 보고에 읽기만 한다)
            if (batch.Count < size)
            {
                continue;
            }

            reader.Idle();
            await batches.WriteAsync(batch, reader.Token);
            reader.Busy();
            batch = new List<object?[]>(size);
        }

        reader.Idle();
        if (batch.Count > 0)
        {
            await batches.WriteAsync(batch, reader.Token);
        }
    }

    /// <summary>쓰기 흐름: 채널의 배치를 차례로 보낸다. 표를 멈췄으면(상한 초과·거부) true. 읽기가 실패했으면 남은 배치를 버리고 false.</summary>
    private async Task<bool> WriteBatchesAsync(RunState run, TableLoad load, SideWatch writer, ChannelReader<List<object?[]>> batches, ReadOutcome read)
    {
        var table = load.Table;
        while (await batches.WaitToReadAsync(writer.Token))
        {
            while (batches.TryRead(out var batch))
            {
                if (read.Error is not null)
                {
                    return false; // 읽기 실패: 버퍼를 버린다(표는 부른 쪽이 되돌린다)
                }

                var stop = !await FlushAsync(run, table, load.Shape, load.Dml, batch, load.Control, writer, writer.Token);
                run.Progress(table.Name, table.SourceRows, load.Estimated, PhaseLoad, table.Loaded);
                if (stop)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// 원본 테이블 행을 읽는 대량 읽기 옵션: <see cref="RunState.BulkOptions"/> 에 LOB 미리 받기(<see cref="LobPrefetchSize"/>)를 더한다(PF3).
    /// <see cref="CopyOptions.NoLobPrefetch"/> 면 그대로. 대상 COUNT·카탈로그 조회 같은 다른 읽기는 이것을 쓰지 않는다.
    /// </summary>
    private static ExecutionOptions SourceReadOptions(RunState run) =>
        run.Job.Options.NoLobPrefetch ? run.BulkOptions : run.BulkOptions with { LobPrefetchSize = LobPrefetchSize };

    /// <summary>
    /// 원본 행 하나를 받는다. 받기까지 걸린 시간(커서 열기 포함 — 원본 DB 를 기다린 시간)을 표의 읽기 시간에 더한다(결정 74). 겹치기에서는 읽기 작업이
    /// 채널을 기다린 시간이 들어가지 않는다(그때는 이것을 부르지 않는다).
    /// </summary>
    private static async ValueTask<bool> NextRowAsync(IAsyncEnumerator<object?[]> rows, TableState table)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            return await rows.MoveNextAsync();
        }
        finally
        {
            table.Times.AddRead(started);
        }
    }

    /// <summary>마스킹을 건 행을 배치에 넣는다. 그 시간은 표의 변환 시간이다(결정 74).</summary>
    private static void AddMasked(List<object?[]> batch, RowShape shape, object?[] row, TableState table)
    {
        var started = Stopwatch.GetTimestamp();
        batch.Add(shape.Apply(row));
        table.Times.AddConvert(started);
    }

    /// <summary>원본 읽기가 서버 오류로 실패: 스냅샷이 너무 오래됐으면 실행 전체를 멈추고, 이 표의 적재분을 되돌린 뒤 실패로 둔다.</summary>
    private async Task ReadFailedAsync(RunState run, TableState table, Exception ex, DbError error, CancellationToken ct)
    {
        if (ReadPointFailure(run, table, ex) is { } failure)
        {
            // 같은 시점 읽기 + 동시 복사(PF2b): 그 시점으로 못 읽었다. 지금 데이터로 바꿔 읽지 않고 이 테이블을 실패로(시점 데이터를 잃었으면 전체 중단).
            await RollbackTableAsync(run, table, ct);
            table.Fail(failure);
            return;
        }

        if (error.Kind == DbErrorKind.SnapshotTooOld)
        {
            run.Notices.Add($"{table.Name}: 원본 읽기가 오래 걸려 이전 시점 데이터를 읽지 못했습니다{ErrorNameNote(_sourceDialect.SnapshotTooOldErrorName)}. 기간을 줄이거나 나눠 실행하세요.");
            run.Abort(null);
        }

        await RollbackTableAsync(run, table, ct);
        table.Fail("원본을 읽지 못했습니다: " + SafeError(ex.Message));
    }

    /// <summary>복사 열에 LOB(CLOB·NCLOB·BLOB)가 있는가(채널 배치 수를 줄인다). 형식을 모르면 LOB 가 아닌 것으로 본다.</summary>
    private bool HasLob(TableLoad load)
    {
        var copied = load.Shape.CopyColumns.ToHashSet(StringComparer.Ordinal);
        foreach (var column in load.Plan.Source.Columns.Where(c => copied.Contains(c.Name)))
        {
            try
            {
                if (_sourceCodec.KindOf(column.DataType) is BulkKind.Clob or BulkKind.Blob)
                {
                    return true;
                }
            }
            catch (NotSupportedException)
            {
                // 대량 읽기가 모르는 형식: 열 배치(RowShape)가 따로 막는다.
            }
        }

        return false;
    }

    private static void ObserveLater(Task task) =>
        _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
}
