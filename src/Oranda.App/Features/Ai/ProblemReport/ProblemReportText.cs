using System.Globalization;
using Oranda.App.Features.Localization;

namespace Oranda.App.Features.Ai.ProblemReport;

/// <summary>
/// 문제 보고서(AI 대화 → Oranda 개발자에게 보낼 zip)의 글. 화면 글은 바인딩으로 보이므로 <see cref="LiteralTranslator"/> 가 바꾸지 않는다:
/// 영어 화면이면 문구 표(literals-en.json)의 영어를 쓴다. 보고서(report.md)의 머리글·항목 이름도 같은 표를 따른다.
/// </summary>
public static class ProblemReportText
{
    // ---- 대화 창 단추·창 ----
    public const string Button = "문제 보고서 저장…";
    public const string Title = "문제 보고서 저장";
    public const string Intro = "Oranda 개발자에게 보낼 보고서(zip)를 만듭니다. 접속 주소·포트·서비스 이름·사용자·비밀번호·연결 문자열·API 키는 넣지 않고, 글 안에서 찾은 것은 [가림] 으로 바꿉니다.";
    public const string Conversation = "대화 내용";
    public const string WikiPrompts = "위키에 보낸 프롬프트·원답";
    public const string WikiTools = "위키 도구 기록";
    public const string AppLog = "앱 로그(오늘, [wiki] 줄과 오류 줄)";
    public const string Environment = "환경 요약";
    public const string PreviewLabel = "미리보기 (report.md)";
    public const string MemoLabel = "메모 (무엇이 잘못됐는지, 선택)";
    public const string MemoPlaceholder = "예: 「지난달 반품 조회해줘」 에 새 SQL 탭이 열리지 않았습니다";
    public const string Save = "저장…";
    public const string Close = "닫기";
    public const string OpenFolder = "폴더 열기";
    public const string Saved = "저장함 · {0}";
    public const string SaveFailed = "저장하지 못했습니다: {0}";
    public const string FileTypeName = "문제 보고서 (zip)";

    // ---- report.md ----
    public const string Masked = "[가림]";
    public const string ReportHeading = "Oranda 문제 보고서";
    public const string RemovedLine = "가린 것: 접속 주소(호스트·IP·포트·서비스 이름)·접속 사용자·비밀번호·연결 문자열(jdbc·DESCRIPTION=…)·API 키·토큰. 이 보고서에는 넣지 않았고, 글 안에서 찾은 것은 [가림] 으로 바꿨습니다({0}곳).";
    public const string MaskingLine = "가리는 대화가 있었습니다: 프롬프트·원답은 보낸 그대로(가린 SQL)이고, 되살린 값은 넣지 않았습니다.";
    public const string CreatedAt = "만든 때: {0}";
    public const string MemoHeading = "메모";
    public const string NoMemo = "(메모 없음)";
    public const string EnvironmentHeading = "환경";
    public const string EnvVersion = "Oranda 버전";
    public const string EnvOs = "OS";
    public const string EnvDotNet = ".NET";
    public const string EnvLanguage = "화면 언어";
    public const string EnvTarget = "AI 대상";
    public const string EnvModel = "모델";
    public const string EnvEffort = "추론 노력";
    public const string EnvMaskLiterals = "리터럴 가림 설정(maskLiterals)";
    public const string EnvWikiTimeout = "위키 시간 제한";
    public const string EnvConnection = "지금 접속";
    public const string EnvNoConnection = "(접속 없음)";
    public const string EnvConnectionWiki = "이 접속의 위키";
    public const string EnvNoConnectionWiki = "(없음: 위키 칩에서 고르지 않음, 질문은 위키 없이 앱 안 AI 로 감)";
    public const string EnvWikiBlocked = "(쓸 수 없음: {0})";
    public const string EnvLightModel = "가벼운 일 모델";
    public const string EnvLightSameAsMain = "(주 모델과 같음)";
    public const string EnvChatModel = "작업 모델(대화 창)";
    public const string EnvConversationKind = "대화 종류";
    public const string EnvCommandConversation = "AI 명령·튜닝 대화(이어 친 글도 이 대화로 감, 위키로 가지 않음)";
    public const string EnvGeneralConversation = "일반 대화";
    public const string EnvWikis = "등록한 위키";
    public const string EnvNoWikis = "(없음)";
    public const string Seconds = "{0}초";
    public const string On = "켬";
    public const string Off = "끔";
    public const string Yes = "예";
    public const string No = "아니오";
    public const string Default = "(기본)";
    public const string WikiLine = "{0} · 방식 {1} · 에이전트 {2} · 폴더 {3}";
    public const string ConversationHeading = "대화";
    public const string NoConversation = "(대화 없음)";
    public const string User = "사용자";
    public const string Assistant = "AI";
    public const string Model = "모델";
    public const string Tool = "도구";
    public const string Card = "카드";
    public const string Proposal = "제안";
    public const string Setup = "안내";
    public const string WikiTurnsHeading = "위키 차례";
    public const string NoWikiTurns = "(이 대화에서 위키로 보낸 차례가 없습니다)";
    public const string TurnHeading = "{0}. {1} · 「{2}」";
    public const string TurnWiki = "위키";
    public const string TurnResume = "이어 간 세션";
    public const string TurnNewSession = "(새 세션)";
    public const string TurnSession = "받은 세션 id";
    public const string TurnDuration = "걸린 시간";
    public const string TurnOutcome = "결과";
    public const string TurnErrorCode = "오류 코드";
    public const string TurnErrorMessage = "오류 글";
    public const string TurnAnswerKind = "답 종류";
    public const string TurnMasking = "가리는 대화";
    public const string TurnImages = "보낸 이미지";
    public const string TurnImagesValue = "{0}장 (바이트: {1})";
    public const string TurnFiles = "보낸 파일";
    public const string TurnTokens = "토큰(입력/출력)";
    public const string TurnPrompt = "보낸 프롬프트";
    public const string TurnAnswer = "원답";
    public const string TurnNoAnswer = "(답 없음)";
    public const string TurnTools = "도구";
    public const string TurnNoTools = "(도구 부름 없음)";
    public const string TurnActions = "Oranda 가 한 일";
    public const string TurnNoActions = "(없음)";
    public const string TurnTruncated = "…(길어서 {0}자에서 잘랐습니다)";
    public const string OutcomeCompleted = "완료";
    public const string OutcomeError = "오류";
    public const string OutcomeStopped = "멈춤(답 없이 끝남)";
    public const string OutcomeRunning = "진행 중";
    public const string AppLogHeading = "앱 로그";
    public const string AppLogLines = "app-log.txt 에 {0}줄(오늘 로그의 [wiki] 줄과 오류·경고 줄).";
    public const string AppLogMissing = "(오늘 로그 파일을 찾지 못했습니다)";
    public const string LeftOut = "빠진 부분: {0}";

