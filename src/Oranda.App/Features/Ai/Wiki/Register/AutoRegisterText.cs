namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>자동 등록 안내 글(한국어 원문 + literals-en.json 영어).</summary>
internal static class AutoRegisterText
{
    public const string SkipExisting = "이미 있음";
    public const string SkipReviewed = "이미 있음 · 검토함";
    public const string SkipGone = "원본에서 없어짐 · 위키에는 남아 있음";
    public const string PlanChanged = "바뀜";
    public const string PlanRegenerate = "다시 생성";
    public const string Updated = "바뀐 내용으로 고침";
    public const string Regenerated = "다시 생성함";
    public const string SkipNotQuery = "쿼리 아님";
    public const string SkipShort = "{0}줄 이하 · 분석 안 함";
    public const string OtherConnectionTabs = "다른 접속의 탭 {0}개는 뺐습니다";
    public const string Placeholder = "검토 필요: {0}";
    public const string Saved = "저장함";
    public const string ReadFailed = "파일을 읽지 못했습니다: {0}";
    public const string Summary = "저장 {0}건 · 건너뜀 {1}건 · 실패 {2}건";
    public const string SummaryKinds = "저장한 것 가운데 바뀐 쿼리 {0}건 · 다시 생성 {1}건";
    public const string GoneNote = "원본에서 없어진 쿼리 {0}건은 위키에 남아 있습니다. 필요 없으면 「내 위키 쿼리」 에서 지우세요";
    public const string PickTitle = "자동 등록할 SQL 파일";
    public const string SqlFiles = "SQL 파일";
    public const string PickFolderTitle = "자동 등록할 SQL 폴더";
    public const string Reading = "파일을 읽는 중…";
    public const string FolderRead = "파일 {0}개에서 쿼리 {1}개를 찾았습니다";
    public const string FolderEmpty = "이 폴더에서 새로 읽을 SQL 파일을 찾지 못했습니다(.sql · .sqd · sql 블록이 있는 .md)";
    public const string LeftNotQuery = "쿼리가 아닌 문장 {0}개는 뺐습니다";
    public const string LeftTooLarge = "5MB 를 넘는 파일 {0}개는 뺐습니다";
    public const string LeftUnreadable = "읽지 못한 파일 {0}개는 뺐습니다";
    public const string Plan = "처리할 쿼리 {0}건 · AI 실행 약 {1}번";
    public const string PlanNoAi = "처리할 쿼리 {0}건 · AI 를 쓰지 않아 질문은 「검토 필요」 로 남습니다";
    public const string PlanKinds = "새 쿼리 {0} · 바뀜 {1} · 다시 생성 {2}";
    public const string PlanOrigins = "원본 위치를 적을 쿼리 {0}건";
    public const string PlanNothing = "폴더나 파일을 더한 뒤 「시작」 을 누르세요";
    public const string PlanLeftover = "지난번에 정리하지 못한 쿼리 {0}건을 이어서 정리합니다";
    public const string Filling = "AI 가 채우는 중…";
    public const string FillFailed = "AI 실행 실패: {0} · 다음 「시작」 에서 다시 합니다";
    public const string StageFill = "질문을 채워 저장하는 중";
    public const string StageIngest = "개인 위키 정리 중…";
    public const string StageTables = "DB 테이블 정보를 읽는 중 {0}/{1}";
    public const string Stopping = "멈추는 중… 저장한 쿼리를 정리한 뒤 멈춥니다";
    public const string StoppedFill = "AI 실행이 잇달아 {0}번 실패해 멈췄습니다. 까닭을 푼 뒤 「시작」 을 누르면 이어서 합니다: {1}";
    public const string StoppedIngest = "개인 위키 정리가 잇달아 {0}번 실패해 멈췄습니다. 「시작」 을 누르면 이어서 합니다";
    public const string ConsentStop = "위키 사용 확인을 받지 못해 아무것도 저장하지 않았습니다. 이 업무의 SQL 위키가 위키 목록에 있는지 보고 「시작」 을 다시 누르세요";
    public const string TablesDone = "테이블 레이아웃 {0}개를 schema/ 에 썼습니다(그대로 {1}개)";
    public const string TablesMissing = "찾지 못한 이름 {0}개";
    public const string TablesFailed = "테이블 정보를 다 읽지 못했습니다: {0}";
    public const string BusyWindow = "자동 등록이 돌고 있습니다. 끝난 뒤 이 창을 닫고 「SQL 파일로 자동 등록…」 을 다시 열어 「{0}」 의 폴더를 더하세요";
    public const string TablesNoConnection = "접속 없이 연 창이라 DB 테이블 정보를 읽을 수 없습니다";
    public const string TablesNotConnected = "접속이 열려 있지 않습니다. 이 접속을 연 뒤 다시 켜세요";
}
