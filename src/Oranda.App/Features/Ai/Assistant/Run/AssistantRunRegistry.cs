using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Composition;
using Oranda.Core.Connection;
using Oranda.Core.Storage;

namespace Oranda.App.Features.Ai.Assistant.Run;

/// <summary>일반 대화 한 차례가 실행·결과 도구에 넘기는 값(대화가 차례를 시작할 때 정한다).</summary>
/// <param name="ConnectionId">이 차례의 접속(대화의 접속). 접속 없는 대화면 null.</param>
/// <param name="Literals">대화의 리터럴 사전(가리는 대화만).</param>
/// <param name="MaskLiterals">이 대화가 리터럴을 가려야 한다.</param>
/// <param name="LocalAi">이 차례를 「로컬 AI」 로 보낸다(가리지 않는다, D-045).</param>
public sealed record AssistantRunInfo(Guid? ConnectionId, LiteralVault? Literals, bool MaskLiterals, bool LocalAi);

/// <summary>
/// 실행 id → 일반 대화 한 차례의 실행 범위. 대화가 앱 도구 카드와 함께 붙이고(<see cref="AssistantCardHost.Runs"/>) 차례가 끝나면 뗀다.
/// 실행 세션(<c>AgentSession</c>)은 문장이 없으면 접속 없는 빈 세션이라(도구를 닫은 차례) 대화의 접속을 여기에 따로 둔다.
/// </summary>
public sealed class AssistantRunRegistry
{
    private readonly ConcurrentDictionary<string, Entry> _byRun = new(StringComparer.Ordinal);

    /// <summary>이 실행의 범위를 붙인다. 같은 실행에 다시 붙이면 새 것이 앞 것을 대신한다. Dispose 하면 뗀다(남이 다시 붙인 것은 두고).</summary>
    public IDisposable Attach(string runId, AssistantRunInfo info)
    {
        ArgumentException.ThrowIfNullOrEmpty(runId);
        ArgumentNullException.ThrowIfNull(info);
        var entry = new Entry(this, runId, info);
        _byRun[runId] = entry;
        return entry;
    }

    /// <summary>붙은 범위. 없으면 null.</summary>
    public AssistantRunInfo? Find(string runId) =>
        runId is not null && _byRun.TryGetValue(runId, out var entry) ? entry.Info : null;

    private sealed class Entry(AssistantRunRegistry registry, string runId, AssistantRunInfo info) : IDisposable
    {
        public AssistantRunInfo Info { get; } = info;

        public void Dispose() => registry._byRun.TryRemove(new System.Collections.Generic.KeyValuePair<string, Entry>(runId, this));
    }
}

/// <summary>
/// 게이트가 보는 실행 범위(<see cref="IAssistantRunScopes"/>): 붙은 값의 접속을 접속 저장소의 지금 프로필로 읽어 허가 사본을 만든다.
/// 저장소를 읽지 못하거나 접속이 사라졌으면 접속 없는 범위(실행·결과 도구가 거부된다)로 닫는다.
/// </summary>
[OrandaService(typeof(IAssistantRunScopes))]
internal sealed class AssistantRunScopes(AssistantCardHost cards, IServiceProvider services) : IAssistantRunScopes
{
    private readonly AssistantCardHost _cards = cards ?? throw new ArgumentNullException(nameof(cards));
    private readonly IServiceProvider _services = services ?? throw new ArgumentNullException(nameof(services));

    public async ValueTask<AssistantRunScope?> FindAsync(string runId, CancellationToken ct)
    {
        if (_cards.Runs.Find(runId) is not { } info)
        {
            return null;
        }

        var profile = info.ConnectionId is { } id ? await ProfileAsync(_services, id, ct).ConfigureAwait(false) : null;
        return ScopeOf(runId, info, profile);
    }

    /// <summary>붙은 값과 지금 프로필로 범위를 만든다(시험도 쓴다).</summary>
    internal static AssistantRunScope ScopeOf(string runId, AssistantRunInfo info, ConnectionProfile? profile) =>
        new(AssistantRunPolicy.GrantFor(runId, profile, info.LocalAi), info.MaskLiterals ? info.Literals : null, info.MaskLiterals);

    /// <summary>접속 저장소의 지금 프로필. 저장소가 없거나 읽지 못하면 null(닫힌 쪽).</summary>
    internal static async Task<ConnectionProfile?> ProfileAsync(IServiceProvider services, Guid id, CancellationToken ct)
    {
        if (services.GetService(typeof(IConnectionStore)) is not IConnectionStore store)
        {
            return null;
        }

        try
        {
            return (await store.LoadAsync(ct).ConfigureAwait(false)).Value.Profiles.FirstOrDefault(p => p.Id == id);
        }
#pragma warning disable CA1031 // 저장소를 못 읽으면 접속의 수준·환경을 알 수 없다: 접속 없는 범위로 닫는다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            System.Diagnostics.Trace.TraceWarning("AI 실행 도구: 접속 저장소를 읽지 못했다: {0}", ex.Message);
            return null;
        }
    }
}
