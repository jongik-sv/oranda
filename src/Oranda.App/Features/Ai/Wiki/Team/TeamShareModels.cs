using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>팀 형식에 맞추는 방법.</summary>
public enum TeamShareMethod
{
    /// <summary>팀 설정(<c>oranda-wiki.json</c>)의 등록 명령으로 바꾼다.</summary>
    RegisterCommand,

    /// <summary>AI 가 팀 쿼리 문서 형식을 찾아 맞춘다.</summary>
    AiAdapt,

    /// <summary>개인 쿼리 파일을 그대로 넣는다.</summary>
    PlainCopy,
}

/// <summary>준비(<see cref="TeamShareService.PrepareAsync"/>)의 진행 단계(창의 상태 글).</summary>
public enum TeamShareStage
{
    /// <summary>팀 위키(origin)를 받는 중.</summary>
    Fetching,

    /// <summary>전용 worktree 에서 팀 형식으로 바꾸는 중.</summary>
    Converting,
}

/// <summary>팀 위키 검사 한 줄.</summary>
/// <param name="Level"><c>ok</c> · <c>warn</c> · <c>error</c>.</param>
/// <param name="Message">사용자에게 보일 글.</param>
/// <param name="Source">해당 개인 쿼리(<c>queries/…</c>). 전체에 걸린 검사면 null.</param>
public sealed record TeamCheck(string Level, string Message, string? Source);

/// <summary>올릴 팀 위키.</summary>
/// <param name="RepoFolder">사용자가 고른 팀 위키 폴더.</param>
/// <param name="Repo">저장소 뿌리·origin·기본 브랜치.</param>
/// <param name="Config">팀 설정(사용자 체크아웃에서 읽음).</param>
/// <param name="Method">맞춤 방법.</param>
/// <param name="BlockedReason">AI 맞춤을 쓸 수 없어 그대로 복사로 정한 까닭(화면 안내). 다른 방법이면 null.</param>
public sealed record TeamShareTarget(string RepoFolder, TeamRepoInfo Repo, TeamWikiConfig Config, TeamShareMethod Method, string? BlockedReason);

/// <summary>준비(변환·검사) 결과. <see cref="CanPush"/> 가 거짓이면 worktree·브랜치는 이미 지웠다.</summary>
/// <param name="Target">올릴 팀 위키.</param>
/// <param name="Branch">새 브랜치(겹치면 <c>-2</c>… 를 붙인 것).</param>
/// <param name="WorktreePath">올리기 전용 worktree. worktree 를 만들기 전에 거부했으면 빈 글.</param>
/// <param name="Changes">바뀐 파일.</param>
/// <param name="Diff">담긴 변경의 diff.</param>
/// <param name="Checks">팀 위키 검사.</param>
/// <param name="Mapping">개인 쿼리 상대 경로 → 팀 저장소 경로.</param>
/// <param name="CanPush">push 해도 된다.</param>
/// <param name="Refusal">거부 까닭.</param>
/// <param name="Questions">올리는 질문들(고른 순서). 기록 글·머지 요청 제목·본문에 쓴다.</param>
/// <param name="ContribFolder">이 계획의 기여 폴더(worktree 의 팀 설정으로 채운 것, <c>/</c> 구분). push 직전 검사에 쓴다.</param>
public sealed record TeamSharePlan(
    TeamShareTarget Target,
    string Branch,
    string WorktreePath,
    IReadOnlyList<TeamChange> Changes,
    string Diff,
    IReadOnlyList<TeamCheck> Checks,
    IReadOnlyList<(string RelativePath, string TeamPath)> Mapping,
    bool CanPush,
    string? Refusal,
    IReadOnlyList<string>? Questions = null,
    string? ContribFolder = null);

/// <summary>push 결과. 성공이면 <see cref="MergeRequestUrl"/> 이 「새 머지 요청」 주소(알 수 없는 원격이면 null).</summary>
/// <param name="Marking">
/// 개인 위키에 올림 표시를 남기는 일(성공한 push 뒤 뒤에서 돈다: 업무 잠금을 쥔 정리가 끝날 때까지 기다릴 수 있다). 표시할 것이 없으면 null.
/// 던지지 않는다. 실패면 <see cref="WikiFileOutcome.Message"/> 가 보일 글(「올렸으나 … 남기지 못했습니다」).
/// </param>
public sealed record TeamShareResult(bool Ok, string Message, string? MergeRequestUrl, Task<WikiFileOutcome>? Marking = null);

/// <summary>「반영 확인」 결과: 「반영됨」 으로 바꾼 쿼리 수와 덧붙일 안내(git 기록을 못 남겼거나 git 을 찾지 못함 등, 없으면 null).</summary>
public sealed record TeamMergeCheck(int Changed, string? Note);
