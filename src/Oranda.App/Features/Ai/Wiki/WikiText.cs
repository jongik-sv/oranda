using System.Globalization;
using Oranda.App.Features.Localization;
using Oranda.Core.Ai.Wiki;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>
/// 위키 연결 화면(칩·메뉴·확인 창·대화 안내)이 코드에서 만드는 글. 바인딩으로 보이므로 <see cref="LiteralTranslator"/> 가 바꾸지 않는다:
/// 영어 화면이면 문구 표(literals-en.json)의 영어를 쓴다. 이름이 들어가는 글은 <c>{0}</c> 자리가 있는 틀을 표에 둔다.
/// </summary>
public static class WikiText
{
    public const string ChipNone = "위키 ▾";
    public const string ChipActive = "위키: {0} ▾";
    public const string ChipTip = "질문을 붙인 위키로 보냅니다(위키 고르기·붙이기)";
    public const string OnlyClaudeCode = "위키는 Claude Code 에서만 쓸 수 있습니다";
    public const string OnlyClaudeCodeWithTarget = "위키는 Claude Code 에서만 쓸 수 있습니다 (지금 대상: {0})";
    public const string NotInstalled = "이 빌드에는 위키 연결이 없습니다.";
    public const string MenuNone = "위키 없이";
    public const string MenuAttach = "위키 붙이기…";
    public const string MenuSwitchMode = "방식 바꾸기…";
    public const string MenuRename = "이름 바꾸기…";
    public const string MenuRemove = "이 위키 지우기";
    public const string ModeSkill = "① 스킬 /{0}";
    public const string ModeIndex = "② index.md";
    public const string AreaFromFolder = "폴더의 SQL 로 업무 「{0}」 의 개인 위키를 만들었습니다({1}). 자동 등록 창에서 「시작」 을 누르면 쿼리를 채워 넣습니다.";
    public const string NothingToAttach = "이 폴더에는 SQL 스킬(.claude/skills · .agents/skills)도 index.md 도 없어 붙이지 않았습니다.";
    public const string SkillHint = "SQL 스킬 예: 위키 폴더에 `.claude/skills/sql/SKILL.md` 를 두고, 맨 위에 `name: sql` · `description: 질문을 SQL 로 바꾼다` 를 적은 뒤 「질문을 위키로 풀어 맨 끝에 sql 코드 블록 하나로 적는다」 는 절차를 씁니다. 또는 위키 맨 위에 모든 페이지를 잇는 `index.md` 를 둡니다.";
    public const string CodexOnly = "이 폴더의 스킬은 Codex 용(.agents/skills)뿐이고 index.md 가 없어 붙이지 않았습니다. Codex 는 다음 단계에서 지원합니다.";
    public const string CodexLater = "Codex 는 다음 단계";
    public const string NoSkill = "스킬 없음";
    public const string NoIndex = "index.md 없음";
    public const string SkillToolsNote = "실행·쓰기 포함(Read·Grep·Glob·Bash·Write)";
    public const string IndexToolsNote = "읽기만(Read·Grep·Glob)";
    public const string ReasonChanged = "스킬 파일(SKILL.md)이 바뀌어 다시 확인합니다.";
    public const string ReasonSkillGone = "스킬 /{0} 을 찾지 못했습니다. 방식을 다시 고르세요.";
    public const string ReasonIndexGone = "{0} 을 찾지 못했습니다. 방식을 다시 고르세요.";
    public const string ReasonUnconfirmed = "이 위키는 아직 확인하지 않았습니다.";
    public const string SaveFailed = "위키 설정을 저장하지 못했습니다: {0}";
    public const string Attached = "위키 「{0}」 를 붙였습니다({1}). 이제 질문은 이 위키로 갑니다.";
    public const string AttachedUpdated = "같은 폴더·방식의 위키 「{0}」 가 이미 있어 새로 만들지 않고 고쳤습니다({1}). 이제 질문은 이 위키로 갑니다.";
    public const string RenameTitle = "위키 이름 바꾸기";
    public const string NameEmpty = "이름을 적으세요.";
    public const string NameTooLong = "이름은 {0}자까지 적을 수 있습니다.";
    public const string NameTaken = "같은 이름의 위키가 이미 있습니다. 다른 이름을 적으세요.";

    // ---- 칩 메뉴의 업무·참고 위키 절(설계 2026-12-15-wiki-query-register 시안 ④) ----

    /// <summary>칩 글: 주 위키 + 켠 업무({0} = 주 위키 이름, {1} = 「원자재 + 설비」).</summary>
    public const string ChipActiveWithAreas = "위키: {0} · 업무: {1} ▾";

    /// <summary>칩 글: 「내 SQL 위키만」({0} = 「원자재 + 설비」).</summary>
    public const string ChipAreasOnly = "업무: {0} ▾";
    public const string MenuAreasHeader = "업무 (내 SQL 위키 · 쓰기는 기본 업무에만)";
    public const string MenuMainHeader = "주 위키 · SQL 생성 기준";
    public const string MenuReferencesHeader = "참고 위키 (읽기만)";
    public const string MenuAreaAdd = "업무 추가…";
    public const string MenuMyQueries = "내 위키 쿼리…";
    public const string MenuManageAreas = "업무 관리…";
    public const string MenuReferenceAdd = "참고 위키 추가…";
    public const string MenuMySqlOnly = "내 SQL 위키만";
    public const string HintDefaultArea = "기본";

    /// <summary>「내 SQL 위키만」 을 누르면 이 접속의 기본 업무로 정할 업무({0} = 업무 이름). 접속에 정해 둔 업무가 없고 마지막 업무를 쓸 때.</summary>
    public const string HintAdoptArea = "{0} 업무로 정합니다";
    public const string HintNotFound = "찾을 수 없음";
    public const string ReferencePickTitle = "참고 위키 폴더 고르기…";
    public const string ReferenceLimit = "참고 위키는 3개까지 켤 수 있습니다";

