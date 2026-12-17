using Oranda.App.Features.Ai.Assistant.Search;
using Oranda.App.Features.Ai.Assistant.Settings;
using Oranda.App.Tests.Shell;
using Oranda.Core.Ai.Manual;
using Oranda.Core.Shell;
using Xunit.Abstractions;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 실제 말투로 부탁했을 때 <c>search_oranda</c> 가 맞는 명령·설정·도움말 쪽을 그 종류의 앞 다섯 안에 내는가(설계 2026-12-16 ai-menu-help §4.3).
/// <para>
/// 말은 명령 제목만 보고 쓴 것이다. 실패한다고 말이나 기대를 고치지 않고, 말을 설명표의 <c>words</c> 에 그대로 옮기지도 않는다:
/// 그러면 이 시험은 아무것도 증명하지 않는다. 찾기(<see cref="TextSearchIndex{T}"/>)나 그 항목의 설명이 일반적으로 나아질 때만 고친다.
/// </para>
/// </summary>
public sealed class AssistantPhraseTests(ITestOutputHelper output)
{
    private const int Top = 5;

    /// <summary>
    /// 처음부터 4~5번째였던 말. 관계없는 명령의 글 하나만 고쳐도 다섯 밖으로 밀리므로 <c>search_oranda</c> 가 기본으로 내는 여덟 안이면 된다.
    /// 다른 말이 깨졌을 때 여기에 더하지 않는다: 다섯 안에 들게 찾기나 설명을 고친다.
    /// </summary>
    private static readonly string[] UpToEight =
        ["이번에 뭐가 바뀌었어", "단축키 바꾸고 싶어", "실행 계획 먼저 보고 싶어", "접속 정보 새로 등록할래", "AI 챗은 어떻게 써?", "설치하려면 뭐가 필요해?"];

    private static readonly Lazy<AssistantCatalog> Catalog = new(() => new AssistantCatalog(
        ShellTestHelpers.CreateCommandRegistry().Commands, ToolWindows));

    private static IReadOnlyList<ToolPanelDefinition> ToolWindows =>
        [.. ShellTestHelpers.AppContributions.Panels.Where(p => p is { Kind: ToolPanelKind.Tool, DevBuildOnly: false })];

