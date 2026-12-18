using System.Diagnostics;
using System.Globalization;

namespace Oranda.Core.Transfer.Copy;

/// <summary>
/// 복사 실행기의 멈춤 감시(결정 70·73): 감시 루프, 대기 원인 읽기(WH1), 표·세션 쪽 감시 상태(<see cref="TableWatch"/>·<see cref="SideWatch"/>).
/// </summary>
public partial class CopyRunner
{
    // ---- 멈춤 감시 ----

    /// <summary>
    /// 멈춤 감시(결정 70·73): <see cref="CopyWatchTiming.Tick"/> 마다 두 쪽을 본다. 응답 없이 <see cref="CopyWatchTiming.StallAfter"/> 를 넘으면
    /// 테이블 진행 줄(단계 칸)과 작업 로그·실행 기록에 「배치 n 쓰는 중 · m분째 대기」/「원본 읽는 중 · m분째」를 남기고 분이 바뀔 때마다 고친다.
    /// 대기 한도를 넘으면 그 쪽 명령을 취소한다. 취소(중지 포함)한 명령이 <see cref="CopyWatchTiming.CancelGrace"/> 안에 돌아오지 않으면 적재 흐름에 알린다.
    /// 감시가 실패해도 적재는 멈추지 않는다(예외를 올리지 않는다).
    /// </summary>
    private async Task MonitorAsync(RunState run, WatchScope scope, TableWatch watch, CancellationToken stop)
    {
        var timing = WatchTiming;
        try
        {
            using var timer = new PeriodicTimer(timing.Tick);
            while (await timer.WaitForNextTickAsync(stop))
            {
                await CheckWaitsAsync(run, scope, watch, timing);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // 적재 흐름이 끝났다.
        }
        catch (Exception ex)
        {
            run.Log("멈춤 감시를 계속하지 못했습니다: " + SafeError(ex.Message), CopyLogKind.Warning, scope.Table.Name, scope.Phase);
        }
    }

    private static async Task CheckWaitsAsync(RunState run, WatchScope scope, TableWatch watch, CopyWatchTiming timing)
    {
        var table = scope.Table;
        var phase = scope.Phase;
        var changed = false;
        foreach (var side in watch.Sides)
        {
            if (side.Waiting is not { } waited)
            {
                if (side.ShownMinute != 0)
                {
                    side.ShownMinute = 0;
                    changed = true;
                }

                EndProbe(run, side); // 대기가 끝났다: 대기 원인을 지우고 감시 세션을 닫게 한다(WH1)
                continue;
            }

            if (watch.Run.IsCancellationRequested || side.LimitHit || side.StopRequested)
            {
                // 취소를 보냈다(중지·대기 한도·쓰기가 멈춰 읽기를 멈춤): 돌아오기를 기다린다. 너무 오래면 적재 흐름이 그 세션을 버린다.
                side.CancelledAt ??= Stopwatch.GetTimestamp();
                if (Stopwatch.GetElapsedTime(side.CancelledAt.Value) >= timing.CancelGrace)
                {
                    watch.SignalStuck(side);
                }

                continue;
            }

            // 대기 원인(WH1): 대상 명령이 30초 넘게 기다리면 감시 세션으로 읽는다. 읽기는 감시 흐름과 따로 돌려(감시 조회도 막힐 수 있다)
            // 대기 한도 판정을 늦추지 않는다. 결과는 다음 감시 차례에 대기 줄에 붙는다.
            if (side.Side == CopyWaitSide.Target && run.WaitProbe is { IsOff: false } probe && waited > probe.StartAfter
                && side.Probing is not { IsCompleted: false })
            {
                side.Probed = true;
                side.Probing = ProbeWaitAsync(run, probe, side, side.WaitStamp, waited, table.Name, phase);
            }

            if (waited >= timing.StallAfter)
            {
                var wait = side.Wait(waited);
                if (wait.Minute != side.ShownMinute || !string.Equals(wait.Cause, side.ShownCause, StringComparison.Ordinal))
                {
                    side.ShownMinute = wait.Minute;
                    side.ShownCause = wait.Cause;
                    changed = true;
                    var text = CopyLogText.Wait(wait);
                    run.Log(text, CopyLogKind.Warning, table.Name, phase);
                    await RecordEventAsync(run, "wait", table.Name, text);
                }
            }

            if (watch.Limit is { } limit && waited >= limit)
            {
                side.LimitHit = true;
                side.CancelledAt = Stopwatch.GetTimestamp();
                var text = $"대기 한도({run.Job.Options.WaitLimitMinutes.ToString(CultureInfo.InvariantCulture)}분)를 넘어 {side.Describe()} 명령을 취소합니다.";
                run.Log(text, CopyLogKind.Error, table.Name, phase);
                await RecordEventAsync(run, "waitLimit", table.Name, text);
                side.Cancel();
            }
        }

        if (changed)
        {
            var waits = new List<CopyWait>();
            foreach (var side in watch.Sides)
            {
                if (side.ShownMinute != 0 && side.Waiting is { } waited)
                {
                    waits.Add(side.Wait(waited));
                }
            }

            run.ReportWaits(table.Name, table.SourceRows, scope.Estimated, table.Loaded, waits, phase);
        }
    }

    /// <summary>
    /// 대기 원인을 한 번 읽어 그 쪽 감시에 둔다(WH1). 읽는 사이 그 대기가 끝났으면(다음 배치·한 행 진행 포함, <paramref name="stamp"/> 가 다르면) 버린다.
    /// 볼 권한이 없어 그만둔 안내는 실행 끝에 한 번 남긴다(<see cref="NoteWaitProbe"/>: 안내 목록은 실행 흐름에서만 바꾼다).
    /// 감시는 복사를 막지 않는다: 예외는 작업 로그 경고로만 남긴다.
    /// </summary>
    private static async Task ProbeWaitAsync(RunState run, CopyWaitProbe probe, SideWatch side, long stamp, TimeSpan waited, string table, string phase)
    {
        try
        {
            var cause = await Task.Run(() => probe.DescribeAsync(run.Target, waited, CancellationToken.None));
            if (side.WaitStamp == stamp)
            {
                side.Cause = cause;
            }
        }
#pragma warning disable CA1031 // 대기 원인 감시는 복사를 막지 않는다.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            run.Log("대기 원인을 읽지 못했습니다: " + SafeError(ex.Message), CopyLogKind.Warning, table, phase);
        }
    }

