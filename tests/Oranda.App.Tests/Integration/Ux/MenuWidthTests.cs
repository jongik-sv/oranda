using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Oranda.App.Shell;
using Oranda.App.Shell.Features;
using Oranda.App.Shell.Menus;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Integration.Roles;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Shell;
using Xunit.Abstractions;

namespace Oranda.App.Tests.Integration.Ux;

/// <summary>
/// TSK-09-10 통합 1: 실제 FeatureGate 로 앱을 조립해 구성(모든 기능·고르지 않음(D-013 = R1)·R1~R6·R1+R4·Role 0개)마다 TRD 11.11 의 7개 숫자를 다시 센다.
/// 숫자는 결과서 docs/oranda1/itest/TSK-09-10.md 의 「지금」 열과 같고, 바뀌면 이 시험이 먼저 알린다(메뉴를 늘리거나 묶음을 풀면 결과서도 고친다).
/// 「조사」 숫자(413a33d)는 같은 도우미(<see cref="UxWidth"/>)를 413a33d 스냅숏에 넣어 다시 센 값이고 조사 1.1 표와 같다.
/// </summary>
[Trait("Category", "Integration")]
[Collection("RoleItestUi")]
public sealed class MenuWidthTests(ITestOutputHelper output)
{
    /// <param name="Json">settings.json 의 features 글. null = 파일 없음.</param>
    /// <param name="Items">(1) 메뉴 항목 총수.</param>
    /// <param name="Top">(2) 최상위 메뉴 수.</param>
    /// <param name="Wide">(3) 한 단계 15줄을 넘는 메뉴.</param>
    /// <param name="Grid">(5) 그리드 오른쪽 클릭 한 단계 줄 수.</param>
    /// <param name="Toolbar">(6) 툴바 단추 수 — 미커밋 없음.</param>
    /// <param name="ToolbarPending">(6) 툴바 단추 수 — 미커밋 있음.</param>
    /// <param name="Tools">(7) 기본 배치에서 SQL 탭과 함께 보이는 도구 창 수.</param>
    /// <param name="Registered">등록 도구 창 수(개발 빌드 전용 제외).</param>
    /// <param name="SqlTab">보조: SQL 탭 활성 상태에서 보이는 메뉴 명령 수.</param>
    /// <param name="Palette">명령 팔레트 줄 수.</param>
    /// <param name="Survey">조사(413a33d) 메뉴 항목 총수 — 차이 설명 시험용.</param>
    /// <param name="SurveyTop">조사(413a33d) 최상위 메뉴 수.</param>
    internal sealed record Config(
        string? Json, int Items, int Top, string[] Wide, int Grid, int Toolbar, int ToolbarPending, int Tools, int Registered, int SqlTab, int Palette, int Survey, int SurveyTop);

