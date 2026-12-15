namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>git 호출 결과. <see cref="Message"/> 는 실패 때 사용자에게 보일 한 줄(성공이면 빈 문자열일 수 있다).</summary>
public sealed record GitOutcome(bool Ok, string Message);

/// <summary>git 실행기들이 함께 쓰는 고정 글(사용자에게 보일 수 있다. App 이 literals-en.json 으로 옮긴다).</summary>
public static class GitMessages
{
    /// <summary>git 을 띄우지 못했다(설치되지 않았거나 PATH 에 없다).</summary>
    public const string MissingGit = "git 을 찾을 수 없습니다. git 을 설치하면 위키 기록이 남습니다.";
}

/// <summary>
/// 개인 SQL 위키 폴더의 기록을 남기는 로컬 git(Platform 이 구현, Core 는 프로세스를 띄우지 않는다).
/// 모든 호출은 그 폴더 안에서만 저장소를 찾는다(위 폴더의 다른 저장소를 건드리지 않는다). 폴더에 <c>.git</c> 이 없으면 기록·되돌리기는 실행하지 않고 실패.
/// </summary>
public interface ILocalGit
{
    /// <summary>폴더 바로 안에 <c>.git</c>(폴더 또는 워크트리의 파일)이 있다. 위 폴더의 저장소는 세지 않는다.</summary>
    Task<bool> IsRepositoryAsync(string folder);

    /// <summary><c>git init</c> 뒤 첫 기록("init SQL wiki")을 남긴다.</summary>
    Task<GitOutcome> InitAsync(string folder, CancellationToken ct);

    /// <summary>바뀐 것이 있으면 전부 담아 기록한다. 바뀐 것이 없으면 기록하지 않고 성공.</summary>
    Task<GitOutcome> CommitAllAsync(string folder, string message, string author, CancellationToken ct);

    /// <summary>마지막 기록으로 되돌린다(<c>reset --hard HEAD</c> 뒤 <c>clean -fd</c>).</summary>
    Task<GitOutcome> ResetHardAsync(string folder, CancellationToken ct);

    /// <summary>
    /// 폴더 안의 <paramref name="relativePath"/>(예: <c>queries</c>)를 마지막 기록대로 되돌린다(<c>checkout HEAD -- 경로</c> 뒤 <c>clean -fd -- 경로</c>).
    /// 넣기(AI)가 쿼리 파일을 고쳤거나 새로 만들었으면 지운다.
    /// </summary>
    Task<GitOutcome> RestoreAsync(string folder, string relativePath, CancellationToken ct);

    /// <summary>전역 git 설정의 <c>user.name</c>. 없거나 실패하면 null.</summary>
    Task<string?> UserNameAsync(CancellationToken ct);
}
