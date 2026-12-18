using System.Diagnostics;
using Oranda.Core.Sessions;

namespace Oranda.Core.Metadata;

/// <summary>
/// 메타데이터 캐시의 뒤 갱신: 오래된 객체 목록을 뒤에서 다시 읽기, 세션이 바쁘면 기다렸다 다시 하기, 세션이 닫히면 깨우기.
/// </summary>
public abstract partial class CachedMetadataProvider
{
    /// <summary>마지막 객체 목록 갱신의 비용(다음 뒤 갱신 간격의 바탕, 세션 잠금을 쥔 시간). 아직 없으면 null(시험·진단용).</summary>
    protected TimeSpan? RefreshCostOf(string dbKey) => _refreshCost.TryGetValue(dbKey, out var cost) ? cost : null;

    /// <summary>시험·진단용: 이 DbKey 의 뒤 갱신(다시 하기 기다림 포함)이 끝나는 작업. 돌고 있지 않으면 끝난 작업.</summary>
    protected Task BackgroundRefreshCompletion(string dbKey)
        => _running.TryGetValue(dbKey, out var running) ? running.Completion : Task.CompletedTask;

    /// <param name="stale">목록이 최대 유효기간을 넘었다: 읽는 데 걸린 시간에 맞춘 긴 간격 대신 기본 간격만 지킨다.</param>
    private void StartBackgroundRefresh(ISession s, bool stale)
    {
        if (_backgroundRefreshInterval == Timeout.InfiniteTimeSpan)
        {
            return;
        }

        var dbKey = s.DbKey;
        if (_running.TryGetValue(dbKey, out var current))
        {
            current.HandOver(s); // 이미 돈다(다시 하기를 기다리는 중 포함): 다음 시도는 지금 물은 세션으로
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var pending = _pending.ContainsKey(dbKey);
        // 전체 목록 읽기가 오래 걸리는 서버(사전 권한 없는 계정의 전체 객체 뷰는 분 단위)는 그만큼 드물게 갱신한다:
        // 읽는 동안 같은 접속의 다른 질의(INVALID 거르기 포함)가 그 뒤에 줄을 선다. 읽는 데 걸린 시간의 30 배 간격, 최소는 기본 간격.
        // 남은 일(바빠 멈춤)·오래된 목록은 기본 간격만 지킨다.
        var interval = !pending && !stale && _refreshCost.TryGetValue(dbKey, out var cost) && cost * 30 > _backgroundRefreshInterval
            ? cost * 30
            : _backgroundRefreshInterval;
        if (_lastRefresh.TryGetValue(dbKey, out var last) && now - last < interval && !pending)
        {
            return;
        }

        var run = new BackgroundRun(dbKey, s);
        if (!_running.TryAdd(dbKey, run))
        {
            if (_running.TryGetValue(dbKey, out var other))
            {
                other.HandOver(s); // 방금 다른 흐름이 시작했다
            }

            return;
        }

        _lastRefresh[dbKey] = now;
        var reason = pending ? "뒤 갱신(남은 일)" : stale ? "뒤 갱신(목록 기준 시각이 유효기간을 넘음)" : "뒤 갱신";
        _ = Task.Run(async () =>
        {
            try
            {
                await RunBackgroundRefreshAsync(run, reason);
            }
            catch (Exception ex)
            {
                // 삼키지 못한 실패(카탈로그 변형 없음 등): 남은 일을 지우고(목록 조회마다 다시 시작하지 않게) 로그로 남긴다. 작업 예외는 여기서 관찰한다.
                _pending.TryRemove(dbKey, out _);
                Trace.TraceError("메타데이터 객체 목록 뒤 갱신이 오류로 끝남 ({0}): {1}: {2}. 남은 일을 지웠다", dbKey, ex.GetType().Name, ex.Message);
            }
            finally
            {
                _running.TryRemove(new KeyValuePair<string, BackgroundRun>(dbKey, run));
                run.Done.TrySetResult();
            }
        });
    }

    /// <summary>세션 <paramref name="sessionId"/> 로 다시 하기를 기다리는 뒤 갱신을 깨운다(세션이 닫혔거나 끊겼다).</summary>
    private void WakeRunsOf(Guid sessionId)
    {
        foreach (var run in _running.Values)
        {
            run.Wake(sessionId);
        }
    }

    /// <summary>
    /// 뒤 갱신 한 번: 질의 시작 잠금은 기다리지 않고(0) 이어 읽기 잠금은 <see cref="BackgroundBusyWait"/> 까지만 기다리며 전체 목록을 받는다(D-041:
    /// 사용자 실행 뒤에 줄을 서지 않는다). 세션 상태가 바쁨이면 시도하지 않는다. 바빠 멈추면 남은 일로 두고 <see cref="BackgroundRetryDelay"/>(두 배씩, 최대 1분) 뒤 다시,
    /// <see cref="BackgroundRetryLimit"/> 번까지. 기다리는 동안 그 세션이 닫히거나 끊기거나 같은 DbKey 의 다른 세션이 넘어오면 바로 깨어난다.
    /// 세션이 닫혔거나 끊겼으면 그만두되 남은 일은 둔다(같은 DbKey 로 다시 접속한 세션의 다음 목록 조회가 바로 다시 시작한다). 삼켜도 되는 실패는 로그만 남긴다.
    /// </summary>
    private async Task RunBackgroundRefreshAsync(BackgroundRun run, string reason)
    {
        var dbKey = run.DbKey;
        var delay = BackgroundRetryDelay;
        for (var attempt = 1; ; attempt++)
        {
            var wake = run.NextWake();
            var s = run.Session;
            if (s.State is SessionState.Closed or SessionState.Broken)
            {
                Trace.TraceInformation("메타데이터 객체 목록 뒤 갱신을 그만둠 ({0}): 세션이 닫혔거나 끊겼다", dbKey);
                return;
            }

            if (s.State != SessionState.Busy)
            {
                try
                {
                    using (SessionWait.BriefWithResume(TimeSpan.Zero, BackgroundBusyWait))
                    {
                        await RefreshObjectListCoreAsync(s, attempt == 1 ? reason : $"{reason}, {attempt}번째", CancellationToken.None, background: true);
                    }

                    _pending.TryRemove(dbKey, out _);
                    return;
                }
                catch (Exception ex) when (IsSessionBusy(ex))
                {
                    // 아래에서 다시 하기
                }
                catch (Exception ex) when (IsIgnorableBackgroundRefreshFailure(ex))
                {
                    // 세션이 닫혔거나 끊겼거나 서버가 거절했다(실패는 갱신 본체가 로그에 남겼다). 다음 조회 때 다시 시도한다.
                    // 세션이 닫혀 끝난 것이면 남은 일은 둔다(다시 접속한 세션이 이어 받는다).
                    if (s.State is not (SessionState.Closed or SessionState.Broken))
                    {
                        _pending.TryRemove(dbKey, out _);
                    }

                    return;
                }
            }

            _pending[dbKey] = 0;
            if (attempt > BackgroundRetryLimit)
            {
                Trace.TraceWarning("메타데이터 객체 목록 뒤 갱신을 남겨 둠 ({0}): 세션이 계속 바빠 {1}번 멈췄다. 다음 목록 조회 때 다시 한다", dbKey, attempt);
                return;
            }

            Trace.TraceInformation("메타데이터 객체 목록 뒤 갱신이 멈춤 ({0}): 세션이 바쁘다. {1}초 뒤 다시 한다({2}번째)", dbKey, Math.Round(delay.TotalSeconds, 1), attempt);
            // 깨우기 신호가 먼저 오면 기다리던 Delay 타이머를 취소해 남기지 않는다(CA2027).
            using (var delayCancel = new CancellationTokenSource())
            {
                var woken = await Task.WhenAny(Task.Delay(delay, delayCancel.Token), wake) == wake;
                await delayCancel.CancelAsync();
                if (woken)
                {
                    Trace.TraceInformation("메타데이터 객체 목록 뒤 갱신 기다림을 끝냄 ({0}): 세션이 닫혔거나 끊겼거나 다른 세션으로 넘어왔다", dbKey);
                }
            }

            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, TimeSpan.FromMinutes(1).Ticks));
        }
    }

    /// <summary>DbKey 하나의 도는 뒤 갱신. 어느 세션으로 할지(<see cref="Session"/>)는 같은 DbKey 의 다른 세션이 목록을 물으면 그쪽으로 넘어간다.</summary>
    private sealed class BackgroundRun(string dbKey, ISession session)
    {
        private readonly Lock _lock = new();
        private ISession _session = session;
        private TaskCompletionSource _wake = NewSignal();

        public string DbKey { get; } = dbKey;

        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Completion => Done.Task;

        public ISession Session
        {
            get
            {
                lock (_lock)
                {
                    return _session;
                }
            }
        }

        /// <summary>이번 시도 뒤 다시 하기 기다림을 끝낼 신호. 지난번 신호가 이미 왔으면 새것으로 바꾼다(이번 시도 중에 온 신호는 이 기다림을 끝낸다).</summary>
        public Task NextWake()
        {
            lock (_lock)
            {
                if (_wake.Task.IsCompleted)
                {
                    _wake = NewSignal();
                }

                return _wake.Task;
            }
        }

        /// <summary>다음 시도는 <paramref name="s"/> 로 한다. 다른 세션이면 기다림을 깨운다.</summary>
        public void HandOver(ISession s)
        {
            TaskCompletionSource wake;
            lock (_lock)
            {
                if (_session.Id == s.Id)
                {
                    return;
                }

                _session = s;
                wake = _wake;
            }

            wake.TrySetResult();
        }

        /// <summary>지금 세션이 <paramref name="sessionId"/> 이면 기다림을 깨운다(닫힘·끊김).</summary>
        public void Wake(Guid sessionId)
        {
            TaskCompletionSource wake;
            lock (_lock)
            {
                if (_session.Id != sessionId)
                {
                    return;
                }

                wake = _wake;
            }

            wake.TrySetResult();
        }

        private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
