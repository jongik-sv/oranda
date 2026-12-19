namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>SQL 위키 준비 창이 코드에서 만드는 글(한국어 원문 + literals-en.json 영어).</summary>
internal static class SetupText
{
    public const string Page1Title = "위키에 등록 — SQL 위키 준비 (1/2)";
    public const string Page2Title = "위키에 등록 — SQL 위키 준비 (2/2 설정)";
    public const string SettingsHeading = "{0} SQL 위키 설정";
    public const string DefaultFor = "이 접속({0})의 기본 업무로 쓰기";
    public const string DefaultForThis = "이 접속의 기본 업무로 쓰기";
    public const string NextSettings = "다음: 설정";
    public const string Connect = "연결";
    public const string FinishCreate = "만들고 등록 계속";
    public const string FinishMissing = "빠진 설정 만들기";
    public const string Close = "닫기";
    public const string NameTooLong = "업무 이름은 {0}자까지 적을 수 있습니다.";
    public const string NameBadChars = "업무 이름에 폴더 이름으로 쓸 수 없는 글자가 있습니다.";
    public const string NameTaken = "같은 이름의 업무가 이미 있습니다. 다른 이름을 적으세요.";
    public const string HomePickTitle = "업무 홈 고르기…";
    public const string HomeEmpty = "업무 홈을 고르세요.";
    public const string HomeNotRooted = "업무 홈은 전체 경로로 적으세요.";
    public const string AlreadyWiki = "이미 SQL 위키가 있습니다. 「있는 위키 연결」을 고르세요.";
    public const string NotFound = "이 폴더에서 SQL 위키를 찾지 못했습니다. 업무 홈이나 그 안의 SQL 폴더를 고르거나 「새로 만들기」를 고르세요.";
    public const string Found = "SQL 위키 찾음 · 쿼리 {0} · 개념 {1}";
    public const string FoundPartial = "SQL 폴더 찾음 · 설정 파일이 없어 빠진 설정을 만듭니다";
    public const string ModuleBad = "모듈 이름은 40자까지, 글자·숫자·-·_ 만 쓸 수 있습니다: {0}";
    public const string CreateFailed = "SQL 위키를 만들지 못했습니다: {0}";
    public const string GitFailed = "SQL 위키는 만들었지만 git 기록을 시작하지 못했습니다: {0}";
    public const string TimeoutDefault = "{0} (기본)";
    public const string NoMainWiki = "없음 (SQL 위키만)";
    public const string LocalGit = "+ 로컬 git (원격 없음)";
    public const string SourcePickTitle = "SQL 파일이 있는 폴더";
    public const string SourceScanning = "SQL 파일을 찾는 중…";
    public const string SourceFound = "SQL 파일 {0}개를 찾았습니다. 만든 뒤 자동 등록 창에서 이 파일들을 읽습니다(원본은 고치지 않음).";
    public const string SourceOverlap = "SQL 파일 폴더와 새 위키 폴더가 겹칩니다. 원본을 건드리지 않게 다른 업무 홈을 고르세요.";
    public const string SourceNone = "이 폴더에서 SQL 파일을 찾지 못했습니다(.sql · .sqd · sql 블록이 있는 .md)";
    public const string SourceFromConnect = "고른 폴더는 위키가 아니라 SQL 파일 폴더라서 「새로 만들기」 로 바꿨습니다.";
    public const string FillNeedsMain = "주 위키를 고르면 모듈·업무 규칙을 채울 수 있습니다.";
    public const string Filling = "AI 가 주 위키를 읽는 중…";
    public const string FillDone = "모듈 {0}개 · 업무 규칙 {1}개를 더했습니다. 확인하고 고칠 것만 고치세요.";
    public const string FillNothing = "주 위키에서 더 채울 것을 찾지 못했습니다.";
    public const string FillRefused = "위키 사용 확인을 받지 못해 채우지 않았습니다.";
    public const string FillNoFolder = "주 위키 폴더를 찾을 수 없습니다.";
    public const string FillError = "주 위키에서 채우지 못했습니다: {0}";
}

/// <summary>2쪽 「주 위키 (팀)」 고르기 한 줄. <see cref="Id"/> 가 null 이면 없음.</summary>
public sealed record SqlWikiMainWikiOption(Guid? Id, string Label, string? Folder);

/// <summary>2쪽 「시간 제한」 고르기 한 줄.</summary>
public sealed record SqlWikiTimeoutOption(int Seconds, string Label);