    internal static readonly Dictionary<string, Config> Configs = new(StringComparer.Ordinal)
    {
        ["all-features"] = new(PrdMatrix.FeaturesJson(null, allFeatures: true), 300, 11, ["view/도구 창=18", "sql=31", "result=18", "database=26", "monitor=21", "tuning=24"], 18, 21, 21, 5, 18, 248, 320, 275, 11), // 팔레트 +1 테이블 편집 켜기·끄기 · SG-1 데이터베이스 ▸ 통계 수집 +1, 팔레트 +2 · 도구 ▸ 외부 에이전트 연결 +1(agent-cli 2026-11-22) · 도구 ▸ 「AI 설정…」 한 줄로(연결 도우미·외부 에이전트 연결 메뉴 뺌, 항목·SQL 탭 −1, 팔레트 +1, ai-settings-one-place) · 도구 ▸ 「데이터 비교…」 +1(항목·SQL 탭·팔레트) · SQL ▸ 「위키에 등록…」 +1(항목·sql·SQL 탭·팔레트, aiTuning) · SQL ▸ 「SQL 파일로 자동 등록…」 +1(항목·sql·SQL 탭·팔레트, aiTuning) · SQL ▸ 「내 위키 쿼리…」 +1(항목·sql·SQL 탭·팔레트, aiTuning)
        ["none(default-R1)"] = new(null, 229, 10, ["sql=27", "result=18"], 18, 17, 17, 5, 15, 214, 240, 210, 10), // 팔레트 +1 테이블 편집 켜기·끄기 · 도구 ▸ 외부 에이전트 연결 +1(agent-cli 2026-11-22) · 도구 ▸ 「AI 설정…」 한 줄로(연결 도우미·외부 에이전트 연결 메뉴 뺌, 항목·SQL 탭 −1, 팔레트 +1, ai-settings-one-place) · 도구 ▸ 「데이터 비교…」 +1(항목·SQL 탭·팔레트) · SQL ▸ 「위키에 등록…」 +1(항목·sql·SQL 탭·팔레트, aiTuning) · SQL ▸ 「SQL 파일로 자동 등록…」 +1(항목·sql·SQL 탭·팔레트, aiTuning) · SQL ▸ 「내 위키 쿼리…」 +1(항목·sql·SQL 탭·팔레트, aiTuning)
        ["R1"] = new(PrdMatrix.FeaturesJson(["sqlDev"]), 229, 10, ["sql=27", "result=18"], 18, 17, 17, 5, 15, 214, 240, 210, 10), // 팔레트 +1 테이블 편집 켜기·끄기 · 도구 ▸ 외부 에이전트 연결 +1(agent-cli 2026-11-22) · 도구 ▸ 「AI 설정…」 한 줄로(연결 도우미·외부 에이전트 연결 메뉴 뺌, 항목·SQL 탭 −1, 팔레트 +1, ai-settings-one-place) · 도구 ▸ 「데이터 비교…」 +1(항목·SQL 탭·팔레트) · SQL ▸ 「위키에 등록…」 +1(항목·sql·SQL 탭·팔레트, aiTuning) · SQL ▸ 「SQL 파일로 자동 등록…」 +1(항목·sql·SQL 탭·팔레트, aiTuning) · SQL ▸ 「내 위키 쿼리…」 +1(항목·sql·SQL 탭·팔레트, aiTuning)
        ["R2"] = new(PrdMatrix.FeaturesJson(["plsqlDev"]), 243, 10, ["view/도구 창=16", "sql=28", "result=18", "database=22"], 18, 19, 19, 5, 16, 222, 254, 220, 10), // 팔레트 +1 테이블 편집 켜기·끄기 · 도구 ▸ 외부 에이전트 연결 +1(agent-cli 2026-11-22) · 도구 ▸ 「AI 설정…」 한 줄로(연결 도우미·외부 에이전트 연결 메뉴 뺌, 항목·SQL 탭 −1, 팔레트 +1, ai-settings-one-place) · 도구 ▸ 「데이터 비교…」 +1(항목·SQL 탭·팔레트) · SQL ▸ 「위키에 등록…」 +1(항목·sql·SQL 탭·팔레트, aiTuning) · SQL ▸ 「SQL 파일로 자동 등록…」 +1(항목·sql·SQL 탭·팔레트, aiTuning) · SQL ▸ 「내 위키 쿼리…」 +1(항목·sql·SQL 탭·팔레트, aiTuning)
        ["R3"] = new(PrdMatrix.FeaturesJson(["myBatisDev"]), 235, 10, ["view/도구 창=17", "sql=30", "result=17"], 17, 17, 17, 5, 17, 211, 252, 217, 10), // 팔레트 +1 테이블 편집 켜기·끄기 · 도구 ▸ 외부 에이전트 연결 +1(agent-cli 2026-11-22) · 도구 ▸ 「AI 설정…」 한 줄로(연결 도우미·외부 에이전트 연결 메뉴 뺌, 항목·SQL 탭 −1, 팔레트 +1, ai-settings-one-place) · 도구 ▸ 「데이터 비교…」 +1(항목·SQL 탭·팔레트) · SQL ▸ 「위키에 등록…」 +1(항목·sql·SQL 탭·팔레트, aiTuning) · SQL ▸ 「SQL 파일로 자동 등록…」 +1(항목·sql·SQL 탭·팔레트, aiTuning) · SQL ▸ 「내 위키 쿼리…」 +1(항목·sql·SQL 탭·팔레트, aiTuning)
        ["R4"] = new(PrdMatrix.FeaturesJson(["tuner"]), 258, 11, ["sql=27", "result=16", "database=20", "monitor=21", "tuning=24"], 16, 21, 21, 5, 14, 218, 271, 240, 11), // SG-1 데이터베이스 ▸ 통계 수집 +1, 팔레트 +2 · 도구 ▸ 외부 에이전트 연결 +1(agent-cli 2026-11-22) · 도구 ▸ 「AI 설정…」 한 줄로(연결 도우미·외부 에이전트 연결 메뉴 뺌, 항목·SQL 탭 −1, 팔레트 +1, ai-settings-one-place) · 도구 ▸ 「데이터 비교…」 +1(항목·SQL 탭·팔레트) · SQL ▸ 「위키에 등록…」 +1(항목·sql·SQL 탭·팔레트, aiTuning) · SQL ▸ 「SQL 파일로 자동 등록…」 +1(항목·sql·SQL 탭·팔레트, aiTuning) · SQL ▸ 「내 위키 쿼리…」 +1(항목·sql·SQL 탭·팔레트, aiTuning)
        ["R5"] = new(PrdMatrix.FeaturesJson(["dba"]), 282, 11, ["view/도구 창=16", "sql=28", "result=18", "database=25", "monitor=21", "tuning=21"], 18, 21, 21, 5, 16, 239, 294, 257, 11), // 팔레트 +1 테이블 편집 켜기·끄기 · SG-1 데이터베이스 ▸ 통계 수집 +1, 팔레트 +2 · 도구 ▸ 외부 에이전트 연결 +1(agent-cli 2026-11-22) · 도구 ▸ 「AI 설정…」 한 줄로(연결 도우미·외부 에이전트 연결 메뉴 뺌, 항목·SQL 탭 −1, 팔레트 +1, ai-settings-one-place) · 도구 ▸ 「데이터 비교…」 +1(항목·SQL 탭·팔레트) · SQL ▸ 「위키에 등록…」 +1(항목·sql·SQL 탭·팔레트, aiTuning) · SQL ▸ 「SQL 파일로 자동 등록…」 +1(항목·sql·SQL 탭·팔레트, aiTuning) · SQL ▸ 「내 위키 쿼리…」 +1(항목·sql·SQL 탭·팔레트, aiTuning)
        ["R6"] = new(PrdMatrix.FeaturesJson(["viewer"]), 191, 9, ["sql=22", "result=16"], 16, 14, 16, 5, 12, 177, 202, 184, 9), // + 팔레트 「AI 설정…」(oranda.ai.settings.open, ai-settings-one-place) · 도구 ▸ 「데이터 비교…」 +1(항목·SQL 탭·팔레트)
        ["R1+R4"] = new(PrdMatrix.FeaturesJson(["sqlDev", "tuner"]), 282, 11, ["view/도구 창=16", "sql=28", "result=18", "database=23", "monitor=21", "tuning=24"], 18, 21, 21, 5, 16, 240, 296, 258, 11), // 팔레트 +1 테이블 편집 켜기·끄기 · SG-1 데이터베이스 ▸ 통계 수집 +1, 팔레트 +2 · 도구 ▸ 외부 에이전트 연결 +1(agent-cli 2026-11-22) · 도구 ▸ 「AI 설정…」 한 줄로(연결 도우미·외부 에이전트 연결 메뉴 뺌, 항목·SQL 탭 −1, 팔레트 +1, ai-settings-one-place) · 도구 ▸ 「데이터 비교…」 +1(항목·SQL 탭·팔레트) · SQL ▸ 「위키에 등록…」 +1(항목·sql·SQL 탭·팔레트, aiTuning) · SQL ▸ 「SQL 파일로 자동 등록…」 +1(항목·sql·SQL 탭·팔레트, aiTuning) · SQL ▸ 「내 위키 쿼리…」 +1(항목·sql·SQL 탭·팔레트, aiTuning)
        // AI 튜닝 기본 켬(2026-10-29): 조회 전용(R6)·Role 0개를 뺀 구성은 툴바 AI 단추 1·튜닝 메뉴 「AI 튜닝」 1·보기 > 도구 창 ▸ AI 대화 토글 1(항목 +2, 툴바 +1, 도구 창 등록 +1, 팔레트 +5).
        // TSK-14-17: SQL 모니터 기능이 있는 구성(all-features·R4·R5·R1+R4)은 튜닝 메뉴 「튜닝 추천」 한 줄이 늘었다(항목·tuning·SQL 탭·팔레트 +1).
        // 실행하고 실제 계획(oranda.plan.runActual): 툴바 +1·튜닝 메뉴 +1(튜닝 메뉴가 없는 R6·roles-empty 는 항목 그대로)·팔레트 +1.
        // 작업 공간 저장 단추(2026-10-30): 모든 구성의 툴바 「저장」 옆에 1개(툴바 +1).
        // 도움말 「사용자 문서」(oranda.help.docs, F1, 2026-11-04): 모든 구성의 항목·SQL 탭·팔레트 +1.
        // 결과 그리드 정렬 명령 3(오름차순·내림차순·정렬 해제, 열 ▸ 하위 메뉴)과 열 필터 켜기/끄기(메뉴 없음): 모든 구성의 항목·SQL 탭 +3, 팔레트 +4.
        // 복사 형식 ▸ 「줄 단위 IN 목록으로 복사」: 모든 구성의 항목·SQL 탭·팔레트 +1.
        // 드라이버 설정 열기(oranda.settings.openDrivers, 메뉴 없음, DU2): 모든 구성의 팔레트 +1.
        // 데이터 복사(EXP-04): 도구 ▸ 「데이터 복사…」·스키마 표 오른쪽 클릭 「데이터 복사에 추가」: 모든 구성의 항목·SQL 탭·팔레트 +2, database 한 단계 +1(database 가 15줄을 넘는 구성).
        // 메타데이터 캐시 초기화(oranda.schema.resetMetadataCache, MC1): 스키마 브라우저 오른쪽 클릭 1줄 — 모든 구성의 항목·SQL 탭·팔레트 +1, database 한 단계 +1(database 가 15줄을 넘는 구성).
        // 명세+본문 컴파일(oranda.plsql.compileSpecAndBody, PKG1): SQL > PL/SQL ▸ 한 줄 — PL/SQL 편집기가 있는 구성(all-features·R2·R4·R5·R1+R4)의 항목·팔레트 +1.
        // 원복 스크립트 열기·원복 실행(oranda.rollback.openScript·runScript, 메뉴 없음, 되돌리기 지점 RB-43): 모든 구성의 팔레트 +2.
        // 파일 ▸ 작업 공간 ▸ 「작업 공간 열기·저장(앱 저장 폴더)…」(2026-12-18): 모든 구성의 항목·SQL 탭·팔레트 +2. 고칠 테이블 고르기(oranda.grid.edit.chooseTargetTable)를 뺐다: 그리드 편집이 있는 구성의 팔레트 −1.
        // 이 실행 전과 비교(oranda.rollback.compare, 메뉴 없음, 되돌리기 지점 RB-32): 모든 구성의 팔레트 +1.
        // 이 행 상태로 되돌리기(oranda.grid.flashback.restoreRow, fb-w1): 결과 ▸ 플래시백 ▸ 한 줄 — 플래시백이 있는 구성(all-features·none·R1·R2·R5·R1+R4)의 항목·SQL 탭·팔레트 +1.
        // 반영 묶음(oranda.view.changeBundle·oranda.panel.changeBundle, 2026-11-17 te-bundle T9): 도구 ▸ 「반영 묶음」 1 + 보기 > 도구 창 ▸ 토글 1 — changeBundle 이 켜진 구성(all-features·none·R1·R2·R3·R5·R1+R4)의 항목 +2·도구 창 등록·SQL 탭·팔레트 +1, 보기 > 도구 창 ▸ +1(R2·R5·R1+R4 는 16줄이 되어 15넘음 +1).
        // 새 테이블(oranda.schema.newTable·newTableLike, 테이블 편집기 T8): 스키마 브라우저 오른쪽 클릭 「새 테이블 ▸」 하위 메뉴 2줄 — 테이블 편집기 기능(tableEditor)이 켜진 구성(all-features·none·R1·R2·R3·R5·R1+R4, 튜너·조회 전용·Role 0개는 끔)의 항목·SQL 탭·팔레트 +2, database 한 단계 +1(하위 메뉴 한 줄, database 가 15줄을 넘는 구성).
        // AI 연결 도우미(oranda.ai.setup.open, ai-onboard-1123): 도구 ▸ 「AI 연결 도우미…」 — 공통(aiTuning 과 무관)이라 모든 구성의 항목·SQL 탭·팔레트 +1.
        // 도움말 「다른 버전 설치…」(oranda.help.installVersion): 모든 구성의 항목·SQL 탭·팔레트 +1.
        // 만들던 새 테이블(oranda.schema.resumeNewTable, T16d 작업 저장): 「새 테이블 ▸」 안 한 줄 — tableEditor 가 켜진 구성의 항목·SQL 탭·팔레트 +1(database 한 단계 그대로).
        ["roles-empty"] = new(PrdMatrix.FeaturesJson([]), 184, 9, ["sql=22"], 12, 16, 16, 5, 11, 173, 195, 176, 9), // + 팔레트 「AI 설정…」(oranda.ai.settings.open, ai-settings-one-place) · 도구 ▸ 「데이터 비교…」 +1(항목·SQL 탭·팔레트)
    };

