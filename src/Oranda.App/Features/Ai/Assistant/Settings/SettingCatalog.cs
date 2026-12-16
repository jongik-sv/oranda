using Oranda.App.Features.Localization;
using Oranda.Core.Execution;
using Oranda.Core.Settings;

namespace Oranda.App.Features.Ai.Assistant.Settings;

/// <summary>
/// 채팅이 바꿀 수 있는 설정의 등록표(설계 3.4). <c>AppSettings</c> 를 반사로 훑지 않고 여기에 적은 것만 바꾼다.
/// 설정 창만 여는 묶음(AI 탭, 기능 탭, SQL 포맷, 감사 컬럼, 업데이트 주소·고정, 드라이버, 접속 정보)은 일부러 없다.
/// 이름·범위·처음 값은 매뉴얼 <c>settings/options.md</c> 의 표와 같아야 하고 시험이 본다.
/// </summary>
public static class SettingCatalog
{
    // 탭 이름과 그 리소스 키(매뉴얼 h3 제목과 같다).
    private static readonly (string Name, string Key) General = ("일반", "Shell.settings.tab.general");
    private static readonly (string Name, string Key) Editor = ("편집기", "Shell.settings.tab.editor");
    private static readonly (string Name, string Key) Execution = ("실행", "Shell.settings.tab.execution");
    private static readonly (string Name, string Key) Rollback = ("되돌리기", "Shell.settings.tab.rollback");
    private static readonly (string Name, string Key) Grid = ("결과 그리드", "Shell.settings.tab.grid");
    private static readonly (string Name, string Key) History = ("이력·캐시", "Shell.settings.tab.history");
    private static readonly (string Name, string Key) Monitor = ("모니터", "Shell.settings.tab.monitor");
    private static readonly (string Name, string Key) Update = ("업데이트", "Shell.settings.tab.update");

    // 숫자 항목의 단위(설정 창 글자에서 온다). 말한 글의 단위가 다르면 값을 바꾸지 않고 되묻는다.
    private static readonly Dictionary<string, string> Units = new()
    {
        ["ui.uiScale"] = "percent",
        ["ui.panelFontSize"] = "pt",
        ["editor.fontSize"] = "pt",
        ["grid.fontSize"] = "pt",
        ["workspace.autosaveSeconds"] = "sec",
        ["monitor.refreshSeconds"] = "sec",
        ["execution.plsqlCompileWaitSeconds"] = "sec",
        ["editor.tabSize"] = "col",
        ["grid.pageSize"] = "row",
        ["rollback.maxRowsPerStatement"] = "row",
        ["grid.memoryLimitMb"] = "mb",
        ["grid.initialLobFetchSize"] = "byte",
        ["grid.flashbackTrackDays"] = "day",
        ["history.maxAgeDays"] = "day",
        ["metadataCache.retentionDays"] = "day",
        ["metadataCache.objectListMaxAgeDays"] = "day",
        ["rollback.retentionDays"] = "day",
        ["history.maxEntries"] = "count",
    };

    // 값을 낮추면 기록이 지워지는 항목의 경고 글(리소스 키).
    private static readonly Dictionary<string, string> LowerWarnings = new()
    {
        ["history.maxEntries"] = "Ai.setting.lowerWarning.history",
        ["history.maxAgeDays"] = "Ai.setting.lowerWarning.history",
        ["rollback.retentionDays"] = "Ai.setting.lowerWarning.rollback",
    };

    // 바꾼 값이 바로 쓰이지 않는 항목의 안내 글(리소스 키). 표에 없는 항목은 저장하면 바로 쓰인다(읽는 곳은 보고서의 표).
    private const string Next = "Ai.setting.applies.next";
    private const string Restart = "Ai.setting.applies.restart";
    private const string Edit = "Ai.setting.applies.edit";
    private const string Prune = "Ai.setting.applies.prune";
    private const string NewMonitor = "Ai.setting.applies.newMonitor";

