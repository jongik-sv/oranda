namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>팀 위키 저장소 확인 결과. <see cref="Root"/> 는 작업 트리 뿌리, <see cref="OriginUrl"/> 은 <c>origin</c> 주소(비밀이 들어 있을 수 있다), <see cref="DefaultBranch"/> 는 원격 기본 브랜치 이름.</summary>
public sealed record TeamRepoInfo(string Root, string OriginUrl, string DefaultBranch);

/// <summary>바뀐 파일 하나. <see cref="Status"/> 는 git 상태 글자(A·M·D), <see cref="Path"/> 는 '/' 로 쓴 저장소 상대 경로.</summary>
public sealed record TeamChange(string Status, string Path);

/// <summary>
/// 팀 위키 저장소의 git 작업(Platform 이 구현). 사용자 체크아웃의 작업 트리·현재 브랜치는 바꾸지 않는다:
/// 올리기는 앱 데이터 폴더의 전용 worktree 와 새 브랜치에서만 한다. 강제 push 는 하지 않는다.
/// </summary>
public interface ITeamGit
{
    /// <summary>폴더가 속한 저장소의 뿌리·origin·기본 브랜치. 저장소가 아니거나 origin 이 없으면 null.</summary>
    Task<TeamRepoInfo?> InspectAsync(string folder, CancellationToken ct);

    /// <summary><c>fetch origin --prune</c>.</summary>
    Task<GitOutcome> FetchAsync(string root, CancellationToken ct);

    /// <summary>로컬 <c>refs/heads/&lt;branch&gt;</c> 또는 <c>refs/remotes/origin/&lt;branch&gt;</c> 가 있다.</summary>
    Task<bool> BranchExistsAsync(string root, string branch, CancellationToken ct);

    /// <summary><c>worktree prune</c> 뒤 <c>worktree add -b</c>.</summary>
    Task<GitOutcome> AddWorktreeAsync(string root, string path, string branch, string startPoint, CancellationToken ct);

    /// <summary>worktree 의 모든 변경을 올려 담고(<c>add -A</c>) 담긴 변경 목록(A·M·D)을 돌려준다. 실패하면 빈 목록.</summary>
    Task<IReadOnlyList<TeamChange>> ChangesAsync(string worktree, CancellationToken ct);

    /// <summary>담긴 변경의 diff(64KB 를 넘으면 자르고 「…(잘림)」).</summary>
    Task<string> DiffAsync(string worktree, CancellationToken ct);

    Task<GitOutcome> CommitAsync(string worktree, string message, string author, CancellationToken ct);

    /// <summary><c>push -u origin &lt;branch&gt;:&lt;branch&gt;</c>(120초). 강제 push 인자는 쓰지 않는다.</summary>
    Task<GitOutcome> PushAsync(string worktree, string branch, CancellationToken ct);

    /// <summary><c>origin/&lt;remoteBranch&gt;</c> 에 그 경로의 파일이 있다.</summary>
    Task<bool> ExistsOnBranchAsync(string root, string remoteBranch, string path, CancellationToken ct);

    /// <summary>worktree 를 지우고 로컬 브랜치도 지운다(원격 브랜치는 남긴다). 이미 없으면 성공.</summary>
    Task<GitOutcome> RemoveWorktreeAsync(string root, string path, string branch, CancellationToken ct);
}
