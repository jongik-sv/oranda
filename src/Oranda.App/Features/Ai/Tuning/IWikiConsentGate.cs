using System.Threading;
using System.Threading.Tasks;
using Oranda.Core.Ai.Wiki;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>
/// 위키로 보내기 전에 받는 확인(설계 2026-12-10-llm-wiki-connection §4 3단계·§8). 위키 실행 경로(<c>AiTuningFlow.Wiki</c>)가 매 실행 전에 부른다.
/// 이미 확인한 지문(<see cref="AiWikiEntry.ConsentHash"/>)이 지금 위키와 같으면 묻지 않고 참, 다르거나 없으면 확인 창을 띄운다.
/// 앱 구현은 위키 붙이기 흐름(<c>WikiAttachFlow.EnsureConsentAsync</c>)이 맡는다. 시험은 가짜로 바꾼다.
/// </summary>
public interface IWikiConsentGate
{
    /// <summary>이 위키로 보내도 되면 true. 사용자가 거절했거나 위키를 쓸 수 없으면 false(보내지 않는다).</summary>
    Task<bool> EnsureConsentAsync(AiWikiEntry entry, CancellationToken ct);
}
