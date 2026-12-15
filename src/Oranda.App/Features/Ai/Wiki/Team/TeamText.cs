namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>팀 올리기 안내 글(한국어 원문 + literals-en.json 영어, <see cref="WikiText.L"/>·<see cref="WikiText.F"/> 로 보인다).</summary>
public static class TeamText
{
    public const string NoItems = "올릴 쿼리가 없습니다";
    public const string Unreadable = "읽을 수 없는 쿼리는 팀에 올릴 수 없습니다: {0}";
    public const string PendingReview = "검토 대기 쿼리는 팀에 올릴 수 없습니다: {0}";
    public const string SourceMissing = "쿼리 파일을 찾을 수 없습니다: {0}";
    public const string BadBranch = "브랜치 이름은 contrib/ 로 시작하고 git 에 쓸 수 있어야 합니다: {0}";
    public const string FetchFailed = "팀 위키를 받지 못했습니다: {0}";
    public const string BranchTaken = "같은 이름의 브랜치가 이미 있습니다: {0}";
    public const string WorktreeFailed = "올리기 작업 폴더를 만들지 못했습니다: {0}";
    public const string PrepareFailed = "올릴 준비를 하지 못했습니다: {0}";
    public const string OutsideContrib = "기여 폴더 밖의 파일이 바뀌었습니다: {0}";
    public const string NoChanges = "올릴 변경이 없습니다";
    public const string HasErrors = "팀 위키 검사에 오류가 있어 올릴 수 없습니다";
    public const string RegisterStartFailed = "등록 명령을 실행하지 못했습니다: {0}";
    public const string RegisterTimedOut = "등록 명령이 시간 제한(120초)을 넘겼습니다";
    public const string RegisterBadOutput = "등록 명령의 답을 읽지 못했습니다: {0}";
    public const string RegisterUsage = "등록 명령 사용 오류: {0}";
    public const string RegisterFailed = "등록 명령이 실패했습니다(종료 코드 {0})";
    public const string RegisterFailedWith = "등록 명령이 실패했습니다: {0}";
    public const string AiFailed = "AI 맞춤에 실패해 그대로 복사했습니다";
    public const string AiConsentRefused = "AI 맞춤 동의를 받지 못해 그대로 복사했습니다";
    public const string AiUnavailable = "AI 를 쓸 수 없어 그대로 복사했습니다";
    public const string NoTeamWikiEntry = "이 팀 위키를 위키 칩에 붙이고 사용 확인을 받으면 AI 가 팀 형식에 맞춥니다";
    public const string NotReady = "올릴 준비가 되지 않았습니다. 먼저 바뀐 파일을 미리 보세요";
    public const string CommitFailed = "올릴 변경을 기록하지 못했습니다: {0}";
    public const string PushFailed = "팀 위키에 올리지 못했습니다: {0}";
    public const string Pushed = "브랜치를 올렸습니다: {0}";
    public const string MarkFailed = "올렸으나 개인 위키에 올림 표시를 남기지 못했습니다: {0}";
    public const string TitleMore = "{0} 외 {1}건";
    public const string FromOranda = "Oranda 에서 올림";
    public const string AfterMergeGraphify = "머지 뒤 graphify 재빌드가 필요합니다";
    public const string AfterMergeKarpathy = "머지 뒤 위키 넣기(ingest)가 필요합니다";
    public const string RegisterOtherMethods = "「AI 로 맞추기」나 「그대로 복사」로 올릴 수 있습니다";
    public const string RegisterMissingFile = "등록 명령 답에 이 쿼리가 없습니다";
    public const string RegisterTargetOutside = "등록 명령이 준 대상 경로가 작업 폴더 밖이거나 비었습니다: {0}";
    public const string RegisterNoCommand = "팀 위키 기본 브랜치의 설정에 등록 명령이 없습니다";
    public const string AiValuesLeft = "값이 남은 쿼리가 있어 AI 맞춤 없이 그대로 복사했습니다";
    public const string NoPreview = "미리 보기를 만들지 못했습니다";
    public const string NothingCommitted = "올릴 변경을 찾지 못했습니다. 다시 미리 보세요";
    public const string ChangedSincePreview = "미리 본 뒤 바뀐 파일이 달라졌습니다. 다시 미리 보세요";

    /// <summary>올릴 쿼리 SQL 에 리터럴 값이 남았다({0} = 곳 수). 막지 않고 알린다.</summary>
    public const string ValuesLeftWarn = "값이 남아 있습니다({0}곳). 팀 위키에 그대로 올라갑니다";

    /// <summary>git 을 띄우지 못했다(설치되지 않았거나 PATH 에 없다).</summary>
    public const string GitMissing = "git 을 찾지 못했습니다. git 을 설치한 뒤 다시 여세요";

    /// <summary>올렸는데 올림 표시가 업무 잠금(정리)을 기다린다.</summary>
    public const string MarkPending = "올렸습니다. 올림 표시는 정리가 끝나면 남깁니다";

    /// <summary>기다리던 올림 표시를 남겼다.</summary>
    public const string MarkDone = "개인 위키에 올림 표시를 남겼습니다";

    /// <summary>git 이 64KB 를 넘는 diff 를 자르며 붙이는 글(Platform <c>TeamGit</c> 과 같은 글).</summary>
    public const string Truncated = "…(잘림)";
}
