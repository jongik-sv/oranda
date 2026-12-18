using System.Text.Json.Serialization;
using Oranda.Core.Execution;

namespace Oranda.Core.Settings;

public enum Theme
{
    System,
    Light,
    Dark,
}

/// <summary><c>settings.json</c> 루트(data-model 2.1). 섹션 이름(camelCase)은 <c>SettingsChanged.Section</c> 값과 같다.</summary>
public sealed record AppSettings
{
    public int SchemaVersion { get; init; } = SchemaVersions.Settings;

    public UiSettings Ui { get; init; } = new();

    public EditorSettings Editor { get; init; } = new();

    public string KeymapId { get; init; } = "default";

    public string FormatterProfileId { get; init; } = "oranda-default";

    public ExecutionSettings Execution { get; init; } = new();

    public GridSettings Grid { get; init; } = new();

    public HistorySettings History { get; init; } = new();

    public MetadataCacheSettings MetadataCache { get; init; } = new();

    public MonitorSettings Monitor { get; init; } = new();

    public WorkspaceSettings Workspace { get; init; } = new();

    public SchemaBrowserSettings SchemaBrowser { get; init; } = new();

    public UpdateSettings Update { get; init; } = new();

    /// <summary>테이블 레이아웃 팝업(객체 정보 보기)의 붙여 넣기 옵션(TSK-13-32).</summary>
    public TableLayoutSettings TableLayout { get; init; } = new();

    /// <summary>MyBatis 작업 공간(docs/oranda1, TSK-03-03).</summary>
    public MyBatisSettings MyBatis { get; init; } = new();

    /// <summary>Role·기능 구성(PRD 12, TSK-07-01). 키가 없는 옛 파일 = 모든 기능 켬. 새 섹션이라 스키마 버전은 그대로.</summary>
    public FeaturesSettings Features { get => _features; init => _features = value ?? new(); }

    // "features": null 인 손으로 고친 파일도 기본값으로 받는다.
    private readonly FeaturesSettings _features = new();

    /// <summary>AI 튜닝 설정(설계 §2.3). 새 섹션이라 스키마 버전은 그대로, 키가 없는 옛 파일 = 드라이버 없음.</summary>
    public AiSettings Ai { get => _ai; init => _ai = value ?? new(); }

    // "ai": null 인 손으로 고친 파일도 기본값으로 받는다.
    private readonly AiSettings _ai = new();

    /// <summary>DBMS 드라이버 위치(Tibero 드라이버 지정, D-046 결정25). 새 섹션이라 스키마 버전은 그대로, 키가 없는 옛 파일 = 지정 안 함.</summary>
    public DriverSettings Drivers { get => _drivers; init => _drivers = value ?? new(); }

    // "drivers": null 인 손으로 고친 파일도 기본값으로 받는다.
    private readonly DriverSettings _drivers = new();

    /// <summary>되돌리기 지점(되돌리기 지점 설계 10.4). 새 섹션이라 스키마 버전은 그대로, 키가 없는 옛 파일 = 모두 기본값.</summary>
    public Oranda.Core.Rollback.RollbackSettings Rollback { get => _rollback; init => _rollback = value ?? new(); }

    // "rollback": null 인 손으로 고친 파일도 기본값으로 받는다.
    private readonly Oranda.Core.Rollback.RollbackSettings _rollback = new();
}

/// <summary>
/// DBMS 드라이버 위치. 드라이버는 라이선스 때문에 앱에 들어 있지 않아 사용자가 위치를 지정한다(docs/design/tibero.md 1장).
/// JSON: <c>"drivers": { "tiberoPath": "…", "sqlLoaderPath": "…", "tbLoaderPath": "…" }</c>. 환경 변수 <c>ORANDA_TIBERO_DRIVER</c> 가 이 값보다 먼저다(로더 몫).
/// </summary>
public sealed record DriverSettings
{
    /// <summary>Tibero.DataAccess.dll 의 위치: dll 파일, 그 dll 이 든 폴더, 또는 <c>.nupkg</c>. null·빈 값 = 지정 안 함.</summary>
    public string? TiberoPath { get; init; }

