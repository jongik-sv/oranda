using Oranda.App.Features.Localization;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>「팀에 올리기」 창 글(한국어 원문 + literals-en.json 영어, <see cref="WikiText.L"/>·<see cref="WikiText.F"/> 로 보인다).</summary>
public static class TeamShareWindowText
{
    public const string NoTeamWiki = "팀 위키가 없습니다. 위키 칩의 「위키 붙이기…」로 팀 위키를 붙이세요";
    public const string NotRepository = "팀 위키 폴더가 git 저장소가 아니거나 origin 원격이 없습니다: {0}";
    public const string InspectFailed = "팀 위키를 살피지 못했습니다: {0}";
    public const string MainWikiName = "업무 설정의 팀 위키";
    public const string TagActive = "지금 접속의 주 위키";
    public const string Inspecting = "팀 위키 살피는 중…";
    public const string Preparing = "올릴 준비 중…";
    public const string Fetching = "팀 위키 받는 중…";
    public const string Remote = "{0} · 기본 브랜치 {1}";
    public const string KindGraphify = "graphify 위키";
    public const string KindKarpathy = "karpathy 위키";
    public const string KindFromFile = "oranda-wiki.json 에 적힌 종류";
    public const string KindDetectedGraphify = "자동 판별 (graphify-out/ 있음)";
    public const string KindDetectedKarpathy = "자동 판별 (graphify-out/ 없음)";
    public const string MethodAi = "AI 로 맞추기";
    public const string MethodRegisterNote = "{0}으로 팀 형식에 맞춤";
    public const string MethodAiNote = "AI 가 팀 쿼리 문서 형식에 맞춤";
    public const string MethodCopyNote = "파일을 그대로 넣음";
    public const string QueriesHeader = "올릴 쿼리 {0}개";
    public const string ChangesHeader = "바뀐 파일 {0}개";
    public const string StepCommit = "쿼리 {0}개 넣고 커밋 → 브랜치 푸시 (강제 푸시 안 함)";
    public const string StepMergeGraphify = "바뀐 파일 미리 보기 → 확인하면 푸시 → GitLab 머지 요청 화면 열기 (본문에 「머지 뒤 graphify 재빌드」 자동 기재) → 「올림」";
    public const string StepMergeKarpathy = "바뀐 파일 미리 보기 → 확인하면 푸시 → GitLab 머지 요청 화면 열기 (본문에 「머지 뒤 위키 넣기(ingest)」 자동 기재) → 「올림」";
    public const string NoUrl = "브랜치를 올렸습니다: {0}. 팀 위키 저장소에서 머지 요청을 만드세요";
    public const string UrlNotOpened = "브랜치를 올렸으나 머지 요청 화면을 열지 못했습니다. 아래 주소를 복사해 브라우저에서 여세요:\n{0}";
    public const string AlreadyOpen = "팀에 올리기 창이 이미 열려 있습니다. 끝내거나 닫은 뒤 다시 고르세요";
}

/// <summary>
/// 짧은 화면 글. 보이는 한국어는 시안 그대로 두고, 영어 표(literals-en.json)의 열쇠는 이 창에만 쓰는 구체적인 한국어로 둔다:
/// 「원격」·「경고」 같은 짧은 열쇠를 표에 넣으면 다른 화면의 같은 글까지 바뀐다(예: 「지우기」 = Clear).
/// 창의 axaml 은 <c>{x:Static}</c> 으로 묶는다(창을 만들 때의 언어).
/// </summary>
public static class TeamShareLabels
{
    /// <summary>영어 표 열쇠(시험이 모두 표에 있는지 본다).</summary>
    internal static readonly string[] Keys =
    [
        TeamWikiKey, RemoteKey, KindKey, BranchKey, StepsKey, TagMainKey, ConvertingKey, PushingKey,
        MethodRegisterKey, MethodCopyKey, BadgeOkKey, BadgeWarnKey, BadgeErrorKey,
    ];

    private const string TeamWikiKey = "팀에 올리기 · 팀 위키";
    private const string RemoteKey = "팀에 올리기 · 원격";
    private const string KindKey = "팀에 올리기 · 종류 · 맞춤";
    private const string BranchKey = "팀에 올리기 · 새 브랜치";
    private const string StepsKey = "팀에 올리기 · 하는 일";
    private const string TagMainKey = "팀에 올리기 · 업무 설정";
    private const string ConvertingKey = "팀에 올리기 · 변환 중…";
    private const string PushingKey = "팀에 올리기 · 올리는 중…";
    private const string MethodRegisterKey = "팀에 올리기 · 등록 명령";
    private const string MethodCopyKey = "팀에 올리기 · 그대로 복사";
    private const string BadgeOkKey = "팀 위키 검사 · 통과";
    private const string BadgeWarnKey = "팀 위키 검사 · 경고";
    private const string BadgeErrorKey = "팀 위키 검사 · 오류";

    public static string TeamWiki => Pick("팀 위키", TeamWikiKey);

    public static string Remote => Pick("원격", RemoteKey);

    public static string Kind => Pick("종류 · 맞춤", KindKey);

    public static string Branch => Pick("새 브랜치", BranchKey);

    public static string Steps => Pick("하는 일", StepsKey);

    public static string TagMain => Pick("업무 설정", TagMainKey);

    public static string Converting => Pick("변환 중…", ConvertingKey);

    public static string Pushing => Pick("올리는 중…", PushingKey);

    public static string MethodRegister => Pick("등록 명령", MethodRegisterKey);

    public static string MethodCopy => Pick("그대로 복사", MethodCopyKey);

    public static string BadgeOk => Pick("통과", BadgeOkKey);

    public static string BadgeWarn => Pick("경고", BadgeWarnKey);

    public static string BadgeError => Pick("오류", BadgeErrorKey);

    /// <summary>영어 화면이면 <paramref name="key"/> 의 영어, 아니면 <paramref name="korean"/>.</summary>
    private static string Pick(string korean, string key) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(key, out var english) ? english : korean;
}