    /// <summary>말 → 받아들이는 명령·도구 창 id(쉼표로 나눈다).</summary>
    public static readonly TheoryData<string, string> Commands = new()
    {
        { "락 걸린 거 보고 싶어", "oranda.monitor.locks" },
        { "누가 락 잡고 있는지 보여줘", "oranda.monitor.locks, oranda.monitor.blockingTree" },
        { "지금 접속해 있는 세션들 보여줘", "oranda.monitor.sessions" },
        { "DB 에서 제일 무거운 쿼리 좀 보자", "oranda.monitor.sql" },
        { "새 쿼리 창 하나 열어줘", "oranda.file.newSqlEditor" },
        { "아까 닫은 탭 다시 살려줘", "oranda.file.reopenClosed" },
        { "전에 실행했던 쿼리 어디서 봐", "oranda.view.history, oranda.panel.history" },
        { "화면 어둡게 해줘", "oranda.view.themeDark" },
        { "글씨가 너무 작아", "oranda.view.zoomIn" },
        { "창 배치가 엉망이 됐어 원래대로 돌려줘", "oranda.view.resetLayout" },
        { "쿼리 예쁘게 정렬해줘", "oranda.format.document, oranda.format.statement" },
        { "실행 계획 먼저 보고 싶어", "oranda.plan.explain" },
        { "이 쿼리 왜 느린지 튜닝 좀 해줘", "oranda.ai.tune, oranda.ai.tuneStatement, oranda.tuning.assistant" },
        { "결과 엑셀로 뽑아줘", "oranda.grid.exportExcel" },
        { "조회한 거 인서트문으로 복사하고 싶어", "oranda.grid.copyAsInsert" },
        { "전체 몇 건인지 세어줘", "oranda.grid.countRows" },
        { "테이블 정의서 만들어줘", "oranda.tools.tableSpec, oranda.schema.tableSpec" },
        { "엑셀 파일을 테이블에 넣고 싶어", "oranda.tools.import" },
        { "단축키 바꾸고 싶어", "oranda.tools.keymap" },
        { "토드 말고 오렌지 단축키로 쓰고 싶어", "oranda.tools.keymapPreset.orange5" },
        { "접속 정보 새로 등록할래", "oranda.conn.manage" },
        { "비밀번호 바꿔야 해", "oranda.conn.changePassword" },
        { "테이블 만들려고 하는데", "oranda.schema.newTable" },
        { "지운 테이블 살릴 수 있어?", "oranda.schema.recyclebinFlashback" },
        { "깨진 패키지들 한꺼번에 컴파일", "oranda.schema.compileInvalid" },
        { "통계 정보 새로 떠줘", "oranda.schema.gatherStats, oranda.tuning.gatherStats" },
        { "인덱스 뭐 만들면 좋을지 알려줘", "oranda.tuning.indexCandidates, oranda.tuning.recommend" },
        { "MyBatis 로그에서 쿼리 뽑아줘", "oranda.edit.pasteMyBatisLog" },
        { "매퍼 xml 폴더 열어줘", "oranda.mybatis.openFolder" },
        { "내가 위키에 올린 쿼리들 보여줘", "oranda.ai.wikiMyQueries" },
        { "이 쿼리 위키에 올려줘", "oranda.ai.wikiRegister" },
        { "최신 버전인지 확인해줘", "oranda.help.checkUpdate" },
        { "이번에 뭐가 바뀌었어", "oranda.help.releaseNotes" },
        { "아까 수정한 데이터 기록 보여줘", "oranda.view.changeJournal, oranda.panel.changeJournal" },
        { "10분 전 값이 뭐였는지 보고 싶어", "oranda.grid.flashback.asOf" },
        { "바인드 변수 넣는 창 띄워줘", "oranda.exec.bindVariables, oranda.panel.binds" },
        { "왼쪽 테이블 목록 창이 사라졌어", "oranda.panel.schemaBrowser" },
        { "DBMS_OUTPUT 결과 나오는 창", "oranda.view.output, oranda.panel.output" },
        { "돌고 있는 쿼리 멈춰줘", "oranda.exec.cancel" },
        { "주석으로 바꿔줘", "oranda.edit.toggleLineComment, oranda.edit.commentLines" },
        { "편집기 화면 반으로 나눠줘", "oranda.window.splitRight, oranda.window.splitDown" },
        { "다른 DB 로 바꿔서 실행하고 싶어", "oranda.conn.switchSession" },
        { "환경설정 열어", "oranda.tools.settings" },
        { "폰트 설정창 실행", "oranda.tools.settings" },
        { "테이블 DDL 보여줘", "oranda.schema.showDdl, oranda.db.ddlExtract" },
        { "open the lock monitor", "oranda.monitor.locks" },
        { "export to excel", "oranda.grid.exportExcel" },
    };

    /// <summary>말 → 설정 키.</summary>
    public static readonly TheoryData<string, string> Settings = new()
    {
        { "편집기 글꼴 바꿔줘", "editor.fontFamily" },
        { "폰트 설정창 실행", "editor.fontFamily" },
        { "편집기 글자 16 으로 키워줘", "editor.fontSize" },
        { "탭 누르면 두 칸만 들어가게 해줘", "editor.tabSize" },
        { "한 번에 500건씩 가져오게 해줘", "grid.pageSize" },
        { "결과 표 글씨 크게", "grid.fontSize" },
        { "다크 모드로 바꿔줘", "ui.theme" },
        { "영어로 바꿔줘", "ui.language" },
        { "화면 전체를 125% 로 키워줘", "ui.uiScale" },
        { "고대비로 해줘", "ui.highContrast" },
        { "실행 이력 그만 남겨", "history.enabled" },
        { "이력에 바인드 값은 저장하지 마", "history.saveBindValues" },
        { "이력을 1년 치 보관하고 싶어", "history.maxAgeDays" },
        { "앱 켤 때 지난번 탭들 다시 열어줘", "workspace.restoreOnStartup" },
        { "자동 저장 간격 줄여줘", "workspace.autosaveSeconds" },
        { "작업 공간마다 세션 따로 쓰고 싶어", "workspace.sessionPerWorkspace" },
        { "시작할 때 업데이트 확인하지 마", "update.checkOnStartup" },
        { "업데이트 자동으로 받지 마", "update.autoDownload" },
        { "결과에 메모리 좀 더 쓰게 해줘", "grid.memoryLimitMb" },
        { "주황색 밑줄 좀 안 나오게 해줘", "editor.lintEnabled" }, // 빨간 줄은 문법 오류라 끄는 설정이 없다
        { "원복 스크립트 한 달 보관", "rollback.retentionDays" },
        { "코드값 이름 보이는 거 꺼줘", "grid.codeLookupEnabled" },
        { "테이블 한 번 클릭할 때 미리보기 안 뜨게", "schemaBrowser.singleClickPreview" },
    };