    /// <summary>
    /// 외부 적재 도구 SQL*Loader(<c>sqlldr</c>, Oracle 대상, XL1·XL3)의 위치: 실행 파일 또는 그것이 든 폴더. null·빈 값 = 찾기(PATH·ORACLE_HOME 등).
    /// 새 키라 스키마 버전은 그대로, 키가 없는 옛 파일 = 찾기.
    /// </summary>
    public string? SqlLoaderPath { get; init; }

    /// <summary>
    /// 외부 적재 도구 tbLoader(<c>tbloader</c>, Tibero 대상, XL1·XL3)의 위치: 실행 파일 또는 그것이 든 폴더. null·빈 값 = 찾기(PATH·TB_HOME/client/bin 등).
    /// 새 키라 스키마 버전은 그대로, 키가 없는 옛 파일 = 찾기.
    /// </summary>
    public string? TbLoaderPath { get; init; }

    /// <summary>외부 적재 도구 경로(앞뒤 공백을 걷어 내고 빈 값은 null = 찾기). 메서드라 설정 파일에는 쓰이지 않는다.</summary>
    public Oranda.Core.Transfer.Copy.ExternalLoad.ExternalToolPaths ToExternalToolPaths() =>
        new(Normalize(SqlLoaderPath), Normalize(TbLoaderPath));

    private static string? Normalize(string? path) => string.IsNullOrWhiteSpace(path) ? null : path.Trim();
}

/// <summary>MyBatis 작업 공간 설정. 설정 창에는 없고 「바뀌는 부분」 창의 확인란이 바꾼다.</summary>
public sealed record MyBatisSettings
{
    /// <summary>매퍼에 저장할 때마다 「바뀌는 부분」 창을 먼저 보인다. 끄면 검사가 통과할 때 바로 쓴다.</summary>
    public bool ShowSaveDiffEveryTime { get; init; } = true;

    /// <summary>쿼리 탭 안 「펼친 SQL」 분할 방향(TSK-03-10). false = 세로 분할(편집기 오른쪽, 기본), true = 가로 분할(편집기 아래).</summary>
    public bool ExpandedHorizontal { get; init; }

    /// <summary>쿼리 탭 안에 「펼친 SQL」 을 보인다(분할 머리 줄의 숨김 토글).</summary>
    public bool ShowExpanded { get; init; } = true;

    /// <summary>원문 편집기가 차지하는 비율(0.15~0.85, 기본 0.5). 분할선을 끌어 놓으면 바뀐다.</summary>
    public double ExpandedRatio { get; init; } = 0.5;

    /// <summary>원문 편집기와 펼친 SQL 의 세로 스크롤을 서로 맞춘다(분할 단추 줄의 「스크롤 맞춤」 토글, 기본 켬).</summary>
    public bool SyncScroll { get; init; } = true;
}

/// <summary>테이블 레이아웃 팝업의 확인란 4개. 다음에 연 팝업에도 유지한다. 별칭은 표마다 달라 저장하지 않는다.</summary>
public sealed record TableLayoutSettings
{
    public bool InsertComma { get; init; }

    public bool LowerCase { get; init; }

    public bool ShowPk { get; init; }

    public bool ShowComment { get; init; }

    /// <summary>「감사 컬럼 빼기」 확인란(TSK-13-40). 켜면 <see cref="AuditColumns"/> 에 맞는 컬럼을 표에서 숨긴다.</summary>
    public bool HideAudit { get; init; }

    /// <summary>감사 컬럼 이름 목록(쉼표·줄로 나눔, 와일드카드 *·? 허용, 대소문자 무시). 설정 창 편집기 탭에서 정한다. 기본 비움.</summary>
    public string AuditColumns { get; init; } = string.Empty;
}

public sealed record UiSettings
{
    public Theme Theme { get; init; } = Theme.System;

    /// <summary><c>system</c> | <c>ko</c> | <c>en</c>.</summary>
    public string Language { get; init; } = "system";