    /// <summary>그 쪽 대기가 끝났다: 대기 원인을 지우고, 감시 세션을 썼으면 기다리는 세션이 더 없을 때 닫게 한다(기다리지 않는다).</summary>
    private static void EndProbe(RunState run, SideWatch side)
    {
        side.Cause = null;
        side.ShownCause = null;
        if (!side.Probed || run.WaitProbe is not { } probe)
        {
            return;
        }

        side.Probed = false;

        // 읽던 원인이 있으면 그 조회가 끝난 뒤 닫는다(먼저 닫으면 늦게 온 조회가 감시 세션을 다시 연다).
        var probing = side.Probing ?? Task.CompletedTask;
        side.Probing = null;
        _ = probing.ContinueWith(_ => probe.EndWaitAsync(run.Target), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
    }

    /// <summary>실행 끝: 볼 권한이 없어 대기 원인 감시를 그만두었으면 안내를 한 번 남긴다(WH1).</summary>
    private static void NoteWaitProbe(RunState run)
    {
        if (run.WaitProbe?.TakeNotice() is { } notice)
        {
            run.Notices.Add(notice);
        }
    }

    /// <summary>실행 기록(copy-runs)에 사건 한 줄. 기록 실패는 적재를 끊지 않는다(작업 로그에 경고만).</summary>
    private static async Task RecordEventAsync(RunState run, string kind, string? table, string text)
    {
        if (run.Record is not { } record)
        {
            return;
        }

        try
        {
            using var step = new CancellationTokenSource(CleanupTimeout);
            await record.RecordEventAsync(kind, table, text, step.Token);
        }
        catch (Exception ex)
        {
            // 기록 호출만 감싼다(권한·디스크 등 어떤 예외든): 적재·마무리를 끊지 않는다.
            run.Log("실행 기록에 남기지 못했습니다: " + SafeError(ex.Message), CopyLogKind.Warning, table);
        }
    }

    /// <summary>테이블 하나의 두 쪽 감시와, 돌아오지 않는 명령 신호.</summary>
    private sealed class TableWatch : IDisposable
    {
        private readonly TaskCompletionSource _stuck = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _sourceReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private SideWatch? _stuckSide;

        /// <param name="step">대상 쪽 명령의 종류(적재 밖의 대상 명령 하나를 감시할 때 정리·커밋). 원본 쪽은 언제나 적재 읽기다.</param>
        public TableWatch(TimeSpan? limit, CancellationToken run, CopyWaitStep step = CopyWaitStep.Load)
        {
            Run = run;
            Limit = limit;
            Source = new SideWatch(CopyWaitSide.Source, CopyWaitStep.Load, run);
            Target = new SideWatch(CopyWaitSide.Target, step, run);
            Sides = [Source, Target];
        }

        /// <summary>원본 읽기가 끝나 원본 커서를 닫았으면 끝나는 작업(원본 세션의 명령 관문이 풀렸다).</summary>
        public Task SourceReleased => _sourceReleased.Task;

        public void ReleaseSource() => _sourceReleased.TrySetResult();

        /// <summary>실행의 중지 토큰.</summary>
        public CancellationToken Run { get; }

        /// <summary>명령 하나의 대기 한도. null = 없음.</summary>
        public TimeSpan? Limit { get; }

        public SideWatch Source { get; }

        public SideWatch Target { get; }

        public IReadOnlyList<SideWatch> Sides { get; }

        /// <summary>취소한 명령이 돌아오지 않으면 끝나는 작업.</summary>
        public Task Stuck => _stuck.Task;

        public SideWatch? StuckSide => Volatile.Read(ref _stuckSide);

        /// <summary>대기 한도로 취소한 쪽(대상 먼저). 없으면 null.</summary>
        public SideWatch? LimitSide => Target.LimitHit ? Target : Source.LimitHit ? Source : null;

        public void SignalStuck(SideWatch side)
        {
            Interlocked.CompareExchange(ref _stuckSide, side, null);
            _stuck.TrySetResult();
        }

        public void CancelAll()
        {
            Source.Cancel();
            Target.Cancel();
        }

        public void Dispose()
        {
            Source.Dispose();
            Target.Dispose();
        }
    }

    /// <summary>
    /// 한 쪽(원본 읽기·대상 쓰기)의 감시: 지금 응답을 기다리는 명령이 언제부터인지, 그 쪽 명령의 취소 토큰(실행 중지와 이어짐 + 대기 한도·읽기 멈춤).
    /// 시각은 그 쪽 흐름이 쓰고 감시가 읽는다(Volatile). 감시만 쓰는 칸(<see cref="ShownMinute"/>·<see cref="CancelledAt"/>)은 감시 흐름 하나가 쓴다.
    /// </summary>
    private sealed class SideWatch : IDisposable
    {
        private readonly CancellationTokenSource _cts;
        private long _since; // Stopwatch 시각. 0 = 쉬는 중(명령을 기다리지 않음)
        private int _batch;
        private volatile bool _limitHit;
        private volatile bool _stopRequested;
        private string? _cause;

        public SideWatch(CopyWaitSide side, CopyWaitStep step, CancellationToken run)
        {
            Side = side;
            Step = step;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(run);
            Token = _cts.Token;
        }

        public CopyWaitSide Side { get; }

        /// <summary>기다리는 명령의 종류(적재·대상 정리·테이블 커밋).</summary>
        public CopyWaitStep Step { get; }

        /// <summary>작업 로그·진행 줄의 단계: 대상 정리면 「대상 정리」, 아니면 「적재」(테이블 커밋도 적재의 끝이다).</summary>
        public string Phase => Step == CopyWaitStep.Delete ? PhaseDelete : PhaseLoad;

        /// <summary>이 쪽 명령에 넘기는 토큰.</summary>
        public CancellationToken Token { get; }

        /// <summary>쓰는 배치 번호(대상만).</summary>
        public int Batch => Volatile.Read(ref _batch);

        /// <summary>대기 한도로 이 쪽 명령을 취소했다.</summary>
        public bool LimitHit
        {
            get => _limitHit;
            set => _limitHit = value;
        }

        /// <summary>쓰기가 멈춰 읽기를 멈추라고 취소했다.</summary>
        public bool StopRequested => _stopRequested;

        /// <summary>감시만 쓴다: 지금 보이는 멈춤 표시의 분(0 = 표시 없음).</summary>
        public int ShownMinute { get; set; }

        /// <summary>감시만 쓴다: 취소를 처음 본 시각(Stopwatch).</summary>
        public long? CancelledAt { get; set; }

        /// <summary>대기 원인(WH1, 대상만). 감시가 읽어 둔다. 대기가 끝나면 지운다.</summary>
        public string? Cause
        {
            get => Volatile.Read(ref _cause);
            set => Volatile.Write(ref _cause, value);
        }

        /// <summary>감시만 쓴다: 지금 보이는 대기 원인.</summary>
        public string? ShownCause { get; set; }

        /// <summary>감시만 쓴다: 이번 대기에 감시 세션을 썼다(대기가 끝나면 닫게 한다).</summary>
        public bool Probed { get; set; }

        /// <summary>감시만 쓴다: 읽고 있는 대기 원인(한 번에 하나).</summary>
        public Task? Probing { get; set; }

        /// <summary>지금 대기의 시작 시각(Stopwatch, 0 = 쉬는 중). 대기 원인을 읽는 사이 같은 대기인지 가린다(WH1).</summary>
        public long WaitStamp => Volatile.Read(ref _since);

        /// <summary>지금 명령을 기다린 시간. 쉬는 중이면 null.</summary>
        public TimeSpan? Waiting
        {
            get
            {
                var since = Volatile.Read(ref _since);
                return since == 0 ? null : Stopwatch.GetElapsedTime(since);
            }
        }

        /// <summary>배치 <paramref name="batch"/> 를 보내기 시작한다.</summary>
        public void Begin(int batch)
        {
            Volatile.Write(ref _batch, batch);
            Busy();
        }

        /// <summary>명령을 기다리기 시작한다.</summary>
        public void Busy() => Volatile.Write(ref _since, Stopwatch.GetTimestamp());

        /// <summary>응답이 왔다(행 하나·명령 하나): 기다린 시간을 새로 잰다.</summary>
        public void Touch() => Busy();

        /// <summary>명령을 기다리지 않는다(버퍼가 차 쓰기를 기다림·일시 정지·끝남).</summary>
        public void Idle() => Volatile.Write(ref _since, 0);

        /// <summary>쓰기가 멈췄으니 읽기를 멈춘다(이 쪽 명령 취소).</summary>
        public void StopReading()
        {
            _stopRequested = true;
            Cancel();
        }

        /// <summary>
        /// 이 쪽 명령을 취소한다. 드라이버의 취소(브레이크)가 붙잡혀도 감시·적재 흐름이 서지 않게 스레드 풀에서 보낸다.
        /// </summary>
        public void Cancel() => _ = Task.Run(() =>
        {
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 표가 이미 끝났다.
            }
            catch (AggregateException)
            {
                // 취소 처리기(드라이버 취소)의 실패: 명령이 돌아오지 않으면 감시가 세션을 버린다.
            }
        });

        public CopyWait Wait(TimeSpan waited) =>
            new(Side, Side == CopyWaitSide.Target && Step == CopyWaitStep.Load ? Batch : null, waited) { Step = Step, Cause = Cause };

        /// <summary>단계 글: 「원본 읽는 중」·「배치 n 쓰는 중」·「대상 정리(DELETE) 중」·「테이블 커밋 중」.</summary>
        public string Describe() => Step switch
        {
            CopyWaitStep.Delete => "대상 정리(DELETE) 중",
            CopyWaitStep.Commit => "테이블 커밋 중",
            _ => Side == CopyWaitSide.Source ? "원본 읽는 중" : $"배치 {Batch.ToString(CultureInfo.InvariantCulture)} 쓰는 중",
        };

        public void Dispose() => _cts.Dispose();
    }
}

/// <summary>
/// 멈춤 감시 시각(결정 70·73). <paramref name="StallAfter"/> = 멈춤으로 보일 때까지(10초), <paramref name="Tick"/> = 감시 간격,
/// <paramref name="CancelGrace"/> = 취소한 명령이 돌아오기를 기다리는 시간(넘으면 그 세션을 버린다), <paramref name="LimitUnit"/> = 대기 한도의 단위(1분).
/// </summary>
internal sealed record CopyWatchTiming(TimeSpan StallAfter, TimeSpan Tick, TimeSpan CancelGrace, TimeSpan LimitUnit)
{
    /// <summary>대기 원인을 읽기 시작하는 대기(WH1, 기본 <see cref="CopyWaitProbe.Threshold"/> 30초). 시험이 줄인다.</summary>
    public TimeSpan ProbeAfter { get; init; } = CopyWaitProbe.Threshold;

    public static readonly CopyWatchTiming Default = new(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1));
}