    /// <summary>조사(413a33d) 뒤 모든 구성에 더해진 메뉴 줄: 보기 &gt; 도구 창 ▸ 「세션」 토글(TSK-14-04) 1, 도움말 「새 기능(릴리스 노트)」 1, 도움말 「사용자 문서」 1,
    /// 결과 &gt; 열 ▸ 「오름차순 정렬」·「내림차순 정렬」·「정렬 해제」 3(열 필터를 끈 결과의 머리글 오른쪽 클릭 정렬),
    /// 결과 &gt; 복사 형식 ▸ 「줄 단위 IN 목록으로 복사」 1, 도구 ▸ 「데이터 복사…」 1, 스키마 표 오른쪽 클릭 「데이터 복사에 추가」 1, 스키마 브라우저 오른쪽 클릭 「메타데이터 캐시 초기화」 1.</summary>
    private const int AddedSinceSurvey = 15; // + 도구 ▸ 「데이터 비교…」(공통) + 도구 ▸ 「AI 연결 도우미…」(공통, ai-onboard-1123) + 도움말 「다른 버전 설치…」(oranda.help.installVersion, 공통) + 파일 ▸ 작업 공간 ▸ 「작업 공간 열기·저장(앱 저장 폴더)…」 2(공통, 2026-12-18)