    /// <summary>
    /// 화면 글자 배율(0.8~2.5, 기본 1.0). 메뉴·탭·제목·대화상자·패널 글자가 함께 커진다(TSK-10-02).
    /// <see cref="PanelFontSize"/> 에 값이 있으면 쓰이지 않는다.
    /// </summary>
    public double UiScale { get; init; } = 1.0;

    /// <summary>
    /// 메뉴·제목·패널 글자 크기(pt, 8~32). 편집기 본문과 표를 뺀 모든 화면 글자가 이 크기에 맞춰 같은 비율로 커진다:
    /// 작은 글자가 이 크기이고, 메뉴·탭·제목은 처음의 크기 차이(12 : 14)를 지킨다. 값이 있으면 <see cref="UiScale"/> 대신 쓰이고, null 이면 배율을 쓴다.
    /// </summary>
    public double? PanelFontSize { get; init; }

    /// <summary>고대비 색 사용(OS 고대비 설정이 켜져 있으면 이 값과 상관없이 고대비로 그린다, TSK-10-02).</summary>
    public bool HighContrast { get; init; }
}

public sealed record EditorSettings
{
    /// <summary>null = 플랫폼 기본 고정폭.</summary>
    public string? FontFamily { get; init; }

    public double FontSize { get; init; } = 13;

    public int TabSize { get; init; } = 4;

    /// <summary>실행 전에 흔한 SQL 실수를 경고 밑줄로 알린다(SQL 점검 lint, TSK-13-04).</summary>
    public bool LintEnabled { get; init; } = true;
}

/// <summary>
/// 앱을 시작할 때의 실행 방식. 0.1.40 까지는 앞의 네 값을 저장만 하고 쓰지 않았다.
/// DB 로 가는 내용을 바꾸는 셋(자동 커밋·스크립트 오류 처리·빈 줄로 나누기)은 파일의 키 이름을 새로 지었다: 쓰이지 않던 때 저장한 값이 새 버전에서 갑자기 커밋하거나
/// 문장을 자르면 안 되므로, 옛 키(<c>autoCommit</c>·<c>scriptErrorMode</c>·<c>splitOnBlankLine</c>)는 읽지 않고 처음 값에서 다시 시작한다.
/// </summary>
public sealed record ExecutionSettings
{
    [JsonPropertyName("autoCommitDefault")]
    public bool AutoCommit { get; init; }

    public bool DbmsOutput { get; init; } = true;

    [JsonPropertyName("scriptErrorModeDefault")]
    public ScriptErrorMode ScriptErrorMode { get; init; } = ScriptErrorMode.Ask;

    [JsonPropertyName("splitOnBlankLineDefault")]
    public bool SplitOnBlankLine { get; init; }

    /// <summary>
    /// 실제 계획(Ctrl+Shift+E)에 A-Rows 가 없으면 묻지 않고 <c>GATHER_PLAN_STATISTICS</c> 힌트 사본으로 다시 실행한다(TSK-06-04).
    /// 기본은 켬: 서버 statistics_level 이 TYPICAL 이어도 A-Rows 가 자동으로 보이게 한다. 저장된 설정에 명시적으로 꺼 둔 값(false)이 있으면 그 값을 따른다.
    /// </summary>
    public bool GatherPlanStatisticsHint { get; init; } = true;

    /// <summary>
    /// PL/SQL 편집기 컴파일(<c>CREATE OR REPLACE</c>)이 끝나기를 기다리는 상한(초). 넘으면 컴파일을 끊고 「시간 초과」로 알린다
    /// (다른 세션이 그 객체를 실행 중이면 서버가 잠금을 기다린다). 0 = 상한 없음. 새 키라 스키마 버전은 그대로, 키가 없는 옛 파일 = 기본값.
    /// </summary>
    public int PlsqlCompileWaitSeconds { get; init; } = DefaultPlsqlCompileWaitSeconds;

    public const int DefaultPlsqlCompileWaitSeconds = 60;

    public const int MaxPlsqlCompileWaitSeconds = 3600;
}

public sealed record GridSettings
{
    public int PageSize { get; init; } = 500;

