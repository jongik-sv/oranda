using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>「팀에 올리기」 창이 보는 팀 올리기 일(<see cref="TeamShareService"/> 를 감싼다). 시험은 가짜로 바꾼다.</summary>
public interface ITeamShareActions
{
    /// <summary>팀 위키 폴더를 살핀다. 저장소가 아니거나 origin 이 없으면 null.</summary>
    Task<TeamShareTarget?> InspectAsync(string teamFolder, CancellationToken ct);

    /// <summary>「AI 로 맞추기」를 쓸 수 없는 까닭. 쓸 수 있으면 null.</summary>
    string? AiBlockedReason(TeamShareTarget target);

    /// <summary>바뀐 파일을 만들고 검사한다. UI 문맥에서 불러야 한다(AI 맞춤 사용 확인 창).</summary>
    Task<TeamSharePlan> PrepareAsync(TeamShareTarget target, SqlWikiArea area, IReadOnlyList<WikiQueryItem> items, string author, string branch, IProgress<TeamShareStage>? progress, CancellationToken ct);

    /// <summary>기록하고 새 브랜치로 push 한다.</summary>
    Task<TeamShareResult> PushAsync(TeamSharePlan plan, SqlWikiArea area, string author, CancellationToken ct);

    /// <summary>준비만 하고 올리지 않을 때 worktree·로컬 브랜치를 지운다.</summary>
    Task CancelAsync(TeamSharePlan plan, CancellationToken ct);
}

/// <summary><see cref="TeamShareService"/> 를 그대로 부른다. PrepareAsync 는 감싸지 않고 넘겨 호출한 UI 문맥을 지킨다.</summary>
internal sealed class TeamShareServiceActions(TeamShareService service) : ITeamShareActions
{
    public Task<TeamShareTarget?> InspectAsync(string teamFolder, CancellationToken ct) => service.InspectAsync(teamFolder, ct);

    public string? AiBlockedReason(TeamShareTarget target) => service.AiBlockedReasonFor(target);

    public Task<TeamSharePlan> PrepareAsync(TeamShareTarget target, SqlWikiArea area, IReadOnlyList<WikiQueryItem> items, string author, string branch, IProgress<TeamShareStage>? progress, CancellationToken ct) =>
        service.PrepareAsync(target, area, items, author, branch, ct, progress);

    public Task<TeamShareResult> PushAsync(TeamSharePlan plan, SqlWikiArea area, string author, CancellationToken ct) => service.PushAsync(plan, area, author, ct);

    public Task CancelAsync(TeamSharePlan plan, CancellationToken ct) => service.CancelAsync(plan, ct);
}