    /// <summary>AI 튜닝(aiTuning)이 켜진 구성이 더하는 메뉴 줄: 튜닝 메뉴 「AI 튜닝」 1, 보기 &gt; 도구 창 ▸ 「AI 대화」 토글 1, SQL 메뉴 「위키에 등록…」·「SQL 파일로 자동 등록…」·「업무 관리…」·「내 위키 쿼리…」 4.</summary>
    private const int AiMenuItems = 6; // + SQL ▸ 「내 위키 쿼리…」(oranda.ai.wikiMyQueries, 2d). + SQL ▸ 「업무 관리…」(oranda.ai.wikiAreas). + SQL ▸ 「위키에 등록…」(oranda.ai.wikiRegister)·「SQL 파일로 자동 등록…」(oranda.ai.wikiAutoRegister, 위키 쿼리 등록 2026-12-15). 도구 ▸ 외부 에이전트 연결…(agent-cli 2026-11-22)은 메뉴에서 뺐다 — 설정 「AI」 탭의 「연결…」(ai-settings-one-place 2026-11-24)

    /// <summary>테이블 편집기(tableEditor)가 켜진 구성이 더하는 메뉴 줄: 스키마 브라우저 오른쪽 클릭 「새 테이블 ▸」 의 「새 테이블…」·「이 구조로 새 테이블…」 2(T8)·「만들던 새 테이블…」 1(T16d).</summary>
    private const int TableEditorMenuItems = 3;

