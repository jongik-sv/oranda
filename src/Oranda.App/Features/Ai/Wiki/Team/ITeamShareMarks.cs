using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>
/// 개인 위키 쿼리에 팀 올림·반영 표시를 남기는 곳(<see cref="TeamShareService"/> 가 쓴다). 개인 위키 파일을 바꾸므로
/// 구현은 등록 서비스(<c>WikiRegisterService</c>)의 업무 잠금 안에서 바꾸고 로컬 커밋한다.
/// </summary>
public interface ITeamShareMarks
{
    /// <summary>쿼리들을 <c>status: shared</c> + <c>team: &lt;팀 저장소 경로&gt;</c> 로 바꾸고 기록한다.</summary>
    Task<GitOutcome> MarkSharedAsync(SqlWikiArea area, IReadOnlyList<(string RelativePath, string TeamPath)> items, string author, CancellationToken ct);

    /// <summary>쿼리들을 <c>status: merged</c> 로 바꾸고 기록한다.</summary>
    Task<GitOutcome> MarkMergedAsync(SqlWikiArea area, IReadOnlyList<string> relativePaths, string author, CancellationToken ct);
}
