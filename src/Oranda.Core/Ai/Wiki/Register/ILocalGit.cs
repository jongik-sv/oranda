namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>git 호출 결과. <see cref="Message"/> 는 실패 때 사용자에게 보일 한 줄(성공이면 빈 문자열일 수 있다).</summary>
public sealed record GitOutcome(bool Ok, string Message);

/// <summary>개인 SQL 위키 폴더의 기록을 남기는 로컬 git(Platform 이 구현, Core 는 프로세스를 띄우지 않는다).</summary>
public interface ILocalGit
{
    /// <summary><c>git init</c> 뒤 첫 기록("init SQL wiki")을 남긴다.</summary>
    Task<GitOutcome> InitAsync(string folder, CancellationToken ct);

    /// <summary>바뀐 것이 있으면 전부 담아 기록한다. 바뀐 것이 없으면 기록하지 않고 성공.</summary>
    Task<GitOutcome> CommitAllAsync(string folder, string message, string author, CancellationToken ct);

    /// <summary>마지막 기록으로 되돌린다(<c>reset --hard HEAD</c> 뒤 <c>clean -fd</c>).</summary>
    Task<GitOutcome> ResetHardAsync(string folder, CancellationToken ct);

    /// <summary>전역 git 설정의 <c>user.name</c>. 없거나 실패하면 null.</summary>
    Task<string?> UserNameAsync(CancellationToken ct);
}