    /// <summary>보기 메뉴에서 자리를 뺀 명령(「도구 창 ▸」 토글과 같은 창, UX-05).</summary>
    private static readonly string[] ViewDuplicates =
        ["oranda.view.outline", "oranda.view.output", "oranda.view.messages", "oranda.view.plan", "oranda.view.rowView", "oranda.view.compileErrors", "oranda.view.templates"];

    /// <summary>Role 과 관계없는 공통 메뉴(PRD 13.3 묶음 대상).</summary>
    private static readonly string[] CommonMenus = ["edit", "file", "result"];

    public static IEnumerable<object[]> ConfigNames() => Configs.Keys.Select(k => new object[] { k });

    private static async Task<T> WithApp<T>(string name, Func<RoleApp, Task<T>> body)
    {
        var dir = RoleApp.NewDir();
        try
        {
            using var app = new RoleApp(dir, Configs[name].Json);
            await RoleApp.SettleAsync();
            return await body(app);
        }
        finally
        {
            RoleApp.DeleteDir(dir);
        }
    }

    private static MenuNode TopOf(RoleApp app, IReadOnlyList<MenuNode> bar, string id) =>
        bar.Single(b => b.Title == app.Get<ShellController>().Text.Lookup($"Menu.{id}"));

    [Theory]
    [MemberData(nameof(ConfigNames))]
    public Task Every_configuration_has_the_recounted_numbers(string name) => HeadlessHost.Run(async () =>
    {
        var want = Configs[name];
        var got = await WithApp(name, UxWidth.MeasureAsync);
        output.WriteLine(got.Row(name));

        Assert.Equal(want.Items, got.TotalItems);
        Assert.Equal(want.Top, got.TopMenus);
        Assert.Equal(want.Wide, got.WideMenus);
        Assert.Equal(want.Grid, got.GridLines);
        Assert.Equal(want.Toolbar, got.ToolbarShown);
        Assert.Equal(want.ToolbarPending, got.ToolbarShownPending);
        Assert.Equal(want.Tools, got.ToolsVisibleWithSqlTab);
        Assert.Equal(want.Registered, got.ToolsRegistered);
        Assert.Equal(want.SqlTab, got.SqlTabVisibleItems);
        Assert.Equal(want.Palette, got.PaletteCommands);
    });

