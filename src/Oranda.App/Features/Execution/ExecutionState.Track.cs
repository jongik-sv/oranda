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
    /// <summary>세션 하나의 실행 상태.</summary>
    private sealed class Track(ConnectionProfile? profile, bool dedicated)
    {
        public ConnectionProfile? Profile { get; } = profile;

        /// <summary>전용 세션 SQL 탭(D-017)의 세션. 아니면 작업 세션(접속).</summary>
        public bool Dedicated { get; } = dedicated;

        public SessionRunState Run { get; set; } = SessionRunState.Idle;

        public bool TxnPending { get; set; }

        public DateTime StartedUtc { get; set; }

        public TimeSpan Elapsed { get; set; }

        /// <summary>마지막 실행의 요약. 글은 보일 때 지금 언어로 만든다.</summary>
        public RunSummary? LastRun { get; set; }

        public string LastRunText => LastRun is { } run ? DescribeRun(run) : string.Empty;

        public bool Busy => Run is SessionRunState.Running or SessionRunState.Cancelling;

        /// <summary>탭 닫기 확인 중(D-017). 실행 중은 아니지만 새 실행·커밋을 받지 않는다(확인한 뒤 닫힐 세션이다).</summary>
        public bool Closing { get; set; }

        /// <summary>지금 실행을 시작한 작업 공간(<see cref="ActiveWorkspace"/>, TSK-14-03). 모르면 null.</summary>
        public object? Owner { get; set; }

        /// <summary>
        /// 겹쳐 도는 실행 수(TSK-14-08): 같은 세션에서 격자 반영·가져오기·PL/SQL 실행 창 등이 겹치면 하나가 끝나도 남은 실행이 있는 동안 바쁨을 유지한다.
        /// </summary>
        public int Runs { get; set; }
    }

    // ---- 상태 바꾸기 --------------------------------------------------------------------------

    private Track? TrackOf(Guid sessionId) =>
        _tracks.TryGetValue(sessionId, out var t) ? t : _released.Contains(sessionId) ? null : P;

    private void Begin(Track t, object? owner)
    {
        if (t.Runs > 0 && t.Busy)
        {
            // 이미 도는 실행이 있다(겹친 실행): 시작 시각·처음 시작한 쪽은 그대로 두고 수만 센다.
            t.Runs++;
            t.Owner ??= owner;
            RaiseAll();
            return;
        }

        t.Runs = 1;
        t.StartedUtc = DateTime.UtcNow;
        t.Elapsed = TimeSpan.Zero;
        t.Run = SessionRunState.Running;
        t.Owner = owner;
        ClearError();
        StartTimer();
        RaiseAll();
    }

    private void Cancelling(Track t)
    {
        if (t.Run == SessionRunState.Running)
        {
            t.Run = SessionRunState.Cancelling;
            RaiseAll();
        }
    }

    private void End(Track t)
    {
        if (t.Runs > 1 && t.Busy)
        {
            t.Runs--; // 겹친 실행이 남았다: 바쁨 유지
            RaiseAll();
            return;
        }

        t.Runs = 0;
        if (t.Busy)
        {
            // 세션 없이 시작한 실행(지금 접속이 없을 때)은 「세션 없음」 으로 돌아간다.
            t.Run = ReferenceEquals(t, _none) ? SessionRunState.NoSession : SessionRunState.Idle;
        }

        t.Owner = null;

        StopTimerIfIdle();
        RaiseAll();
    }

    private void SetTxn(Track t, bool pending)
    {
        if (t.TxnPending != pending)
        {
            t.TxnPending = pending;
            RaiseAll();
        }
    }

    private void Forget(Guid sessionId)
    {
        _tracks.Remove(sessionId);
        _released.Add(sessionId); // 늦게 끝난 실행의 상태 갱신이 다른 세션으로 넘어가지 않게
        if (_sessionId == sessionId)
        {
            _sessionId = null;
        }

        StopTimerIfIdle();
        RaiseAll();
    }
}