    // ---- 위키 도구 출력·진단·실행 환경(사용자 요청 2026-12-11) ----
    public const string TurnDiagnosis = "진단";
    public const string TurnToolOutput = "출력(끝부분)";
    public const string RuntimeHeading = "실행 환경";
    public const string RuntimePathSource = "PATH 출처";
    public const string RuntimeFromWiki = "위키 실행이 claude 에 넘긴 PATH";
    public const string RuntimeFromProcess = "Oranda 프로세스의 PATH(이 대화에서 아직 위키를 실행하지 않음)";
    public const string RuntimeLaunch = "시작 방식";
    public const string RuntimeAppFolder = "앱 폴더";
    public const string RuntimePathEntries = "PATH 항목({0}개, 앞에서부터)";
    public const string RuntimeNoPath = "(PATH 없음)";
    public const string RuntimeMissingFolder = "(없는 폴더)";
    public const string RuntimeCommands = "명령 위치(위 PATH 로 찾음, 실행하지 않음)";
    public const string RuntimeNotFound = "(찾지 못함)";
    public const string RuntimePythonEncoding = "Python 인코딩(위키 실행이 claude 에 넘기는 값)";
    public const string RuntimeVariableInherited = "사용자가 정한 값";
    public const string RuntimeVariableAdded = "Oranda 가 넣음";
    public const string LaunchApplications = "/Applications 의 앱으로 시작";
    public const string LaunchAppBundle = "앱 묶음(.app)으로 시작";
    public const string LaunchBuildFolder = "빌드 폴더에서 시작(개발)";
    public const string LaunchInstalled = "설치 폴더에서 시작";
    public const string LaunchTerminal = "터미널에서 시작(TERM 있음)";
    public const string LaunchNoTerminal = "터미널 밖에서 시작(TERM 없음: 셸 설정의 PATH 를 받지 못했을 수 있음)";

    /// <summary>영어 화면이면 표의 영어로, 아니면(또는 표에 없으면) 그대로.</summary>
    public static string L(string korean) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(korean, out var english) ? english : korean;

    /// <summary>틀(<c>{0}</c>…)을 언어에 맞게 고른 뒤 값을 채운다.</summary>
    public static string F(string template, params object?[] args) => string.Format(CultureInfo.CurrentCulture, L(template), args);
}
