using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Localization;
using Oranda.App.Shell;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Core.Features;
using Oranda.Core.History;
using Oranda.Core.Sessions;
using Oranda.Language.Errors;

namespace Oranda.App.Features.Execution;

public sealed partial class ExecutionState
{
    // ---- 이벤트 ----------------------------------------------------------------------------

    private void OnOpened(SessionOpened e)
    {
        if (e.Purpose != SessionPurpose.Work)
        {
            return; // 모니터·전용 세션은 작업 세션이 아니다(전용 세션은 연 쪽이 AddDedicated 로 등록).
        }

        // 새 접속이 지금 접속이 된다(ConnectionService 와 같다). 접속 콤보로 바꾸면 UsePrimary 가 다시 고른다.
        _tracks[e.SessionId] = new Track(e.Profile, dedicated: false);
        _sessionId = e.SessionId;
        ClearError();
        RaiseAll();
    }

    private void OnClosed(SessionClosed e)
    {
        if (_tracks.ContainsKey(e.SessionId))
        {
            Forget(e.SessionId);
        }
    }

    private void OnBroken(SessionBroken e)
    {
        if (!_tracks.TryGetValue(e.SessionId, out var t))
        {
            return;
        }

        t.TxnPending = e.HadPendingTransaction;
        t.Run = SessionRunState.Broken;
        StopTimerIfIdle();
        RaiseAll();
    }

    private void OnTransaction(TransactionStateChanged e)
    {
        if (_tracks.TryGetValue(e.SessionId, out var t))
        {
            SetTxn(t, e.Pending);
        }
    }

    private void OnExecuted(StatementExecuted e)
    {
        // 상태 표시줄의 「마지막 실행」은 사용자가 편집기에서 보낸 실행만 센다(스키마 브라우저·모니터의 내부 질의 제외).
        if (e.Options.SkipHistory || e.Options.Source is not (HistorySource.Editor or HistorySource.Script or HistorySource.GridEdit))
        {
            return;
        }

        if (_tracks.TryGetValue(e.SessionId, out var t))
        {
            t.LastRun = new RunSummary(e.Result.Status, e.Result.RowsAffected, e.Result.Elapsed, e.Result.Error?.Number, e.Result.Error?.Dbms ?? Dbms.Oracle);
            RaiseAll();
        }
    }

    /// <summary>「마지막 실행」 요약(결과 전체를 붙잡지 않는다): 상태·영향 행 수·소요 시간·오류 번호.</summary>
    public sealed record RunSummary(ExecutionStatus Status, long? RowsAffected, TimeSpan Elapsed, int? ErrorNumber, Dbms ErrorDbms = Dbms.Oracle);

    /// <summary>「마지막 실행」 글: 행 수·소요 시간·오류 번호.</summary>
    public static string DescribeRun(ExecutionResult r) =>
        DescribeRun(new RunSummary(r.Status, r.RowsAffected, r.Elapsed, r.Error?.Number, r.Error?.Dbms ?? Dbms.Oracle));

    private static string DescribeRun(RunSummary r)
    {
        var time = UiText.Format("Execution.status.run.seconds", "{0}초", r.Elapsed.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        return r.Status switch
        {
            ExecutionStatus.Succeeded when r.RowsAffected is { } n =>
                UiText.Format("Execution.status.run.rows", "{0}행 · {1}", n.ToString("N0", CultureInfo.InvariantCulture), time),
            ExecutionStatus.Succeeded => UiText.Format("Execution.status.run.done", "완료 · {0}", time),
            ExecutionStatus.Failed => (r.ErrorNumber is > 0 ? DbErrorCodes.Display(r.ErrorDbms, r.ErrorNumber.Value) : UiText.Get("Execution.status.run.error", "오류")) + " · " + time,
            ExecutionStatus.Cancelled => UiText.Get("Execution.status.run.cancelled", "취소됨"),
            _ => UiText.Get("Execution.status.run.denied", "거부됨"),
        };
    }
}