    public int MemoryLimitMb { get; init; } = 200;

    public int InitialLobFetchSize { get; init; } = 4000;

    /// <summary>결과 그리드 글꼴. null 이면 기본 고정폭 글꼴 목록.</summary>
    public string? FontFamily { get; init; }

    /// <summary>결과 그리드 글자 크기(pt, 8~32). 화면 글자 배율을 곱하지 않는다.</summary>
    public double FontSize { get; init; } = 13;

    /// <summary>
    /// 머리글 정렬을 이 PC 에서 바로 하는 행 수의 문턱(<see cref="DefaultLocalSortMaxRows"/>). 이 수에 닿으면 「서버에서 ORDER BY 로 다시 조회」 등을 묻는다.
    /// </summary>
    public int LocalSortMaxRows { get; init; } = DefaultLocalSortMaxRows;

    public const int DefaultLocalSortMaxRows = 100_000;

    /// <summary>
    /// 편집기 결과 탭의 열 필터(머리글 ▾·깔때기)를 쓴다(결과 탭 줄의 필터 단추, <c>oranda.grid.toggleColumnFilter</c>).
    /// 마지막으로 고른 상태를 기억해 새 결과가 그대로 시작한다. 끄면 머리글 클릭이 열 선택이 된다.
    /// </summary>
    public bool ColumnFilterEnabled { get; init; } = true;

    /// <summary>
    /// 편집기 결과 탭의 코드 값 풀이(idea §2.4): 외래키 열 옆에 부모 테이블의 이름 열을 흐리게 덧붙인다(<c>10 (영업부)</c>, 결과 탭 줄의 「코드 값 풀이」 단추).
    /// 운영이 아닌 접속의 마지막으로 고른 상태. 운영 접속은 <see cref="CodeLookupOnProduction"/>. 새 키라 스키마 버전은 그대로, 키가 없는 옛 파일 = 기본값.
    /// </summary>
    public bool CodeLookupEnabled { get; init; } = true;

    /// <summary>운영 접속(환경 라벨 Production) 결과에서의 코드 값 풀이. 기본 끔 — 운영 DB 에 앱이 대신 보내는 질의를 늘리지 않는다.</summary>
    public bool CodeLookupOnProduction { get; init; }

    /// <summary>
    /// 결과 그리드 「플래시백 ▸ 이 행 변경 이력」(변경 추적하기, TSK-13-44)을 쓴다. 끄면 그 명령만 메뉴·우클릭·팔레트·단축키에서 숨는다.
    /// </summary>
    public bool FlashbackTrackEnabled { get; init; } = true;

    /// <summary>변경 추적 질의가 읽는 기간: 최근 N일(<see cref="FlashbackTrackDays"/>) 또는 가능한 전체 기간.</summary>
    public FlashbackTrackRange FlashbackTrackRange { get; init; } = FlashbackTrackRange.RecentDays;

    /// <summary>「최근 N일」 의 N(소수 허용, <see cref="MinFlashbackTrackDays"/>~<see cref="MaxFlashbackTrackDays"/>).</summary>
    public double FlashbackTrackDays { get; init; } = DefaultFlashbackTrackDays;

    public const double DefaultFlashbackTrackDays = 1.5;

    public const double MinFlashbackTrackDays = 0.01;

    public const double MaxFlashbackTrackDays = 365;
}

/// <summary>변경 추적 질의 기간(<c>grid.flashbackTrackRange</c>).</summary>
public enum FlashbackTrackRange
{
    /// <summary><c>VERSIONS BETWEEN TIMESTAMP SYSDATE - N AND MAXVALUE</c>.</summary>
    RecentDays,

    /// <summary><c>VERSIONS BETWEEN SCN MINVALUE AND MAXVALUE</c>(DB 에 따라 ORA-08180).</summary>
    All,
}

public sealed record HistorySettings
{
    public bool Enabled { get; init; } = true;

    public bool SaveBindValues { get; init; }

    public int MaxEntries { get; init; } = 50000;

    public int MaxAgeDays { get; init; } = 180;
}

