using Oranda.Core.Sessions;

namespace Oranda.Core.Tests.Sessions;

// 소유: tb-core C4. 세션·연결 닫기가 호출 스레드를 막지 않고, 제한 시간이 지나면 기다림을 그만두고 경고를 남긴다.

public sealed class TimedCloseTests
{
    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(20); // 멈춤을 잡는 한도. 막힌 Dispose 의 30초보다 짧아야 「기다리지 않았다」 를 안다

    [Fact]
    public async Task RunAsync_does_not_run_dispose_on_calling_thread_and_stops_waiting_at_timeout()
    {
        using var gate = new ManualResetEventSlim(false);
        var callerThread = Environment.CurrentManagedThreadId;
        var disposeThread = -1;
        var finished = false;
        var warnings = new List<string>();

        var run = TimedClose.RunAsync(
            () =>
            {
                disposeThread = Environment.CurrentManagedThreadId;
                gate.Wait(TimeSpan.FromSeconds(30)); // 시험이 풀어 줄 때까지(느린 실행기에서도 저절로 풀리지 않게)
                finished = true;
                return ValueTask.CompletedTask;
            },
            "세션 test", warnings.Add, TimeSpan.FromMilliseconds(100));

        var waited = await run.WaitAsync(Quick); // 막힌 Dispose 와 상관없이 제한 시간에 돌아온다
        Assert.False(waited);
        Assert.False(finished);
        Assert.Single(warnings);
        Assert.Contains("세션 test", warnings[0], StringComparison.Ordinal);

        gate.Set(); // 막힌 Dispose 는 나중에 백그라운드에서 끝난다
        SpinWait.SpinUntil(() => finished, Quick);
        Assert.True(finished);
        Assert.NotEqual(callerThread, disposeThread);
    }

    [Fact]
    public async Task RunAsync_returns_true_without_warning_when_dispose_finishes_in_time()
    {
        var warnings = new List<string>();

        var completed = await TimedClose.RunAsync(() => ValueTask.CompletedTask, "세션 ok", warnings.Add).WaitAsync(Quick);

        Assert.True(completed);
        Assert.Empty(warnings);
    }

    [Fact]
    public async Task RunAsync_rethrows_a_failure_that_happens_within_the_timeout()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TimedClose.RunAsync(() => throw new InvalidOperationException("boom"), "세션 bad"));
    }
}
