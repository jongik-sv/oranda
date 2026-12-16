using Oranda.App.Shell;

namespace Oranda.App.Tests.Shell;

/// <summary>작업이 끝난 뒤에 늦게 도착한 진행 알림이 마지막 상태 글을 덮지 않는다.</summary>
public sealed class ClosableProgressTests
{
    [Fact]
    public void A_report_that_arrives_after_the_dispose_is_dropped()
    {
        var queue = new QueueContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(queue);
        try
        {
            var seen = new List<int>();
            var progress = new ClosableProgress<int>(seen.Add);
            progress.Report(1);
            queue.RunAll();
            progress.Report(2); // 줄에 서 있는 동안 작업이 끝난다
            progress.Dispose();
            queue.RunAll();

            Assert.Equal([1], seen);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public async Task No_report_runs_after_the_dispose_returns_even_on_the_thread_pool()
    {
        for (var round = 0; round < 50; round++)
        {
            var closed = 0;
            var late = 0;
            var progress = new ClosableProgress<int>(_ =>
            {
                if (Volatile.Read(ref closed) == 1)
                {
                    Interlocked.Increment(ref late);
                }
            });
            await Task.Run(() =>
            {
                for (var i = 0; i < 20; i++)
                {
                    progress.Report(i);
                }

                progress.Dispose();
                Volatile.Write(ref closed, 1);
            });
            await Task.Yield();

            Assert.Equal(0, Volatile.Read(ref late));
        }
    }

    private sealed class QueueContext : SynchronizationContext
    {
        private readonly Queue<Action> _work = new();

        public override void Post(SendOrPostCallback d, object? state) => _work.Enqueue(() => d(state));

        public void RunAll()
        {
            while (_work.TryDequeue(out var work))
            {
                work();
            }
        }
    }
}