public sealed record MetadataCacheSettings
{
    public int RetentionDays { get; init; } = 30;

    /// <summary>
    /// 객체 목록의 최대 유효기간(일, <c>metadataCache.objectListMaxAgeDays</c>). 서버의 전체 목록을 받은 지(<c>refreshed_at</c>) 이보다 오래면
    /// 캐시로 답할 때 뒤에서 전체 목록을 다시 받는다. 0 = 기한 없음. 선택 필드라 스키마 버전은 그대로.
    /// </summary>
    public int ObjectListMaxAgeDays { get; init; } = 1;
}

public sealed record MonitorSettings
{
    /// <summary>2~60.</summary>
    public int RefreshSeconds { get; init; } = 5;

    /// <summary>Lock 모니터 이력·임계치 알림(oranda1 TSK-05-04). 선택 필드라 스키마 버전은 그대로.</summary>
    public LockAlertSettings LockAlert { get; init; } = new();
}

/// <summary>Lock 모니터 「알림 설정」 플라이아웃 값. 화면이 범위를 맞춘다(대기 1~86400 초, 대기자 1~1000 명, 보관 5~720 분).</summary>
public sealed record LockAlertSettings
{
    /// <summary>임계치 알림 켜기(기본 켬).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>가장 오래 기다린 세션이 이 초 이상이면 알림.</summary>
    public int WaitSeconds { get; init; } = 120;

    /// <summary>한 보유자 뒤 대기자가 이 수 이상이면 알림.</summary>
    public int Waiters { get; init; } = 5;

    /// <summary>알림 때 보유자·대기자 SQL 스냅샷을 앱 데이터 폴더 lock-history 에 텍스트로 남긴다.</summary>
    public bool SaveSnapshot { get; init; } = true;

    /// <summary>Lock 모니터 탭이 뒤에 있어도 창 오른쪽 아래 알림을 띄운다.</summary>
    public bool NotifyWhenHidden { get; init; } = true;

    /// <summary>이력 띠 보관 분(앱 메모리).</summary>
    public int HistoryMinutes { get; init; } = 30;

    /// <summary>이력 점을 lock-history 폴더 CSV 로도 남긴다(기본 끔).</summary>
    public bool SaveHistoryFile { get; init; }
}

public sealed record WorkspaceSettings
{
    /// <summary>1~10.</summary>
    public int AutosaveSeconds { get; init; } = 10;

    public bool RestoreOnStartup { get; init; } = true;

    /// <summary>마지막으로 보던(활성) 작업 공간.</summary>
    public string LastWorkspaceId { get; init; } = "default";

    /// <summary>종료할 때 열려 있던 작업 공간들(열린 순서). 다음 시작 때 모두 다시 연다.</summary>
    public IReadOnlyList<string> OpenWorkspaceIds { get; init; } = ["default"];

    /// <summary>
    /// 워크스페이스마다 새 세션(TSK-14-01, 기본 켬): 같은 DB 를 쓰는 작업 공간이 여럿이면 첫 실행 때 각자 세션을 열어 서로 기다리지 않는다.
    /// 끄면 지금처럼 접속의 세션 하나를 함께 쓴다. 작업 공간마다 고른 값(작업 공간 파일)이 있으면 그것이 먼저다.
    /// </summary>
    public bool SessionPerWorkspace { get; init; } = true;

    // 목록은 참조가 아니라 내용으로 비교한다(설정 구역별 변경 알림이 같은 값을 「바뀜」으로 보지 않게).
    public bool Equals(WorkspaceSettings? other) =>
        other is not null
        && AutosaveSeconds == other.AutosaveSeconds
        && RestoreOnStartup == other.RestoreOnStartup
        && SessionPerWorkspace == other.SessionPerWorkspace
        && LastWorkspaceId == other.LastWorkspaceId
        && OpenWorkspaceIds.SequenceEqual(other.OpenWorkspaceIds);

    public override int GetHashCode() => HashCode.Combine(AutosaveSeconds, RestoreOnStartup, LastWorkspaceId, OpenWorkspaceIds.Count);
}
