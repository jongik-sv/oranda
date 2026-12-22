using System.Collections.Generic;
using System.Globalization;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Localization;

namespace Oranda.App.Features.Ai.Assistant.Run;

/// <summary>
/// 실행·저장 카드의 화면 글(한국어 const, 영어는 문구 표 literals-en.json). 바인딩으로 보이거나 값이 섞이므로 <see cref="LiteralTranslator"/> 가 바꾸지 않는다:
/// 영어 화면이면 만들 때 표의 영어를 쓴다. 이미 표에 있는 글(「대상: {0}」·「그만두기」 등)은 그 상수를 그대로 쓴다.
/// </summary>
public static class AssistantRunText
{
    public const string Target = AssistantCommandText.Target;
    public const string Dismiss = AssistantCommandText.Dismiss;
    public const string Failed = AssistantCommandText.Failed;
    public const string Run = AssistantCommandText.Run;

    public const string RunTitle = "AI 가 부탁한 SQL 실행";
    public const string RunNote = "AI 가 이 SELECT 문을 실행하려 합니다. 「실행」 을 눌러야 실행되고, 결과는 그 탭의 결과 그리드에 나옵니다.";
    public const string RunNoteStatement = "AI 가 이 탭의 커서가 있는 SELECT 문을 실행하려 합니다. 「실행」 을 눌러야 실행되고, 결과는 그 탭의 결과 그리드에 나옵니다.";

    /// <summary>운영 접속 탭의 카드에 덧붙는 글.</summary>
    public const string ProductionNote = "운영 접속의 탭입니다. 누르기 전에 문장을 확인하세요.";

    /// <summary>{0} = 가져온 행 수.</summary>
    public const string Ran = "실행했습니다 · {0}행";

    /// <summary>{0} = 가져온 행 수(첫 쪽).</summary>
    public const string RanMore = "실행했습니다 · 처음 {0}행을 가져왔습니다(더 있음)";
    public const string RunFailed = "실행하다 오류가 났습니다. 그 탭의 메시지를 확인하세요.";
    public const string RunCanceled = "실행이 취소되었습니다. 다시 누를 수 있습니다.";
    public const string Stale = "카드를 만든 뒤 탭 글이 바뀌어 실행하지 않았습니다. AI 에게 다시 부탁하세요.";
    public const string RunDismissed = "그만두었습니다. SQL 을 실행하지 않았습니다.";

    public const string TabGone = "대상 탭이 닫혔습니다.";
    public const string NotConnected = "탭의 접속이 열려 있지 않습니다. 접속한 뒤 다시 누르세요.";
    public const string Busy = "그 탭에서 다른 실행이 진행 중입니다. 끝난 뒤 다시 누르세요.";
    public const string NotSelect = "이 문장은 실행할 수 없습니다. 쓰기·잠금 없는 SELECT 한 문장만 실행합니다.";
    public const string MissingBinds = "바인드 변수 값이 비어 있습니다. 「바인드 변수」 창에서 값을 넣은 뒤 다시 누르세요.";
    public const string NotAllowed = "이 접속에서는 AI 가 부탁한 실행·저장을 할 수 없습니다(AI 허용 수준·환경).";

    /// <summary>실행 카드의 바인드 값 머리말(아래 줄마다 <c>:이름 = 값</c>).</summary>
    public const string BindsHeader = "바인드 값(「실행」 을 누르면 바인드 변수 창에 넣고 실행합니다)";
    public const string BindsInvalid = "바인드 값이 바인드 변수 창의 형식과 맞지 않아 실행하지 않았습니다. 창에서 값을 확인하세요.";

    /// <summary>{0} = 거부 코드.</summary>
    public const string NotDone = "하지 않았습니다. ({0})";
    public const string Canceled = "취소했습니다.";

    public const string Save = "저장…";
    public const string SaveNote = "「저장…」 을 눌러 저장할 파일을 고르면 앱이 전체 행을 데이터베이스에서 다시 읽어 저장합니다. 결과 행은 AI 에게 보내지 않습니다.";
    public const string SaveAll = "이 탭의 모든 결과";
    public const string NoResultYet = "아직 이 탭에 결과가 없습니다. 먼저 「실행」 카드를 누르거나 문장을 실행(F5)한 뒤 다시 누르세요.";

