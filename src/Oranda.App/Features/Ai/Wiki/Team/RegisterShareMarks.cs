using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>
/// 팀 올림·반영 표시를 등록 서비스(<see cref="WikiRegisterService"/>)에 맡긴다: 업무 잠금 안에서 개인 위키 파일을 바꾸고 로컬 커밋한다(정리와 겹치지 않는다).
/// 등록 서비스는 싱글턴이므로 같은 잠금을 쓴다.
/// </summary>
[OrandaService(typeof(ITeamShareMarks))]
public sealed class RegisterShareMarks(WikiRegisterService service) : ITeamShareMarks
{
    /// <summary>조립 시험용.</summary>
    internal WikiRegisterService Service => service;

    public Task<WikiFileOutcome> MarkSharedAsync(SqlWikiArea area, IReadOnlyList<(string RelativePath, string TeamPath)> items, string author, CancellationToken ct) =>
        service.MarkSharedAsync(area, items, author, ct);

    public Task<WikiFileOutcome> MarkMergedAsync(SqlWikiArea area, IReadOnlyList<string> relativePaths, string author, CancellationToken ct) =>
        service.MarkMergedAsync(area, relativePaths, author, ct);
}
