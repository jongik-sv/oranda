using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using Avalonia.Threading;
using Oranda.App.Shell.Composition;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Bridge;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Connection;
using Oranda.Core.Storage;

namespace Oranda.App.Tests.Shell.Composition;

/// <summary>컨테이너를 닫을 때 <see cref="IAsyncDisposable"/> 만 구현한 서비스(AI 다리)도 닫는다. 닫기는 풀 스레드에서, 기다림은 제한 시간까지만.</summary>
public sealed class ServiceContainerDisposeTests
{
    [Fact]
    public Task The_bridge_does_not_accept_connections_after_the_container_is_disposed() => HeadlessHost.Run(() =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "oranda-dispose-" + Guid.NewGuid().ToString("N"));
        string name;
        var endpointFile = AppDataLocation.EndpointFile(dir, Environment.ProcessId);
        using (var harness = new ShellHarness(dir))
        {
            name = harness.Get<IAgentBridgeHost>().Start();
            Assert.True(OperatingSystem.IsWindows() || File.Exists(name), name); // Windows 는 파일이 아닌 named pipe
            Assert.True(CanConnect(name), name);
            harness.Get<AgentGrantStore>().Create(new AgentGrantRequest(
                [new AgentGrantTarget(new ConnectionProfile("dev-erp", "scott", "h/s", Id: Guid.NewGuid(), AiAccess: AiAccessLevel.QueryRows), AiAccessLevel.QueryRows)],
                AgentGrantPolicy.DefaultLifetime,
                Label: "dispose"));
            Assert.True(File.Exists(endpointFile), endpointFile); // 허가가 있으면 연결 파일이 생긴다
            harness.Services.AsyncDisposeTimeout = TimeSpan.FromSeconds(60); // 부하로 풀 스레드가 늦어도 닫기가 끝나길 기다린다(제한 시간은 다른 시험이 본다)
        }

        Assert.False(CanConnect(name));
        Assert.False(File.Exists(name), name);
        Assert.False(File.Exists(endpointFile), endpointFile);
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
        }
    });

    /// <summary>다리에 붙어 본다: Windows 는 named pipe, 그 밖은 Unix 소켓.</summary>
    private static bool CanConnect(string name)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut);
                pipe.Connect(500);
                return true;
            }

            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(name));
            return true;
        }
        catch (Exception e) when (e is SocketException or TimeoutException or IOException)
        {
            return false;
        }
    }

    [Fact]
    public Task A_service_that_waits_for_the_ui_thread_does_not_hang_the_dispose() => HeadlessHost.Run(() =>
    {
        var container = new ServiceContainer { AsyncDisposeTimeout = TimeSpan.FromMilliseconds(300) };
        container.Create(typeof(WaitsForUi));

        var clock = Stopwatch.StartNew();
        container.Dispose(); // UI 스레드에서 닫는다: 서비스가 UI 스레드를 기다려도 제한 시간 뒤 계속한다

        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
        Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public void An_exception_in_one_async_service_does_not_keep_another_open()
    {
        var container = new ServiceContainer();
        container.Create(typeof(ClosesFirst));
        container.Create(typeof(Throws));
        container.Create(typeof(ClosesLast));

        container.Dispose(); // 가운데 서비스가 던져도 앞뒤 서비스는 닫힌다

        Assert.True(ClosesFirst.Closed);
        Assert.True(ClosesLast.Closed);
    }

    [Fact]
    public void A_throwing_idisposable_does_not_stop_the_others_or_the_dispose()
    {
        Both.Log.Clear();
        var container = new ServiceContainer();
        container.Create(typeof(SyncA));
        container.Create(typeof(ThrowingSync));
        container.Create(typeof(SyncB));

        container.Dispose();

        Assert.Equal(["B", "A"], Both.Log);
    }

    [Fact]
    public void A_close_that_does_not_finish_is_traced_with_the_type_name()
    {
        using var text = new StringWriter();
        using var listener = new TextWriterTraceListener(text);
        Trace.Listeners.Add(listener);
        try
        {
            var container = new ServiceContainer { AsyncDisposeTimeout = TimeSpan.FromMilliseconds(100) };
            container.Create(typeof(NeverFinishes));

            container.Dispose();
            listener.Flush();
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }

        Assert.Contains(nameof(NeverFinishes), text.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Two_slow_services_share_one_limit()
    {
        var container = new ServiceContainer { AsyncDisposeTimeout = TimeSpan.FromMilliseconds(500) };
        container.Create(typeof(NeverFinishes));
        container.Create(typeof(SlowQuiet)); // SlowAsync 는 공용 기록에 적는다: 제한 시간 뒤 늦게 끝나면 다음 시험의 기록에 끼었다(CI 2026-12-18)
        container.Create(typeof(NeverFinishes2));

        var clock = Stopwatch.StartNew();
        container.Dispose();

        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(1.5)); // 서비스마다 0.5초씩 기다리지 않는다
    }

    private sealed class NeverFinishes : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => new(Task.Delay(TimeSpan.FromSeconds(8)));
    }

    private sealed class NeverFinishes2 : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => new(Task.Delay(TimeSpan.FromSeconds(8)));
    }

    private sealed class ThrowingSync : IDisposable
    {
        public void Dispose() => throw new InvalidOperationException("close failed (test)");
    }

    [Fact]
    public void Sync_services_close_in_reverse_order_and_a_service_with_both_interfaces_closes_once_through_idisposable()
    {
        Both.Log.Clear();
        var container = new ServiceContainer();
        container.Create(typeof(SyncA));
        container.Create(typeof(Both));
        container.Create(typeof(SyncB));

        container.Dispose();
        container.Dispose(); // 두 번째는 아무 일도 하지 않는다

        Assert.Equal(["B", "Both.Dispose", "A"], Both.Log);
    }

    [Fact]
    public void A_service_created_earlier_is_closed_after_an_async_service_created_later_has_finished()
    {
        Both.Log.Clear();
        var container = new ServiceContainer();
        container.Create(typeof(SyncA));
        container.Create(typeof(SlowAsync));

        container.Dispose();

        Assert.Equal(["slow done", "A"], Both.Log);
    }

    private sealed class SlowAsync : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Task.Delay(200).ConfigureAwait(false);
            lock (Both.Log)
            {
                Both.Log.Add("slow done");
            }
        }
    }

    private sealed class SlowQuiet : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => new(Task.Delay(200));
    }

    private sealed class WaitsForUi : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await Dispatcher.UIThread.InvokeAsync(() => { });
    }

    private sealed class ClosesFirst : IAsyncDisposable
    {
        public static volatile bool Closed;

        public ValueTask DisposeAsync()
        {
            Closed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Throws : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => throw new InvalidOperationException("close failed (test)");
    }

    private sealed class ClosesLast : IAsyncDisposable
    {
        public static volatile bool Closed;

        public ValueTask DisposeAsync()
        {
            Closed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SyncA : IDisposable
    {
        public void Dispose() => Both.Log.Add("A");
    }

    private sealed class SyncB : IDisposable
    {
        public void Dispose() => Both.Log.Add("B");
    }

    private sealed class Both : IDisposable, IAsyncDisposable
    {
        public static readonly List<string> Log = [];

        public void Dispose() => Log.Add("Both.Dispose");

        public ValueTask DisposeAsync()
        {
            Log.Add("Both.DisposeAsync");
            return ValueTask.CompletedTask;
        }
    }
}