    // ---- 시간 제한(사용자 제보 2026-12-11: 「180초 어디에 설정된거야?」 — 칩 메뉴·설정 > AI 두 곳에서 바꾼다) ----

    /// <summary>칩 메뉴 줄: 「시간 제한: 10분…」.</summary>
    public const string MenuTimeout = "시간 제한: {0}…";
    public const string Minutes = "{0}분";
    public const string MinutesSeconds = "{0}분 {1}초";
    public const string Seconds = "{0}초";
    public const string TimeoutHint = "위키 한 번 실행을 기다리는 시간입니다. 넘으면 실행을 멈춥니다. 모든 위키에 같이 적용됩니다.";
    public const string TimeoutRange = "1~30분으로 적으세요.";

    /// <summary>대화 창의 시간 초과 줄({0} = 「10분」). 늘리는 곳 두 군데를 그대로 적는다.</summary>
    public const string TimeoutStopped = "위키 실행이 제한 시간({0}) 안에 끝나지 않아 중단했습니다. 위키 칩 ▾ > 시간 제한 또는 설정 > AI > 위키 시간 제한에서 늘릴 수 있습니다.";

    /// <summary>「시간 늘려 다시 보내기」 를 눌러 저장했다({0} = 새 제한).</summary>
    public const string TimeoutRaised = "위키 시간 제한을 {0}(으)로 늘려 저장하고 같은 질문을 새 위키 세션으로 다시 보냅니다.";

    /// <summary>다시 보내려 했지만 지금 접속에 켜진 위키가 없다.</summary>
    public const string RetryNoWiki = "지금 접속에 켜진 위키가 없어 다시 보내지 않았습니다. 위키 칩에서 위키를 고른 뒤 다시 보내세요.";

    /// <summary>다시 보내려 했지만 실행 중이다.</summary>
    public const string RetryBusy = "실행 중이라 다시 보내지 않았습니다. 끝난 뒤 다시 누르세요.";

    // ---- 위키 점검(설계 2c Task 5: 기본 업무 SQL 위키를 읽기만 하며 sql-lint 로 점검해 대화에 보고) ----

    /// <summary>칩 메뉴 줄이자 대화의 사용자 줄.</summary>
    public const string MenuLint = "위키 점검";
    public const string LintTip = "이 접속의 기본 업무 SQL 위키를 읽기만 하며 점검해 대화에 보고합니다. 파일은 고치지 않습니다.";
    public const string LintNoArea = "이 접속에 정해 둔 업무가 없습니다. 칩에서 「내 SQL 위키만」을 고르거나, 등록할 때 「이 접속의 기본 업무로」를 체크하세요";
    public const string LintNoFolder = "기본 업무의 SQL 위키 폴더를 찾을 수 없어 위키 점검을 하지 않았습니다: {0}";
    public const string LintNoEntry = "기본 업무의 SQL 위키가 위키 목록에 없어 위키 점검을 하지 않았습니다. 「위키 붙이기…」 로 그 폴더를 붙이세요.";
    public const string LintAccessOff = "AI 허용이 꺼진 접속이라 위키 점검을 하지 않았습니다.";
    public const string LintConsentRefused = "위키 사용 확인을 받지 못해 위키 점검을 하지 않았습니다.";
    public const string LintNoRunner = "이 빌드에는 위키 실행기가 없어 위키 점검을 하지 않았습니다.";
    public const string LintFailed = "위키 점검이 실패했습니다: {0}";
    public const string LintEmpty = "위키 점검이 보고 없이 끝났습니다.";

    /// <summary>영어 화면이면 표의 영어로, 아니면(또는 표에 없으면) 그대로.</summary>
    public static string L(string korean) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(korean, out var english) ? english : korean;

    /// <summary>
    /// 짧은 화면 글: 영어 화면이면 이 화면에만 쓰는 열쇠 <paramref name="key"/>(예: 「내 위키 쿼리 · 개인」)의 영어, 아니면 <paramref name="korean"/>.
    /// 「있음」 같은 짧은 글을 그대로 표 열쇠로 두면 번역기가 다른 화면의 같은 글(그리드 칸 등)까지 바꾸므로 앞머리를 붙인 열쇠를 쓴다.
    /// </summary>
    public static string Pick(string korean, string key) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(key, out var english) ? english : korean;

    /// <summary>틀(<c>{0}</c>…)을 언어에 맞게 고른 뒤 값을 채운다.</summary>
    public static string F(string template, params object?[] args) => string.Format(CultureInfo.CurrentCulture, L(template), args);

    /// <summary>시간 제한 글: 분으로 나누어떨어지면 「10분」, 아니면 「1분 30초」, 1분이 안 되면 「45초」.</summary>
    public static string Timeout(int seconds) =>
        seconds % 60 == 0 ? F(Minutes, seconds / 60)
        : seconds < 60 ? F(Seconds, seconds)
        : F(MinutesSeconds, seconds / 60, seconds % 60);

    /// <summary>방식 한 줄: 「① 스킬 /sql」, 「② index.md」, 하위 폴더의 index 면 「② modules/a/index.md」.</summary>
    public static string Mode(WikiMode mode, string? skillName, string? indexPath = null)
    {
        if (mode == WikiMode.Skill)
        {
            return F(ModeSkill, skillName ?? string.Empty);
        }

        return indexPath is { } path && !WikiIndexPath.IsTopLevel(path) ? "② " + path : L(ModeIndex);
    }
}