    /// <summary>말 → 도움말 쪽.</summary>
    public static readonly TheoryData<string, string> Manual = new()
    {
        { "처음 접속은 어떻게 해?", "connect/first-connection" },
        { "설치하려면 뭐가 필요해?", "install/prerequisites" },
        { "실행 계획 보는 법 알려줘", "plan/execution-plan" },
        { "그리드에서 값 고치는 방법", "run/grid-edit" },
        { "잘못 커밋한 거 되돌리는 방법", "run/undo-guide" },
        { "실제 실행 계획이랑 예상 계획이 뭐가 달라?", "plan/execution-plan" },
        { "두 DB 데이터 비교는 어떻게 해?", "transfer/data-compare" },
        { "다른 DB 로 테이블 복사하는 방법", "transfer/data-copy" },
        { "MyBatis 매퍼 어떻게 편집해?", "editor/mybatis" },
        { "락 걸렸을 때 푸는 방법", "tools/monitor" },
        { "단축키 목록 어디 있어?", "settings/shortcuts" },
        { "자동 커밋 켜면 어떻게 돼?", "run/execute" },
        { "AI 챗은 어떻게 써?", "ai/chat" },
        { "접속이 안 될 때 확인할 것", "connect/first-connection, help/troubleshooting" },
        { "에러 로그 파일 어디 있어", "help/troubleshooting" },
    };

    [Theory]
    [MemberData(nameof(Commands))]
    public void A_phrase_finds_the_command(string phrase, string accepted) =>
        Check(phrase, accepted, Catalog.Value.Commands(phrase, int.MaxValue).Select(c => c.Id));

    [Theory]
    [MemberData(nameof(Settings))]
    public void A_phrase_finds_the_setting(string phrase, string accepted) =>
        Check(phrase, accepted, AssistantCatalog.Settings(phrase, int.MaxValue).Select(s => s.Key));

    [Theory]
    [MemberData(nameof(Manual))]
    public void A_phrase_finds_the_manual_page(string phrase, string accepted) =>
        Check(phrase, accepted, AssistantCatalog.Manual(phrase, int.MaxValue).Select(s => s.Page));

    /// <summary>줄이 말없이 빠지지 않고, 기대하는 명령·설정·쪽이 앱에 있다.</summary>
    [Fact]
    public void Every_row_is_here_and_names_something_that_exists()
    {
        Assert.Equal((47, 23, 15), (Commands.Count, Settings.Count, Manual.Count));
        Assert.Empty(UpToEight.Except(new[] { Commands, Settings, Manual }.SelectMany(rows => rows.Select(r => (string)r[0]))));
        var commands = ShellTestHelpers.CreateCommandRegistry().Commands.Select(c => c.Id).Concat(ToolWindows.Select(p => p.Id)).ToHashSet(StringComparer.Ordinal);
        Assert.Empty(Expected(Commands).Where(id => !commands.Contains(id)));
        Assert.Empty(Expected(Settings).Where(key => SettingCatalog.Find(key) is null));
        Assert.Empty(Expected(Manual).Where(page => ManualLibrary.FindPage(page) is null));
    }

    private static IEnumerable<string> Expected(TheoryData<string, string> rows) => rows.SelectMany(r => Split((string)r[1]));

    private static string[] Split(string accepted) => accepted.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private void Check(string phrase, string accepted, IEnumerable<string> found)
    {
        var all = found.ToList();
        var wanted = Split(accepted);
        var top = UpToEight.Contains(phrase) ? 8 : Top;
        var rank = all.FindIndex(wanted.Contains) + 1;
        output.WriteLine($"RANK {rank} | {phrase} | {accepted} | {string.Join(", ", all.Take(top))}");
        Assert.True(rank > 0 && rank <= top, $"「{phrase}」: {accepted} 이(가) {(rank == 0 ? "없다" : rank + "번째다")}. 앞 {top}개: {string.Join(", ", all.Take(top))}");
    }
}
