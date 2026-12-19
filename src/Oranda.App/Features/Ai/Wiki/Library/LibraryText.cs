namespace Oranda.App.Features.Ai.Wiki.Library;

/// <summary>「내 위키 쿼리」 창의 글(한국어 원문, 영어는 <c>literals-en.json</c>). 묶은 글은 번역기가 바꾸지 않으므로 <see cref="WikiText.L"/>·<see cref="WikiText.F"/> 로 만든다.</summary>
internal static class LibraryText
{
    public const string WindowTitle = "내 위키 쿼리";
    public const string WindowTitleArea = "내 위키 쿼리 — 업무: {0} {1}";
    public const string QueriesTab = "쿼리 {0}";
    public const string PagesTab = "위키 페이지 {0} (개념 {1} · 테이블 {2})";
    public const string ShareButton = "팀에 올리기 ({0})";
    public const string All = "전체";
    public const string StatusPending = "검토 대기";
    public const string StatusMerged = "반영됨";
    public const string StatusUnreadable = "읽을 수 없음";
    public const string AreaNotFound = "{0} (찾을 수 없음)";
    public const string AreaMissingNotice = "업무 홈의 SQL 위키를 찾을 수 없습니다: {0}";
    public const string NoAreas = "SQL 위키가 없습니다. 「위키에 등록…」 이나 「업무 추가…」로 만드세요";
    public const string Counts = "쿼리 {0} · 위키 페이지 {1}";
    public const string TablesMore = "{0} 외 {1}";
    public const string KindTable = "테이블";
    public const string UnreadableNote = "형식이 틀려 읽을 수 없는 파일입니다. 폴더를 열어 고치거나 지우세요.";
    public const string NoRelatedPages = "관련 위키 페이지가 아직 없습니다";
    public const string ConfirmDelete = "「{0}」 쿼리를 지울까요? 개인 위키 기록(git)에는 남습니다.";
    public const string Reviewed = "검토 완료: {0}";
    public const string Deleted = "지웠습니다: {0}";
    public const string Moved = "「{0}」 업무로 옮겼습니다: {1}";
    public const string Opened = "편집기에서 열었습니다: {0}";
    public const string OpenFailed = "열지 못했습니다: {0}";
    public const string Refreshed = "다시 읽었습니다";
    public const string MergedChecked = "반영 확인: {0}건을 「반영됨」으로 바꿨습니다";
    public const string CheckingMerged = "팀 위키에 반영됐는지 확인하는 중…";
    public const string PageUnreadable = "페이지를 읽지 못했습니다: {0}";
    public const string Loading = "불러오는 중…";
    public const string LoadFailed = "목록을 읽지 못했습니다: {0}";
    public const string RegenerateSelected = "고른 쿼리 {0}건 다시 생성";
    public const string RegeneratePending = "목록의 검토 대기 {0}건 다시 생성";
    public const string RegenerateShortSkipped = "검토 대기 중 코드 {0}줄 이하인 {1}건은 빼고 다시 생성합니다. 그 쿼리는 하나씩 골라 다시 생성할 수 있습니다.";
    public const string ConfirmRegenerate = "사람이 검토한 쿼리 {0}건이 들어 있습니다. 질문·설명·개념을 AI 가 새로 쓰고 「검토 대기」 로 돌아갑니다. 다시 생성할까요?";
    public const string Regenerating = "다시 생성하는 중… {0}/{1}";
    public const string RegenerateTidying = "다시 생성한 쿼리를 정리하는 중… {0}/{1}";
    public const string RegenerateDone = "다시 생성 {0}건 · 실패 {1}건";
    public const string RegenerateStopped = "멈췄습니다";
}

/// <summary>
/// 「내 위키 쿼리」 창의 짧은 글. 영어 표 열쇠는 앞머리를 붙인 이 창 전용 글이다(「개인」·「올림」 같은 짧은 열쇠는 다른 화면의 같은 글까지 바꾼다).
/// axaml 은 <c>{x:Static}</c> 으로 묶는다(창을 만들 때의 언어).
/// </summary>
public static class LibraryLabels
{
    /// <summary>영어 표 열쇠(시험이 모두 표에 있는지 본다).</summary>
    internal static readonly string[] Keys = [PersonalKey, SharedKey, ConceptKey, QuestionKey, RegisteredKey];

    private const string PersonalKey = "내 위키 쿼리 · 개인";
    private const string SharedKey = "내 위키 쿼리 · 올림";
    private const string ConceptKey = "내 위키 쿼리 · 개념";
    private const string QuestionKey = "내 위키 쿼리 · 질문";
    private const string RegisteredKey = "내 위키 쿼리 · 등록일";

    /// <summary>상태 「개인」.</summary>
    public static string StatusPersonal => WikiText.Pick("개인", PersonalKey);

    /// <summary>상태 「올림」.</summary>
    public static string StatusShared => WikiText.Pick("올림", SharedKey);

    /// <summary>위키 페이지 종류 「개념」.</summary>
    public static string KindConcept => WikiText.Pick("개념", ConceptKey);

    /// <summary>목록 머리 「질문」.</summary>
    public static string Question => WikiText.Pick("질문", QuestionKey);

    /// <summary>목록 머리 「등록일」.</summary>
    public static string Registered => WikiText.Pick("등록일", RegisteredKey);
}
