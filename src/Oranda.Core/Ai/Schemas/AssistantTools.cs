using Oranda.Core.Ai.Access;

namespace Oranda.Core.Ai.Schemas;

/// <summary>
/// 앱 안 일반 대화에만 보이는 앱 도구 4개의 이름(설계 2026-12-16 ai-menu-help §3). <c>AgentRunScope.Assistant</c> 를 켠 실행에만 나온다.
/// 튜닝 도구(<see cref="AgentToolNames"/>)·외부 연결 도구(<see cref="AppToolNames"/>)와 이름이 겹치지 않는다.
/// </summary>
public static class AssistantToolNames
{
    /// <summary>메뉴 명령·설정·도움말 절을 한 번에 찾는다.</summary>
    public const string SearchOranda = "search_oranda";

    /// <summary>도움말 한 쪽 또는 한 절의 본문을 읽는다.</summary>
    public const string ReadManual = "read_manual";

    /// <summary>메뉴 명령 하나를 앱 안 등급에 따라 실행하거나 확인 카드를 넣는다.</summary>
    public const string RunMenuCommand = "run_menu_command";

    /// <summary>등록표에 있는 설정 하나를 바꾸거나 확인 카드를 넣는다.</summary>
    public const string ChangeSetting = "change_setting";
}

/// <summary>앱 도구 4개의 인자 이름(snake_case).</summary>
public static class AssistantFields
{
    public const string Query = "query";
    public const string Limit = "limit";
    public const string Page = "page";
    public const string Section = "section";
    public const string Id = "id";
    public const string Key = "key";

    /// <summary><c>change_setting</c> 의 새 값. 게이트의 인자 검사가 형 하나만 읽으므로 숫자·켬/끔도 글이다(처리자가 읽는다).</summary>
    public const string Value = "value";

    /// <summary><c>run_menu_command</c> 에서 사람이 원하는 켜짐·꺼짐(<c>on</c>·<c>off</c>). 켜고 끄는 명령은 뒤집기만 하므로 처리자가 지금 상태와 견준다.</summary>
    public const string State = "state";
}

/// <summary><c>run_menu_command</c>·<c>change_setting</c> 결과의 <c>status</c>.</summary>
public static class AssistantStatus
{
    /// <summary>명령을 실행했다.</summary>
    public const string Done = "done";

    /// <summary>아직 하지 않았다. 대화에 넣은 카드의 단추를 사람이 눌러야 한다.</summary>
    public const string NeedsUser = "needs_user";

    /// <summary>설정을 바꿨다.</summary>
    public const string Changed = "changed";

    /// <summary>이미 그 값(켜고 끄는 명령은 이미 그 상태)이라 바꾸지 않았다.</summary>
    public const string Unchanged = "unchanged";
}

/// <summary>
/// 앱 도구 4개의 정의. 순서 = LLM 에 보이는 순서(찾고, 읽고, 한다). 접속의 허용 수준과 상관없고(<see cref="AiAccessLevel.Off"/>) DB 세션도 쓰지 않는다.
/// <see cref="AgentTools.All"/>·<see cref="AppTools.All"/> 에는 넣지 않는다 — 튜닝 실행과 외부 연결의 목록은 그대로다.
/// </summary>
public static class AssistantTools
{
    public static IReadOnlyList<AgentToolDefinition> All { get; } =
    [
        new(AssistantToolNames.SearchOranda,
            "Finds Oranda menu commands, settings and manual sections in one search. Search with Korean menu words, for example \"락 모니터\" or \"글꼴 크기\". Always call this first, before run_menu_command, change_setting or read_manual and before you explain an Oranda feature. Returns commands (id, menu_path, shortcut, grade, enabled, disabled_reason, state), settings (key, tab, current, default, allowed, grade, disabled_reason) and manual (page, section, url), best match first. state (on, off or unknown) is there only for a command that switches something; disabled_reason is there only when it cannot be used now.",
            AiAccessLevel.Off,
            """
            { "type": "object", "additionalProperties": false, "required": ["query"], "properties": {
              "query": { "type": "string", "description": "What to find, in Korean menu words." },
              "limit": { "type": "integer", "minimum": 1, "maximum": 10, "default": 8, "description": "Maximum number of results of each kind." }
            } }
            """,
            Host: AgentToolHost.App),
        new(AssistantToolNames.ReadManual,
            "Text of one page or one section of the Oranda manual, with its title, public url and the list of sections of the page. Use a page and section that search_oranda returned. Long text is cut and marked truncated; then ask for one section.",
            AiAccessLevel.Off,
            """
            { "type": "object", "additionalProperties": false, "required": ["page"], "properties": {
              "page": { "type": "string", "description": "page of a manual result of search_oranda." },
              "section": { "type": "string", "description": "section of a manual result of search_oranda. Omit for the whole page." }
            } }
            """,
            Host: AgentToolHost.App),
        new(AssistantToolNames.RunMenuCommand,
            "Runs one Oranda menu command, like choosing it from the menu. Only ids that search_oranda returned. A command that has a state only flips it, so pass state when the user said on or off. status done means it ran; state is then the state after it. With running true it has only started and is not finished (a long query, or a dialog that waits for the user): say started, not done. status unchanged means it already had the wanted state and did not run. status needs_user means it has NOT run yet: a card with a button was added to the chat and the user must press it. An error means it did not run.",
            AiAccessLevel.Off,
            """
            { "type": "object", "additionalProperties": false, "required": ["id"], "properties": {
              "id": { "type": "string", "description": "id of a command result of search_oranda." },
              "state": { "type": "string", "enum": ["on", "off"], "description": "Only for a command that search_oranda returns with a state: the state the user wants. Omit it when the user did not say which." }
            } }
            """,
            Host: AgentToolHost.App,
            Safety: AgentToolSafety.Ui),
        new(AssistantToolNames.ChangeSetting,
            "Changes one Oranda setting. Only keys that search_oranda returned, and only a value inside its allowed. status changed means it was changed (old and new are returned), unchanged means it already had that value. status needs_user means it has NOT changed yet: a card with a button was added to the chat and the user must press it.",
            AiAccessLevel.Off,
            """
            { "type": "object", "additionalProperties": false, "required": ["key", "value"], "properties": {
              "key": { "type": "string", "description": "key of a setting result of search_oranda." },
              "value": { "type": "string", "description": "New value, one of allowed or inside its range. Always text: write numbers and on/off as text too, for example \"14\", \"true\" or \"false\"." }
            } }
            """,
            Host: AgentToolHost.App,
            Safety: AgentToolSafety.Confirm),
    ];

    /// <summary>이름으로 정의를 찾는다. 없으면 null.</summary>
    public static AgentToolDefinition? Find(string name)
    {
        foreach (var tool in All)
        {
            if (string.Equals(tool.Name, name, StringComparison.Ordinal))
            {
                return tool;
            }
        }

        return null;
    }
}
