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

    /// <summary>실행 id → 그 차례의 실행 범위(접속·리터럴 사전). 대화가 카드와 함께 붙인다(<see cref="Run.AssistantRunRegistry"/>).</summary>
    public Run.AssistantRunRegistry Runs { get; } = new();

    /// <summary>
    /// 이 실행의 대화를 붙인다. 같은 실행에 다시 붙이면 새 것이 앞 것을 대신하고, 앞 것을 Dispose 해도 새 것은 남는다.
    /// Dispose 뒤에는 새 카드를 받지 않는다(그 순간 이미 넣고 있던 카드 한 장은 들어올 수 있다).
    /// </summary>
    /// <param name="runId">실행 id(<c>AgentRunScope.RunId</c>). 글자 그대로 맞춘다.</param>
    /// <param name="add">카드를 대화에 넣는 동작.</param>
    /// <param name="accepts">지금 이 카드를 받아도 되는가(대화 창이 다른 대화로 넘어갔으면 거짓). 거짓이면 <see cref="TryAdd"/> 도 거짓이라 처리자가 넣지 못한 것을 안다. null 이면 늘 받는다.</param>
    public IDisposable Attach(string runId, Action<object> add, Func<bool>? accepts = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(runId);
        ArgumentNullException.ThrowIfNull(add);
        var attachment = new Attachment(this, runId, add, accepts);
        _byRun[runId] = attachment;
        return attachment;
    }

    /// <summary>
    /// 카드를 그 실행의 대화에 넣는다. 같은 부탁의 카드(<see cref="IAssistantRequestCard.Request"/>)가 이 실행에서 아직 사람을 기다리면 또 넣지 않고 참이다.
    /// 붙은 대화가 없거나(대화가 닫혔거나 실행이 끝났다) 그 대화가 더는 받지 않으면 거짓이다. <c>add</c> 의 예외는 그대로 낸다.
    /// </summary>
    public bool TryAdd(string runId, object card)
    {
        ArgumentNullException.ThrowIfNull(runId);
        ArgumentNullException.ThrowIfNull(card);
        if (!_byRun.TryGetValue(runId, out var attachment) || !attachment.Accepts)
        {
            return false;
        }

        var asked = card as IAssistantRequestCard;
        if (asked is { Request: not null } && attachment.IsAsking(asked))
        {
            return true;
        }

        attachment.Add(card);
        if (asked is { Request: not null })
        {
            attachment.Asked(asked);
        }

        return true;
    }

    /// <summary>붙인 것 하나. 값이 아니라 이 객체 자신으로 견주므로 남의 것을 떼지 않는다.</summary>
    private sealed class Attachment(AssistantCardHost host, string runId, Action<object> add, Func<bool>? accepts) : IDisposable
    {
        public bool Accepts => accepts?.Invoke() ?? true;

        // 약하게만 쥔다: 닫힌 대화의 카드를 붙잡지 않는다.
        private readonly List<WeakReference<IAssistantRequestCard>> _asked = [];

        public void Add(object card) => add(card);

        public void Asked(IAssistantRequestCard card)
        {
            lock (_asked)
            {
                _asked.Add(new WeakReference<IAssistantRequestCard>(card));
            }
        }

        public bool IsAsking(IAssistantRequestCard card)
        {
            lock (_asked)
            {
                return _asked.Exists(r => r.TryGetTarget(out var c) && c.IsWaiting && Equals(c.Request, card.Request));
            }
        }

        public void Dispose() => host._byRun.TryRemove(KeyValuePair.Create(runId, this));
    }
}

/// <summary>사람에게 묻는 카드. 모델이 같은 호출을 되풀이해도 한 장만 남기려고 무엇을 묻는지 견준다.</summary>
internal interface IAssistantRequestCard
{
    /// <summary>부탁의 내용(값으로 견준다). 견주지 않을 카드면 null.</summary>
    object? Request { get; }

    /// <summary>아직 사람의 답을 기다린다.</summary>
    bool IsWaiting { get; }
}
