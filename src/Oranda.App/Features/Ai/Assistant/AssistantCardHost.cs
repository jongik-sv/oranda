using System.Collections.Concurrent;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Ai.Assistant;

/// <summary>
/// 앱 도구 처리자가 만든 카드를 그 실행의 대화로 보내는 자리(설계 2026-12-16 ai-menu-help §3.3). 대화가 실행을 시작할 때 <see cref="Attach"/> 로 붙고,
/// 처리자는 <c>AgentSession.RunId</c> 로 <see cref="TryAdd"/> 를 부른다. 처리자와 대화가 같은 자리를 보도록 하나만 둔다.
/// 어느 스레드에서 불러도 되지만 UI 스레드로 옮기지는 않는다 — <c>add</c> 는 <see cref="TryAdd"/> 를 부른 스레드에서 돈다(옮기는 것은 부르는 쪽 몫).
/// </summary>
[OrandaService(typeof(AssistantCardHost))]
public sealed class AssistantCardHost
{
    private readonly ConcurrentDictionary<string, Attachment> _byRun = new(StringComparer.Ordinal);

    /// <summary>
    /// 이 실행의 대화를 붙인다. 같은 실행에 다시 붙이면 새 것이 앞 것을 대신하고, 앞 것을 Dispose 해도 새 것은 남는다.
    /// Dispose 뒤에는 새 카드를 받지 않는다(그 순간 이미 넣고 있던 카드 한 장은 들어올 수 있다).
    /// </summary>
    /// <param name="runId">실행 id(<c>AgentRunScope.RunId</c>). 글자 그대로 맞춘다.</param>
    /// <param name="add">카드를 대화에 넣는 동작.</param>
    public IDisposable Attach(string runId, Action<object> add)
    {
        ArgumentException.ThrowIfNullOrEmpty(runId);
        ArgumentNullException.ThrowIfNull(add);
        var attachment = new Attachment(this, runId, add);
        _byRun[runId] = attachment;
        return attachment;
    }

    /// <summary>카드를 그 실행의 대화에 넣는다. 붙은 대화가 없으면 거짓이다(대화가 닫혔거나 실행이 끝났다). <c>add</c> 의 예외는 그대로 낸다.</summary>
    public bool TryAdd(string runId, object card)
    {
        ArgumentNullException.ThrowIfNull(runId);
        ArgumentNullException.ThrowIfNull(card);
        if (!_byRun.TryGetValue(runId, out var attachment))
        {
            return false;
        }

        attachment.Add(card);
        return true;
    }

    /// <summary>붙인 것 하나. 값이 아니라 이 객체 자신으로 견주므로 남의 것을 떼지 않는다.</summary>
    private sealed class Attachment(AssistantCardHost host, string runId, Action<object> add) : IDisposable
    {
        public void Add(object card) => add(card);

        public void Dispose() => host._byRun.TryRemove(KeyValuePair.Create(runId, this));
    }
}