    /// <summary>
    /// 지금 모든 기능의 15줄 넘는 메뉴는 6 — 기존 4(sql·database·monitor·tuning)에 보기 &gt; 도구 창 ▸ 17줄(세션 창 TSK-14-04 가 토글 한 줄을 더함)과
    /// 결과 18줄(정렬 3항목이 최상위로 올라옴, D-043)이 더해졌다. PRD 13.5 목표도 이 6 을 받아들여 「6 이하」 로 고쳤다(2026-10-28 TSK-14-19 에서 5, 2026-11-05 사용자 결정으로 6).
    /// </summary>
    private const int AllFeaturesWideLimit = 6;

    /// <summary>결과 메뉴와 그리드 오른쪽 클릭의 한 단계 줄 수 상한(D-043, 2026-11-05 사용자 결정). 편집·파일은 <see cref="UxWidth.WideLimit"/> 그대로.</summary>
    private const int ResultGridLineLimit = 18;

    /// <summary>PRD 13.5·D-023·D-043 목표: 15줄 넘는 메뉴 모든 기능 6 이하·R1 2 이하·R6 2 이하, 편집·파일 각 15 이하, 결과·그리드 오른쪽 클릭 각 18 이하, 보기 7 이하, 최상위 메뉴 수는 조사 이하.</summary>
    [Theory]
    [MemberData(nameof(ConfigNames))]
    public Task Prd_13_5_width_targets_hold(string name) => HeadlessHost.Run(async () =>
    {
        var got = await WithApp(name, UxWidth.MeasureAsync);
        var limit = name switch
        {
            "all-features" => AllFeaturesWideLimit,
            "none(default-R1)" or "R1" => 2,
            "R6" => 2,
            _ => int.MaxValue,
        };
        Assert.True(got.WideMenus.Count <= limit, $"{name}: {string.Join(", ", got.WideMenus)}");
        foreach (var id in CommonMenus)
        {
            Assert.True(got.TopLines[id] <= (id == "result" ? ResultGridLineLimit : UxWidth.WideLimit), $"{name} {id}={got.TopLines[id]}");
        }

        Assert.True(got.GridLines <= ResultGridLineLimit, $"{name} grid={got.GridLines}");
        Assert.True(got.TopLines["view"] <= 7, $"{name} view={got.TopLines["view"]}");
        Assert.True(got.TopMenus <= Configs[name].SurveyTop);
        Assert.DoesNotContain(got.WideMenus, w => w.StartsWith("edit", StringComparison.Ordinal) || w.StartsWith("file", StringComparison.Ordinal));
    });