    private static readonly Dictionary<string, string> Applies = new()
    {
        ["workspace.restoreOnStartup"] = Restart,
        ["workspace.autosaveSeconds"] = Restart,
        ["workspace.sessionPerWorkspace"] = Next,
        ["editor.lintEnabled"] = Edit,
        ["execution.gatherPlanStatisticsHint"] = Next,
        ["grid.pageSize"] = Next,
        ["grid.memoryLimitMb"] = Next,
        ["grid.initialLobFetchSize"] = Next,
        ["grid.codeLookupEnabled"] = Next,
        ["grid.codeLookupOnProduction"] = Next,
        ["history.maxEntries"] = Prune,
        ["history.maxAgeDays"] = Prune,
        ["rollback.retentionDays"] = Prune,
        ["monitor.refreshSeconds"] = NewMonitor,
    };

    private static readonly Lazy<IReadOnlyList<SettingEntry>> Entries = new(() =>
        Build().Select(e => e with
        {
            Unit = Units.GetValueOrDefault(e.Key),
            LowerWarningKey = LowerWarnings.GetValueOrDefault(e.Key),
            AppliesKey = Applies.GetValueOrDefault(e.Key),
        }).ToList());

    public static IReadOnlyList<SettingEntry> All => Entries.Value;

    public static SettingEntry? Find(string key) =>
        All.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));

    private static string[] W(params string[] words) => words;

    private static SettingChoice C(string value, string label, string labelKey, params string[] words) =>
        new(value, label, words, labelKey);

    private static SettingEntry Toggle(
        string key, string label, string labelKey, (string Name, string Key) tab, SettingGrade grade, string[] words,
        Func<AppSettings, bool> get, Func<AppSettings, bool, AppSettings> set) =>
        new(key, label, tab.Name, SettingKind.Toggle, grade, words, s => get(s), (s, v) => set(s, (bool)v!),
            LabelKey: labelKey, TabKey: tab.Key);

    private static ArgumentNullException NullValue(string key) => new(nameof(key), key + " 은 비울 수 없는 숫자 항목이다.");

    private static SettingEntry Int(
        string key, string label, string labelKey, (string Name, string Key) tab, string[] words, int min, int max,
        Func<AppSettings, int> get, Func<AppSettings, int, AppSettings> set, SettingGrade grade = SettingGrade.Now) =>
        new(key, label, tab.Name, SettingKind.Integer, grade, words, s => get(s), (s, v) => set(s, Convert.ToInt32(v ?? throw NullValue(key), System.Globalization.CultureInfo.InvariantCulture)),
            min, max, LabelKey: labelKey, TabKey: tab.Key);

    private static SettingEntry Num(
        string key, string label, string labelKey, (string Name, string Key) tab, string[] words, decimal min, decimal max,
        Func<AppSettings, double?> get, Func<AppSettings, double?, AppSettings> set, bool nullable = false) =>
        new(key, label, tab.Name, SettingKind.Number, SettingGrade.Now, words, s => get(s),
            (s, v) => v is null && !nullable
                ? throw NullValue(key)
                : set(s, v is null ? null : Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture)),
            min, max, Nullable: nullable, LabelKey: labelKey, TabKey: tab.Key);

    private static SettingEntry Choice(
        string key, string label, string labelKey, (string Name, string Key) tab, SettingGrade grade, string[] words,
        SettingChoice[] choices, Func<AppSettings, string> get, Func<AppSettings, string, AppSettings> set) =>
        new(key, label, tab.Name, SettingKind.Choice, grade, words, s => get(s), (s, v) => set(s, (string)v!),
            Choices: choices, LabelKey: labelKey, TabKey: tab.Key);

    private static SettingEntry Text(
        string key, string label, string labelKey, (string Name, string Key) tab, string[] words,
        Func<AppSettings, string?> get, Func<AppSettings, string?, AppSettings> set) =>
        new(key, label, tab.Name, SettingKind.Text, SettingGrade.Now, words, s => get(s), (s, v) => set(s, (string?)v),
            Nullable: true, LabelKey: labelKey, TabKey: tab.Key);

    private static IReadOnlyList<SettingEntry> Build()
    {
        const SettingGrade Now = SettingGrade.Now;
        const SettingGrade Confirm = SettingGrade.Confirm;

        var themes = new[]
        {
            C("system", "OS 설정 따르기", "Shell.settings.theme.system", "OS 설정", "시스템", "자동", "system"),
            C("light", "밝게", "Shell.settings.theme.light", "밝은", "라이트", "light", "화이트"),
            C("dark", "어둡게", "Shell.settings.theme.dark", "어두운", "다크", "dark", "검정"),
        };
        var languages = new[]
        {
            C(UiLanguage.System, "OS 언어 따르기", "Shell.settings.language.system", "OS 언어", "시스템", "자동", "system"),
            C("ko", "한국어", "Shell.settings.language.ko", "한글", "korean", "ko", "국문"),
            C("en", "English", "Shell.settings.language.en", "영어", "영문", "english", "en"),
        };
        var errorModes = new[]
        {
            C("ask", "물어보기", "Shell.settings.mode.ask", "묻기", "물어봐", "ask"),
            C("stop", "멈추기", "Shell.settings.mode.stop", "중지", "멈춤", "stop"),
            C("continue", "계속하기", "Shell.settings.mode.continue", "계속", "무시하고 계속", "continue"),
        };
        var trackRanges = new[]
        {
            C("recent", "최근 N일", "Shell.settings.flashbackRecent", "최근", "일수", "며칠", "recent"),
            C("all", "가능한 전체 기간", "Shell.settings.flashbackAll", "전체", "전체 기간", "all", "가능한 전부"),
        };

        return
        [
            // ---- 일반 ----
            Choice("ui.theme", "테마", "Shell.settings.theme", General, Now,
                W("테마", "다크 모드", "화면 색", "어둡게 밝게", "밝은 화면"), themes,
                s => s.Ui.Theme switch { Theme.Dark => "dark", Theme.Light => "light", _ => "system" },
                (s, v) => s with { Ui = s.Ui with { Theme = v switch { "dark" => Theme.Dark, "light" => Theme.Light, _ => Theme.System } } }),
            Choice("ui.language", "언어", "Shell.settings.language", General, Now,
                W("언어", "표시 언어", "UI 언어", "영어로 바꿔", "한국어로 바꿔"), languages,
                s => UiLanguage.Normalize(s.Ui.Language),
                (s, v) => s with { Ui = s.Ui with { Language = v } }),
            Int("ui.uiScale", "화면 글자 배율", "Shell.settings.uiScale", General,
                W("화면 글자 배율", "화면 배율", "화면 확대", "UI 크기", "전체 글자 크기"), 80, 250,
                s => (int)Math.Round(s.Ui.UiScale * 100),
                // 보이는 값(퍼센트)을 그대로 되돌려 넣으면 손으로 고친 배수(1.255)를 반올림해 바꾸지 않는다.
                (s, v) => (int)Math.Round(s.Ui.UiScale * 100) == v ? s : s with { Ui = s.Ui with { UiScale = v / 100.0 } }),
            Num("ui.panelFontSize", "메뉴·제목·패널 글자(pt)", "Shell.settings.panelFontSize", General,
                W("패널 글자 크기", "메뉴 글자 크기", "제목 글자 크기", "탭 글자 크기", "도구 창 글자"), 8, 32,
                s => s.Ui.PanelFontSize,
                (s, v) => s with { Ui = s.Ui with { PanelFontSize = v } }, nullable: true),
            Toggle("ui.highContrast", "고대비 색", "Shell.settings.highContrast", General, Now,
                W("고대비", "고대비 색", "접근성", "선명하게 보기"),
                s => s.Ui.HighContrast, (s, v) => s with { Ui = s.Ui with { HighContrast = v } }),
            Toggle("workspace.restoreOnStartup", "시작할 때 마지막 작업 공간 열기", "Shell.settings.restore", General, Now,
                W("시작할 때 작업 공간 열기", "마지막 작업 공간 열기", "이전 작업 복원", "시작 시 복원"),
                s => s.Workspace.RestoreOnStartup, (s, v) => s with { Workspace = s.Workspace with { RestoreOnStartup = v } }),
            Toggle("workspace.sessionPerWorkspace", "워크스페이스마다 새 세션", "Shell.settings.sessionPerWorkspace", General, Now,
                W("워크스페이스마다 새 세션", "작업 공간별 세션", "세션 따로", "워크스페이스 세션"),
                s => s.Workspace.SessionPerWorkspace, (s, v) => s with { Workspace = s.Workspace with { SessionPerWorkspace = v } }),
            Int("workspace.autosaveSeconds", "자동 저장(초)", "Shell.settings.autosave", General,
                W("자동 저장 간격", "자동 저장", "작업 공간 저장 주기"), 1, 10,
                s => s.Workspace.AutosaveSeconds, (s, v) => s with { Workspace = s.Workspace with { AutosaveSeconds = v } }),
            Toggle("schemaBrowser.singleClickPreview", "한 번 눌러 미리보기 열기", "Shell.settings.schemaPreview", General, Now,
                W("한 번 눌러 미리보기", "클릭 미리보기", "스키마 미리보기", "한 번 클릭"),
                s => s.SchemaBrowser.SingleClickPreview, (s, v) => s with { SchemaBrowser = s.SchemaBrowser with { SingleClickPreview = v } }),

            // ---- 편집기 ----
            Text("editor.fontFamily", "에디터 글꼴", "Shell.settings.editorFont", Editor,
                W("편집기 글꼴", "에디터 글꼴", "에디터 폰트", "편집기 폰트", "글씨체"),
                s => s.Editor.FontFamily, (s, v) => s with { Editor = s.Editor with { FontFamily = v } }),
            Num("editor.fontSize", "에디터 본문 글자 크기", "Shell.settings.editorFontSize", Editor,
                W("글자 크기", "글씨 크기", "폰트 크기", "편집기 글자 크기", "본문 글자 크기"), 8, 32,
                s => s.Editor.FontSize, (s, v) => s with { Editor = s.Editor with { FontSize = v!.Value } }),
            Int("editor.tabSize", "탭 너비", "Shell.settings.tabSize", Editor,
                W("탭 너비", "탭 크기", "들여쓰기 칸 수", "탭 간격"), 1, 16,
                s => s.Editor.TabSize, (s, v) => s with { Editor = s.Editor with { TabSize = v } }),
            Toggle("editor.lintEnabled", "SQL 점검(lint) 켜기", "Shell.settings.lintEnabled", Editor, Now,
                W("SQL 점검", "린트", "lint", "주황색 줄", "경고 밑줄"),
                s => s.Editor.LintEnabled, (s, v) => s with { Editor = s.Editor with { LintEnabled = v } }),

            // ---- 실행 (「자동 커밋」 은 일부러 없다: 커밋을 사람이 정하게 두고 AI 는 설정 창만 안내한다) ----
            Toggle("execution.dbmsOutput", "DBMS_OUTPUT", "Shell.settings.dbmsOutput", Execution, Now,
                W("DBMS_OUTPUT 기본값", "DBMS 출력 기본값", "DBMS_OUTPUT 함께 받기"),
                s => s.Execution.DbmsOutput, (s, v) => s with { Execution = s.Execution with { DbmsOutput = v } }),
            Choice("execution.scriptErrorMode", "스크립트 오류 시 (기본값)", "Shell.settings.errorLabel", Execution, Confirm,
                W("스크립트 오류 기본값", "스크립트 오류 처리 기본값"), errorModes,
                s => s.Execution.ScriptErrorMode switch { ScriptErrorMode.Stop => "stop", ScriptErrorMode.Continue => "continue", _ => "ask" },
                (s, v) => s with
                {
                    Execution = s.Execution with
                    {
                        ScriptErrorMode = v switch { "stop" => ScriptErrorMode.Stop, "continue" => ScriptErrorMode.Continue, _ => ScriptErrorMode.Ask },
                    },
                }),
            Toggle("execution.splitOnBlankLine", "빈 줄을 문장 끝으로 보기 (기본값)", "Shell.settings.split", Execution, Confirm,
                W("빈 줄 문장 나누기 기본값", "문장 나누기 기본값"),
                s => s.Execution.SplitOnBlankLine, (s, v) => s with { Execution = s.Execution with { SplitOnBlankLine = v } }),
            Toggle("execution.gatherPlanStatisticsHint", "실제 계획", "Shell.settings.planHintLabel", Execution, Now,
                W("실제 계획 다시 실행", "A-Rows 힌트", "실제 계획 자동 재실행", "계획 통계 힌트"),
                s => s.Execution.GatherPlanStatisticsHint, (s, v) => s with { Execution = s.Execution with { GatherPlanStatisticsHint = v } }),
            Int("execution.plsqlCompileWaitSeconds", "PL/SQL 컴파일 대기(초)", "Shell.settings.plsqlCompileWait", Execution,
                W("컴파일 대기", "PL/SQL 컴파일 대기", "컴파일 시간 제한", "컴파일 타임아웃"), 0, ExecutionSettings.MaxPlsqlCompileWaitSeconds,
                s => s.Execution.PlsqlCompileWaitSeconds, (s, v) => s with { Execution = s.Execution with { PlsqlCompileWaitSeconds = v } }),

            // ---- 되돌리기(모두 카드로 확인) ----
            Toggle("rollback.recordPoint", "쓰기 문장을 실행할 때 직전 시점(SCN) 기록", "Shell.settings.rollback.recordPoint", Rollback, Confirm,
                W("직전 시점 기록", "SCN 기록", "되돌리기 지점 기록"),
                s => s.Rollback.RecordPoint, (s, v) => s with { Rollback = s.Rollback with { RecordPoint = v } }),
            Toggle("rollback.scriptOnProduction", "운영 접속에서 원복 스크립트 만들기", "Shell.settings.rollback.scriptOnProduction", Rollback, Confirm,
                W("원복 스크립트", "운영 원복 스크립트", "운영 되돌리기 스크립트"),
                s => s.Rollback.ScriptOnProduction, (s, v) => s with { Rollback = s.Rollback with { ScriptOnProduction = v } }),
            Int("rollback.maxRowsPerStatement", "문장당 상한", "Shell.settings.rollback.maxRows", Rollback,
                W("원복 상한", "문장당 상한", "원복 행 수 제한"), Oranda.Core.Rollback.RollbackSettings.MinMaxRows, Oranda.Core.Rollback.RollbackSettings.MaxMaxRows,
                s => s.Rollback.MaxRowsPerStatement, (s, v) => s with { Rollback = s.Rollback with { MaxRowsPerStatement = v } }, Confirm),
            Int("rollback.retentionDays", "보관 기간", "Shell.settings.rollback.retention", Rollback,
                W("되돌리기 보관 기간", "원복 보관 일수", "되돌리기 보관 일"), Oranda.Core.Rollback.RollbackSettings.MinRetentionDays, Oranda.Core.Rollback.RollbackSettings.MaxRetentionDays,
                s => s.Rollback.RetentionDays, (s, v) => s with { Rollback = s.Rollback with { RetentionDays = v } }, Confirm),
            Toggle("rollback.warnRowCountMismatch", "잠근 행 수와 실행한 행 수가 다르면 커밋 전에 알리기", "Shell.settings.rollback.warnMismatch", Rollback, Confirm,
                W("행 수 불일치 경고", "잠근 행 수 경고", "커밋 전 경고"),
                s => s.Rollback.WarnRowCountMismatch, (s, v) => s with { Rollback = s.Rollback with { WarnRowCountMismatch = v } }),
            Toggle("rollback.suggestBackupBeforeDataLossDdl", "TRUNCATE·DROP COLUMN·DROP … PURGE 앞에서 백업 테이블 만들기 권하기", "Shell.settings.rollback.suggestBackup", Rollback, Confirm,
                W("백업 테이블 권하기", "백업 테이블 제안", "TRUNCATE 전 백업"),
                s => s.Rollback.SuggestBackupBeforeDataLossDdl, (s, v) => s with { Rollback = s.Rollback with { SuggestBackupBeforeDataLossDdl = v } }),

            // ---- 결과 그리드 ----
            Int("grid.pageSize", "한 번에 가져올 행", "Shell.settings.page", Grid,
                W("가져올 행", "한 번에 가져올 행", "페이지 크기", "조회 건수", "몇 건씩 조회"), 50, 100000,
                s => s.Grid.PageSize, (s, v) => s with { Grid = s.Grid with { PageSize = v } }),
            Int("grid.memoryLimitMb", "메모리 한도(MB)", "Shell.settings.memory", Grid,
                W("메모리 한도", "결과 메모리", "그리드 메모리"), 16, 4096,
                s => s.Grid.MemoryLimitMb, (s, v) => s with { Grid = s.Grid with { MemoryLimitMb = v } }),
            Int("grid.initialLobFetchSize", "LOB 미리 읽기(바이트)", "Shell.settings.lob", Grid,
                W("LOB 미리 읽기", "CLOB 미리보기 크기", "LOB 크기"), 0, 1048576,
                s => s.Grid.InitialLobFetchSize, (s, v) => s with { Grid = s.Grid with { InitialLobFetchSize = v } }),
            Text("grid.fontFamily", "결과 그리드 글꼴", "Shell.settings.gridFont", Grid,
                W("그리드 글꼴", "결과 글꼴", "결과 그리드 폰트", "표 글꼴"),
                s => s.Grid.FontFamily, (s, v) => s with { Grid = s.Grid with { FontFamily = v } }),
            Num("grid.fontSize", "결과 그리드 글자 크기", "Shell.settings.gridFontSize", Grid,
                W("그리드 글자 크기", "결과 글자 크기", "표 글자 크기", "테이블 글자 크기", "그리드 폰트 크기"), 8, 32,
                s => s.Grid.FontSize, (s, v) => s with { Grid = s.Grid with { FontSize = v!.Value } }),
            Toggle("grid.flashbackTrackEnabled", "변경 추적하기", "Shell.settings.flashbackTrack", Grid, Now,
                W("변경 추적", "플래시백 변경 이력", "행 변경 이력", "변경 추적 켜기"),
                s => s.Grid.FlashbackTrackEnabled, (s, v) => s with { Grid = s.Grid with { FlashbackTrackEnabled = v } }),
            Choice("grid.flashbackTrackRange", "변경 추적 기간", "Shell.settings.flashbackRange", Grid, Now,
                W("변경 추적 기간", "변경 추적 범위", "플래시백 기간"), trackRanges,
                s => s.Grid.FlashbackTrackRange == FlashbackTrackRange.All ? "all" : "recent",
                (s, v) => s with { Grid = s.Grid with { FlashbackTrackRange = v == "all" ? FlashbackTrackRange.All : FlashbackTrackRange.RecentDays } }),
            Num("grid.flashbackTrackDays", "변경 추적 일수", "Shell.settings.flashbackDaysName", Grid,
                W("변경 추적 일수", "추적 일수", "플래시백 일수"),
                (decimal)GridSettings.MinFlashbackTrackDays, (decimal)GridSettings.MaxFlashbackTrackDays,
                s => s.Grid.FlashbackTrackDays, (s, v) => s with { Grid = s.Grid with { FlashbackTrackDays = v!.Value } }),
            Toggle("grid.codeLookupEnabled", "코드 값 풀이", "Shell.settings.codeLookup", Grid, Now,
                W("코드 값 풀이", "코드값 풀이", "코드 이름 보기", "외래키 이름 표시"),
                s => s.Grid.CodeLookupEnabled, (s, v) => s with { Grid = s.Grid with { CodeLookupEnabled = v } }),
            Toggle("grid.codeLookupOnProduction", "운영 접속 결과에서도 보이기", "Shell.settings.codeLookupProduction", Grid, Confirm,
                W("운영 코드 값 풀이", "운영 접속 코드 값 풀이", "운영 결과에서 코드 이름"),
                s => s.Grid.CodeLookupOnProduction, (s, v) => s with { Grid = s.Grid with { CodeLookupOnProduction = v } }),

            // ---- 이력·캐시 ----
            Toggle("history.enabled", "실행 이력", "Shell.settings.history", History, Confirm,
                W("실행 이력", "이력 기록", "SQL 기록", "히스토리 기록"),
                s => s.History.Enabled, (s, v) => s with { History = s.History with { Enabled = v } }),
            Toggle("history.saveBindValues", "바인드 값", "Shell.settings.binds", History, Confirm,
                W("바인드 값 기록", "바인드 이력", "바인드 변수 저장"),
                s => s.History.SaveBindValues, (s, v) => s with { History = s.History with { SaveBindValues = v } }),
            Int("history.maxEntries", "최대 개수", "Shell.settings.maxEntries", History,
                W("이력 최대 개수", "이력 개수", "히스토리 개수"), 100, 1000000,
                s => s.History.MaxEntries, (s, v) => s with { History = s.History with { MaxEntries = v } }, Confirm),
            Int("history.maxAgeDays", "보관 일수", "Shell.settings.maxAge", History,
                W("이력 보관 일수", "이력 보관 기간", "히스토리 보관"), 1, 3650,
                s => s.History.MaxAgeDays, (s, v) => s with { History = s.History with { MaxAgeDays = v } }, Confirm),
            Int("metadataCache.retentionDays", "메타데이터 캐시(일)", "Shell.settings.cache", History,
                W("캐시 보관 일수", "메타데이터 캐시", "캐시 일수"), 1, 365,
                s => s.MetadataCache.RetentionDays, (s, v) => s with { MetadataCache = s.MetadataCache with { RetentionDays = v } }),
            Int("metadataCache.objectListMaxAgeDays", "객체 목록 유효기간(일)", "Shell.settings.listMaxAge", History,
                W("객체 목록 유효기간", "객체 목록 갱신", "목록 캐시 기간"), 0, 365,
                s => s.MetadataCache.ObjectListMaxAgeDays, (s, v) => s with { MetadataCache = s.MetadataCache with { ObjectListMaxAgeDays = v } }),

            // ---- 모니터 ----
            Int("monitor.refreshSeconds", "새로 고침(초)", "Shell.settings.refresh", Monitor,
                W("모니터 새로 고침", "모니터 새로 고침 간격", "세션 모니터 간격", "Lock 모니터 간격"), 2, 60,
                s => s.Monitor.RefreshSeconds, (s, v) => s with { Monitor = s.Monitor with { RefreshSeconds = v } }),

            // ---- 업데이트(주소·고정은 창만 연다) ----
            Toggle("update.checkOnStartup", "시작할 때와 실행 중에 업데이트 확인", "Shell.settings.update.checkOnStartup", Update, Now,
                W("업데이트 확인", "시작할 때 업데이트", "새 버전 확인", "자동 업데이트 확인"),
                s => s.Update.CheckOnStartup, (s, v) => s with { Update = s.Update with { CheckOnStartup = v } }),
            Toggle("update.autoDownload", "새 버전을 자동으로 받기", "Shell.settings.update.autoDownload", Update, Now,
                W("업데이트 내려받기", "새 버전 자동 받기", "자동 다운로드", "업데이트 자동 다운로드"),
                s => s.Update.AutoDownload, (s, v) => s with { Update = s.Update with { AutoDownload = v } }),
        ];
    }
}