    /// <summary>{0} = 쓴 행 수, {1} = 파일 이름.</summary>
    public const string Saved = "저장했습니다 · {0}행 · {1}";
    public const string SaveFailed = "저장하다 오류가 났습니다. 메시지 창을 확인하세요.";
    public const string SaveCanceled = "저장이 취소되었습니다. 다시 누를 수 있습니다.";
    public const string FileTaken = "같은 이름의 파일이 이미 있어 저장하지 않았습니다. 다른 이름을 고르세요.";
    public const string BadPath = "이 경로에는 저장할 수 없습니다. 다른 곳을 고르세요.";
    public const string TableRequired = "INSERT 문을 넣을 표를 정해야 합니다(집계·여러 테이블 결과). AI 에게 표 이름을 알려 주세요.";
    public const string SaveDismissed = "그만두었습니다. 저장하지 않았습니다.";

    /// <summary>시험이 영어 표를 확인하는 글 전부(이미 표에 있는 상수는 뺀다).</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        RunTitle, RunNote, RunNoteStatement, ProductionNote, Ran, RanMore, RunFailed, RunCanceled, Stale, TabGone, NotConnected, Busy, NotSelect, MissingBinds, NotAllowed, BindsHeader, BindsInvalid,
        NotDone, Canceled, Save, SaveNote, SaveAll, NoResultYet, Saved, SaveFailed, SaveCanceled, FileTaken, BadPath, TableRequired, SaveDismissed,
    ];

    /// <summary>영어 화면이면 표의 영어로, 아니면(또는 표에 없으면) 그대로.</summary>
    public static string L(string korean) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(korean, out var english) ? english : korean;

    /// <summary>틀(<c>{0}</c>)을 언어에 맞게 고른 뒤 값을 채운다.</summary>
    public static string F(string template, params object?[] args) => string.Format(CultureInfo.CurrentCulture, L(template), args);
}

/// <summary>모델에게 돌려주는 앱 안 실행 도구의 거부 글(영어, 앱이 쓴 글).</summary>
internal static class AssistantRunMessages
{
    public const string ChatNoConnection = "This chat has no connection. Ask the user to connect in Oranda, then try again.";
    public const string NoActiveTab = "There is no SQL tab in front. Write the query with new_tab first.";
    public const string TabNotFound = "No tab has this id. Use the tab_id that new_tab returned, or omit tab for the SQL tab in front.";
    public const string Unbound = "This tab is not bound to a connection. Put the statement in a new tab with new_tab (it opens on the connection of this chat).";
    public const string OtherConnection = "This tab is on another connection than this chat; only tabs of the chat's connection can be used.";
    public const string LevelOff = "AI access is turned off for the connection of this tab.";
    public const string ProductionOff = "Running statements is not allowed on production connections.";
    public const string NoStatement = "The tab has no statement.";
    public const string ManyStatements = "The tab holds more than one statement. Put the one SELECT in a new tab with new_tab, or pass range statement for the statement at the caret.";
    public const string NotSelect = "Only one SELECT (or WITH) statement can be run. DML, DDL and PL/SQL are written to a new tab for the user to run.";
    public const string NoChat = "The card could not be added to the chat (the chat moved on); nothing was done.";
    public const string TabTooLong = "The tab text is too long to check or format at once. Select a part and pass scope selection, or give the sql.";
    public const string MaskUnavailable = "Literals must be masked in this chat, but masking is not available; the SQL is not sent.";
    public const string MaskFailed = "The SQL could not be read to mask its literals, so it is not sent. Fix the text (for example an unclosed quote) and try again.";
    public const string LanguageMissing = "The SQL language tools are not available in this window.";
    public const string HistoryMissing = "The execution history is not available in this window.";

    public const string HistoryUnmaskedNoText =
        "Literals must be masked in this chat, but masking is not available: the SQL text of the history is not sent. List the time, status and id of the entries; the user can open one with open_history to see its SQL.";

    public const string HistoryUnmaskedContainsIgnored =
        "Literals must be masked in this chat, but masking is not available: the SQL text of the history is not sent and contains was ignored, so these are the newest entries, not matches. "
        + "List the time, status and id of the entries; the user can open one with open_history to see its SQL.";
    public const string HistoryNotFound = "No history entry of this chat's connection has this id. Use an id that get_history returned.";
    public const string ProductionChange = "The connection of this chat is a production connection: DML, DDL and PL/SQL are not written to new tabs there. Use a development or test connection.";
}