    /// <summary>
    /// 메뉴 항목 총수 차이 = 뺀 중복(보기 7쌍 중 그 구성에 있는 것·도구 메뉴 템플릿 1·보기 레이아웃 초기화 1) − 더한 PL/SQL ▸(그 구성에 있는 것)(PRD 13.5),
    /// 거기에 조사 뒤에 더한 줄(<see cref="AddedSinceSurvey"/>)을 더한다.
    /// </summary>
    [Theory]
    [MemberData(nameof(ConfigNames))]
    public Task Total_item_difference_is_only_the_removed_duplicates_and_the_added_plsql_submenu(string name) => HeadlessHost.Run(async () =>
    {
        var (items, dups, plsql, ai) = await WithApp(name, async app =>
        {
            var bar = UxWidth.MenuBar(app);
            var registry = app.Get<ICommandRegistry>();
            var dupCount = ViewDuplicates.Count(id => registry.Find(id) is not null);
            var templates = registry.Find("oranda.view.templates") is not null ? 1 : 0;
            var reset = registry.Find("oranda.view.resetLayout") is not null ? 1 : 0;
            var recommend = registry.Find("oranda.tuning.recommend") is not null ? 1 : 0; // TSK-14-17 튜닝 메뉴 「튜닝 추천」(SQL 모니터 기능이 있는 구성만)
            recommend += registry.Find("oranda.view.changeBundle") is not null ? 2 : 0; // 반영 묶음: 도구 ▸ 「반영 묶음」·보기 > 도구 창 ▸ 토글(changeBundle 이 있는 구성만, 조사 뒤 추가 2026-11-17)
            recommend += registry.Find("oranda.grid.flashback.restoreRow") is not null ? 1 : 0; // fb-w1 결과 ▸ 플래시백 ▸ 「이 행 상태로 되돌리기…」(플래시백이 있는 구성만, 조사 뒤 추가)
            recommend += registry.Find("oranda.schema.gatherStats") is not null ? 1 : 0; // SG-1 스키마 「통계 수집…」(데이터베이스 메뉴에도 비침, 조사 뒤 추가 2026-11-21)
            var sql = TopOf(app, bar, "sql");
            var sub = sql.Children.SingleOrDefault(c => c.Kind == MenuNodeKind.Submenu && c.Key == "Menu.sql.plsql");
            await Task.CompletedTask;
            return (bar.Sum(b => UxWidth.Items(b.Children)) - recommend, dupCount + templates + reset, sub is null ? 0 : UxWidth.Items(sub.Children), (app.Gate.IsEnabled("aiTuning") ? AiMenuItems : 0) + (app.Gate.IsEnabled("tableEditor") ? TableEditorMenuItems : 0));
        });

        output.WriteLine($"{name}: 조사 {Configs[name].Survey} − 중복 {dups} + PL/SQL {plsql} + 추가 {AddedSinceSurvey} = {Configs[name].Survey - dups + plsql + AddedSinceSurvey + ai}, 지금 {items}");
        Assert.Equal(Configs[name].Survey - dups + plsql + AddedSinceSurvey + ai, items);
        if (name is "all-features" or "R2" or "R5")
        {
            Assert.Equal(9, dups);
            Assert.Equal(5, plsql); // 컴파일·명세+본문 컴파일(PKG1)·실행 | 명세/본문 전환·서버 차이
        }
    });

