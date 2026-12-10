using Oranda.App.Features.Ai.Tuning;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>
/// 보내기 전 위키 확인(<see cref="IWikiConsentGate"/>)을 위키 붙이기 흐름(<see cref="WikiAttachFlow.EnsureConsentAsync"/>)에 잇는다.
/// 흐름은 한 인스턴스(싱글턴)를 칩과 함께 쓰므로 여기서 새로 만들지 않고 컨테이너에서 받는다.
/// </summary>
[OrandaService(typeof(IWikiConsentGate))]
public sealed class WikiConsentGate(WikiAttachFlow flow) : IWikiConsentGate
{
    private readonly WikiAttachFlow _flow = flow ?? throw new ArgumentNullException(nameof(flow));

    public Task<bool> EnsureConsentAsync(AiWikiEntry entry, CancellationToken ct) => _flow.EnsureConsentAsync(entry, ct);
}
