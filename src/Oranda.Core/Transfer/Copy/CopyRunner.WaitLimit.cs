using System.Globalization;
using Oranda.Core.Execution;

namespace Oranda.Core.Transfer.Copy;

/// <summary>
/// 복사 실행기의 대기 한도(결정 73): 한도를 넘은 명령을 취소하고 표를 되돌리기, 취소해도 돌아오지 않는 명령의 세션 버리기.
/// </summary>
public partial class CopyRunner
{
    // ---- 대기 한도 초과·돌아오지 않는 명령 ----

    /// <summary>
    /// 한 명령이 대기 한도를 넘어 취소했다(결정 73): 「배치마다 커밋」이면 쓰다 만 배치를 배치 세이브포인트로, 아니면 표 세이브포인트로 되돌리고
    /// 표를 실패(사유 = 대기 한도 초과, 단계·배치 번호)로 둔다. 부른 쪽은 다음 테이블로 간다.
    /// </summary>
    private async Task StopAtWaitLimitAsync(RunState run, TableState table, SideWatch side, CancellationToken ct)
    {
        var token = ct.IsCancellationRequested ? CancellationToken.None : ct;
        if (side.Side == CopyWaitSide.Target && run.Job.Options.Commit == CommitMode.PerBatch)
        {
            // 「배치마다 커밋」은 커밋이 표 세이브포인트를 지운다: 쓰다 취소한 배치(한 행씩 넣은 행 포함)는 배치 세이브포인트로만 되돌릴 수 있다.
            var back = await ControlLoggedAsync(run, run.Target, _dialect.RollbackToSavepoint(CopyCommonStatements.BatchSavepoint), token, "대기 한도로 멈춘 배치 되돌리기");
            if (back.Status == ExecutionStatus.Succeeded)
            {
                // 되돌린 배치에서 넣은 실패 행도 뺀다(상한 초과와 같다, AddFailedRowAsync): 남기면 마무리 커밋 때 확정돼 결과·기록에 들어간다(리뷰 PF1-2).
                // 앞 배치의 실패 행은 그 배치 커밋 때 이미 확정됐다. 이 배치의 커밋이 끝난 뒤였다면 목록이 비어 있어 뺄 것이 없다.
                var from = Math.Min(table.PendingAtBatchStart, table.PendingFailed.Count);
                table.PendingFailed.RemoveRange(from, table.PendingFailed.Count - from);
            }
            else
            {
                run.Notices.Add($"{table.Name}: 대기 한도로 멈춘 배치를 되돌리지 못했습니다: " + Describe(back));
            }
        }

        await RollbackTableAsync(run, table, token);
        table.Fail(WaitLimitText(run, side));
    }

    /// <summary>
    /// 중지·대기 한도로 취소한 명령이 <see cref="CopyWatchTiming.CancelGrace"/> 안에 돌아오지 않았다: 그 세션을 더 쓰지 않는다.
    /// Core 실행기는 세션을 새로 열 수 없다(접속 비밀번호는 앱이 가진다). 그래서 실행 전체를 멈추고 안내한다(「같은 시점 기준 읽기」면 어차피 새 세션으로 이어 읽을 수 없다).
    /// 대상 세션이 살아 있으면 이 표의 적재분은 되돌린다. 중지 중이면 중지 예외를 올린다.
    /// </summary>
    /// <param name="sourceHeld">대상이 멈췄는데 원본 읽기도 끝나지 않았다(<see cref="PumpResult.SourceHeld"/>): 원본 세션도 버린다.</param>
    private async Task AbandonStuckAsync(RunState run, TableState table, SideWatch side, CancellationToken ct, bool sourceHeld = false)
    {
        var grace = ((int)WatchTiming.CancelGrace.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        var sideText = side.Side == CopyWaitSide.Source ? "원본" : "대상";
        if (side.Side == CopyWaitSide.Source)
        {
            run.SourceAbandoned = true;
        }
        else
        {
            run.TargetAbandoned = true;
        }

        if (sourceHeld)
        {
            // 멈춘 쓰기가 원본 커서를 쥐고 있다(「읽기·쓰기 번갈아」): 원본 세션에 보내는 마무리(읽기 전용 트랜잭션 닫기)도 차례를 못 받는다.
            run.SourceAbandoned = true;
        }

        var text = $"{table.Name}: {side.Describe()} 명령을 취소했지만 {grace}초 안에 돌아오지 않아 {sideText} 세션을 더 쓰지 않고 실행을 멈춥니다."
                   + (sourceHeld ? " 원본 읽기도 끝나지 않아 원본 세션도 더 쓰지 않습니다." : string.Empty)
                   + " 복사 창을 닫아 세션을 정리한 뒤 다시 실행하세요.";
        run.Abort(text);
        await RecordEventAsync(run, "stuck", table.Name, text);
        if (!run.TargetAbandoned)
        {
            await RollbackTableAsync(run, table, ct);
        }

        ct.ThrowIfCancellationRequested();
        table.Fail(side.LimitHit ? WaitLimitText(run, side) + " 취소한 명령이 돌아오지 않았습니다." : $"{side.Describe()} 명령이 돌아오지 않았습니다.");
    }

    /// <summary>
    /// 「테이블마다 커밋」의 COMMIT 이 대기 한도를 넘어 취소했다(리뷰 PF1-4): 테이블 세이브포인트로 되돌려 본다. 되돌리면 커밋은 되지 않았다(테이블 실패, 적재분 버림).
    /// 되돌리지 못하면 커밋이 이미 됐을 수 있다(커밋이 세이브포인트를 지운다): 실패로 두되 그렇게 적고, 앞 DELETE 도 확정됐을 수 있는 것으로 본다.
    /// </summary>
    private async Task StopCommitAtWaitLimitAsync(RunState run, TableState table, SideWatch side, CancellationToken ct)
    {
        await RollbackTableAsync(run, table, ct.IsCancellationRequested ? CancellationToken.None : ct);
        if (table.WasRolledBack)
        {
            table.Fail(WaitLimitText(run, side));
            return;
        }

        run.DeletesPersisted = true;
        table.Fail(WaitLimitText(run, side, "명령을 취소했지만 이 테이블을 되돌리지 못했습니다. 커밋이 이미 됐을 수 있으니 대상 건수를 확인하세요."));
    }

    private static string WaitLimitText(RunState run, SideWatch side, string? outcome = null) =>
        $"대기 한도 초과({run.Job.Options.WaitLimitMinutes.ToString(CultureInfo.InvariantCulture)}분) · {side.Phase} · {side.Describe()}: "
        + (outcome ?? (side.Step == CopyWaitStep.Delete ? "명령을 취소했습니다. 이 테이블은 지우지 않았으니 적재하지 않습니다." : "명령을 취소하고 이 테이블을 되돌렸습니다."));
}