    /// <summary>
    /// 개발 빌드(Debug)는 확장 시험 창(DevBuildOnly)이 보기 &gt; 도구 창 ▸ 에 한 줄 더 있어 그 하위 메뉴가 17줄이다(게시본 16). 게시본에는 없다(결과서 「차이 이유」).
    /// </summary>
    [Fact]
    public Task Dev_build_adds_only_the_extension_test_toggle() => HeadlessHost.Run(async () =>
    {
        var (release, dev, devPanels) = await WithApp("all-features", async app =>
        {
            await Task.CompletedTask;
            var ids = MenuModelBuilder.TopMenus.ToList();
            var r = UxWidth.MenuBar(app);
            var d = UxWidth.MenuBar(app, devBuild: true);
            return (UxWidth.Wide(r, ids), UxWidth.Wide(d, ids), app.Get<IToolPanelRegistry>().Panels.Where(p => p.DevBuildOnly).Select(p => p.Id).ToList());
        });

        Assert.Equal(["oranda.panel.extensionTest"], devPanels);
        Assert.Equal(release.Count, dev.Count);
        Assert.Contains(release, w => w == "view/도구 창=18"); // + 반영 묶음 토글(2026-11-17)
        Assert.Contains(dev, w => w == "view/도구 창=19");
    });

    /// <summary>설정 「기능」 탭 첫 화면 입력 칸(라디오·확인란·단추·고급 머리 토글): 조사 33 → 10 이하(PRD 13.5).</summary>
    [Theory]
    [InlineData("all-features", 8)]
    [InlineData("none(default-R1)", 8)]
    [InlineData("R1", 8)]
    [InlineData("R4", 9)]
    [InlineData("R6", 8)]
    [InlineData("R1+R4", 10)] // 맞지 않는 조합 → 「지금 조합」 라디오 + 팩 링크
    [InlineData("roles-empty", 9)]
    public Task Features_tab_opens_with_ten_or_fewer_inputs(string name, int expected) => HeadlessHost.Run(async () =>
    {
        var count = await WithApp(name, async app =>
        {
            Assert.True(await app.Get<ICommandRegistry>().ExecuteAsync(FeatureCommandIds.Roles, app.Get<ContextKeyService>()));
            var window = Assert.IsType<SettingsWindow>(app.Get<ShellController>().LastWindow);
            try
            {
                await RoleApp.SettleAsync();
                window.UpdateLayout();
                await RoleApp.SettleAsync();
                var view = window.GetVisualDescendants().OfType<FeatureSettingsView>().Single();
                return view.GetVisualDescendants().OfType<Control>()
                    .Where(c => c is RadioButton or CheckBox or Button or ToggleButton && c.IsEffectivelyVisible && !c.GetVisualAncestors().OfType<ScrollBar>().Any())
                    .Distinct()
                    .Count();
            }
            finally
            {
                window.Close();
            }
        });

        output.WriteLine($"{name}: 기능 탭 첫 화면 입력 칸 {count}");
        Assert.True(count <= 10, $"{name}: {count}");
        Assert.Equal(expected, count);
    });
}
