using System.Reflection;
using Oranda.App.Features.Ai.Assistant;
using Oranda.Core.Composition;

namespace Oranda.App.Tests.Features.Ai.Assistant;

public class AssistantCardHostTests
{
    [Fact]
    public void Card_goes_to_the_chat_that_owns_the_run()
    {
        var host = new AssistantCardHost();
        List<object> first = [];
        List<object> second = [];
        using var a = host.Attach("run-1", first.Add);
        using var b = host.Attach("run-2", second.Add);
        var card = new object();

        Assert.True(host.TryAdd("run-2", card));

        Assert.Empty(first);
        Assert.Same(card, Assert.Single(second));
    }

    [Fact]
    public void Card_is_refused_when_no_chat_is_attached()
    {
        var host = new AssistantCardHost();
        List<object> cards = [];
        Assert.False(host.TryAdd("run-1", new object()));

        var attachment = host.Attach("run-1", cards.Add);
        Assert.False(host.TryAdd("RUN-1", new object())); // 실행 id 는 글자 그대로 맞춘다
        attachment.Dispose();
        attachment.Dispose(); // 두 번 떼어도 된다

        Assert.False(host.TryAdd("run-1", new object()));
        Assert.Empty(cards);
    }

    [Fact]
    public void Dispose_detaches_only_its_own_attachment()
    {
        var host = new AssistantCardHost();
        List<object> old = [];
        List<object> current = [];
        var replaced = host.Attach("run-1", old.Add);
        using var attachment = host.Attach("run-1", current.Add);

        replaced.Dispose();

        Assert.True(host.TryAdd("run-1", new object()));
        Assert.Empty(old);
        Assert.Single(current);
    }

    [Fact]
    public void Same_callback_attached_twice_is_still_two_attachments()
    {
        var host = new AssistantCardHost();
        List<object> cards = [];
        Action<object> add = cards.Add;
        var replaced = host.Attach("run-1", add);
        using var attachment = host.Attach("run-1", add);

        replaced.Dispose();

        Assert.True(host.TryAdd("run-1", new object()));
        Assert.Single(cards);
    }

    [Fact]
    public void Card_is_refused_while_the_chat_does_not_accept_it()
    {
        var host = new AssistantCardHost();
        List<object> cards = [];
        var sameConversation = true;
        using var attachment = host.Attach("run-1", cards.Add, () => sameConversation);
        Assert.True(host.TryAdd("run-1", new object()));

        sameConversation = false; // 대화 창이 다른 대화로 넘어갔다

        Assert.False(host.TryAdd("run-1", new object())); // 넣지 못했다는 것을 처리자가 안다
        Assert.Single(cards);
    }

    [Fact]
    public void Callback_may_detach_itself()
    {
        var host = new AssistantCardHost();
        IDisposable? attachment = null;
        attachment = host.Attach("run-1", _ => attachment!.Dispose());

        Assert.True(host.TryAdd("run-1", new object()));
        Assert.False(host.TryAdd("run-1", new object()));
    }

    [Fact]
    public void Attach_add_and_detach_are_safe_from_many_threads()
    {
        var host = new AssistantCardHost();
        var received = 0;
        Parallel.For(0, 2_000, i =>
        {
            var run = "run-" + (i % 100) + "-" + i;
            using (host.Attach(run, _ => Interlocked.Increment(ref received)))
            {
                Assert.True(host.TryAdd(run, new object()));
            }

            Assert.False(host.TryAdd(run, new object()));
        });

        Assert.Equal(2_000, received);
    }

    [Fact]
    public void Host_is_registered_as_one_shared_service()
    {
        var service = Assert.Single(typeof(AssistantCardHost).GetCustomAttributes<OrandaServiceAttribute>());
        Assert.Equal(typeof(AssistantCardHost), service.ServiceType);
        Assert.Equal(ServiceLifetimeKind.Singleton, service.Lifetime);
    }
}
