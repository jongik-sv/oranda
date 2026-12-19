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
    // ---- 세션별 ----------------------------------------------------------------------------
    // 모르는 세션 ID(시험의 가짜 세션처럼 SessionOpened 없이 쓰인 세션)는 지금 접속과 같다. 닫은 세션은 무시한다.

    /// <summary>
    /// 전용 세션의 상태를 만든다. 세션을 연 쪽이 돌려받은 세션으로 바로 부른다(<c>SessionOpened</c> 는 UI 스레드로 늦게 올 수 있다).
    /// </summary>
    public void AddDedicated(Guid sessionId, ConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (_tracks.TryAdd(sessionId, new Track(profile, dedicated: true)))
        {
            RaiseShown();
        }
    }

    /// <summary>전용 세션의 상태를 지운다(세션을 닫았다).</summary>
    public void RemoveDedicated(Guid sessionId)
    {
        if (_tracks.TryGetValue(sessionId, out var t) && t.Dedicated)
        {
            Forget(sessionId);
        }
    }

    public bool IsDedicated(Guid sessionId) => _tracks.TryGetValue(sessionId, out var t) && t.Dedicated;

    /// <summary>실행 중·취소 중이거나 닫기 확인 중(<see cref="SetClosing"/>)이면 true. 이미 닫은 세션은 false.</summary>
    public bool IsBusy(Guid sessionId) => TrackOf(sessionId) is { } t && (t.Busy || t.Closing);

    /// <summary>실제로 실행 중·취소 중이면 true(<see cref="IsBusy"/> 와 달리 닫기 확인 중은 넣지 않는다).</summary>
    public bool IsRunning(Guid sessionId) => TrackOf(sessionId) is { Busy: true };

    public bool IsBroken(Guid sessionId) => TrackOf(sessionId) is { Run: SessionRunState.Broken };

    public bool IsTxnPending(Guid sessionId) => TrackOf(sessionId) is { TxnPending: true };

    /// <summary>세션이 자기 상태를 갖는지(모르는 ID 는 지금 접속 상태로 대신하므로, 접속마다 묻는 쪽이 남의 상태를 보지 않게 가린다).</summary>
    public bool IsTracked(Guid sessionId) => _tracks.ContainsKey(sessionId);

    /// <summary>
    /// 전용 세션 탭의 닫기 확인이 도는 동안 그 세션을 「바쁨」으로 둔다: 확인을 마친 뒤 닫히기 전에 새 실행·커밋이 끼어들면
    /// 미커밋 없이 닫힌다고 판단한 세션에 변경이 남는다. 상태 표시줄 글은 바꾸지 않는다. 전용 세션이 아니면 아무것도 안 한다.
    /// </summary>
    public void SetClosing(Guid sessionId, bool closing)
    {
        if (_tracks.TryGetValue(sessionId, out var t) && t.Dedicated && t.Closing != closing)
        {
            t.Closing = closing;
            RaiseShown();
        }
    }

    public void BeginRun(Guid sessionId)
    {
        if (TrackOf(sessionId) is { } t)
        {
            Begin(t, ActiveWorkspace?.Invoke()); // 결과 그리드 등에서 바로 시작하는 실행: 지금 활성 작업 공간이 시작했다
        }
    }

    /// <summary>
    /// 실행을 시작한다. <paramref name="owner"/> = 실행을 시작한 작업 공간(실행한 탭의 작업 공간, TSK-14-03). 세션을 여는 사이 다른 작업 공간으로
    /// 옮겨 가도 시작한 쪽을 기억한다(<see cref="ShownBusyElsewhere"/>). 모르면 null.
    /// </summary>
    public void BeginRun(Guid sessionId, object? owner)
    {
        if (TrackOf(sessionId) is { } t)
        {
            Begin(t, owner);
        }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Action> _backgroundCancels = new();

    /// <summary>
    /// 컨트롤러 밖에서 세션을 「실행 중」으로 잡고 도는 일(계획 다시 실행 등)이 취소 방법을 맡겨 둔다. 실행 취소(<c>oranda.exec.cancel</c>)가 이것도 끊는다.
    /// 반환값을 버리면(Dispose) 맡긴 방법이 빠진다. 컨트롤러가 이 일의 종류를 몰라도 되게 하는 방향이다(Execution → 기능 의존 없음).
    /// </summary>
    public IDisposable RegisterCancel(Guid sessionId, Action cancel)
    {
        ArgumentNullException.ThrowIfNull(cancel);
        _backgroundCancels[sessionId] = cancel;
        return new CancelHandle(this, sessionId, cancel);
    }

    /// <summary>맡겨 둔 취소 방법이 있으면 부른다. 있었으면 true.</summary>
    public bool CancelBackground(Guid sessionId)
    {
        if (!_backgroundCancels.TryGetValue(sessionId, out var cancel))
        {
            return false;
        }

        cancel();
        return true;
    }

    private sealed class CancelHandle(ExecutionState owner, Guid sessionId, Action cancel) : IDisposable
    {
        public void Dispose() => ((ICollection<KeyValuePair<Guid, Action>>)owner._backgroundCancels).Remove(new KeyValuePair<Guid, Action>(sessionId, cancel));
    }

    public void MarkCancelling(Guid sessionId)
    {
        if (TrackOf(sessionId) is { } t)
        {
            Cancelling(t);
        }
    }

    public void EndRun(Guid sessionId)
    {
        if (TrackOf(sessionId) is { } t)
        {
            End(t);
        }
    }

    public void ApplyTransaction(Guid sessionId, bool pending)
    {
        if (TrackOf(sessionId) is { } t)
        {
            SetTxn(t, pending);
        }
    }
}
