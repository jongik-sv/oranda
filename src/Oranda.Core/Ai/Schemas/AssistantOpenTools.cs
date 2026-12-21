using Oranda.Core.Ai.Access;

namespace Oranda.Core.Ai.Schemas;

/// <summary>
/// 앱 안 일반 대화의 「값을 채워 화면 열기」 도구 이름(설계 2026-12-21 ai-chat-1221 레인 B).
/// <c>run_menu_command</c> 는 메뉴 명령을 실행해 창만 연다. 이 도구는 인자를 받아 창을 미리 채워 연다(실행 계획·테이블 정의서·DDL 비교·데이터 비교·락 모니터·SQL 모니터·변경 일지).
/// </summary>
public static class AssistantOpenNames
{
    /// <summary>창 하나를 인자로 채워 연다. 등급은 바탕 명령의 앱 안 등급(<c>AssistantCommandGrades</c>)을 따르고 운영 접속은 늘 카드다.</summary>
    public const string OpenWith = "open_with";
}

/// <summary><c>open_with</c> 의 <c>form</c> 값(채워 열 화면).</summary>
public static class AssistantOpenForms
{
    /// <summary>실행 계획 창(<c>oranda.plan.explain</c>).</summary>
    public const string Plan = "plan";

    /// <summary>테이블 정의서 화면(<c>oranda.tools.tableSpec</c>): 표마다 정의서 또는 컬럼 주석 목록.</summary>
    public const string TableSpec = "table_spec";

    /// <summary>두 접속(또는 두 객체)의 DDL 비교: 다른 줄을 새 탭에 열고 구조 차이를 돌려준다.</summary>
    public const string DdlCompare = "ddl_compare";

    /// <summary>데이터 비교 창(<c>oranda.tools.dataCompare</c>): 두 테이블을 견주고 맞추는 스크립트를 새 탭에 쓴다(실행은 사람).</summary>
    public const string DataCompare = "data_compare";

    /// <summary>락 모니터(<c>oranda.monitor.locks</c>): 열거나 열린 창의 차단 사슬 전부를 요약해 돌려준다. 세션 종료(KILL)는 늘 사람이 창에서.</summary>
    public const string LockMonitor = "lock_monitor";

    /// <summary>SQL 모니터(<c>oranda.monitor.sql</c>): 열거나 열린 창의 Top SQL 목록을 요약해 돌려준다.</summary>
    public const string SqlMonitor = "sql_monitor";

    /// <summary>변경 일지(<c>oranda.view.changeJournal</c>): 기간의 변경을 요약해 돌려주고, 묶음 하나를 고르면 그 원복 스크립트를 연다(실행은 사람).</summary>
    public const string ChangeJournal = "change_journal";

    public static IReadOnlyList<string> All { get; } = [Plan, TableSpec, DdlCompare, DataCompare, LockMonitor, SqlMonitor, ChangeJournal];
}

/// <summary><c>open_with</c> 의 인자 이름(snake_case).</summary>
public static class AssistantOpenFields
{
    public const string Form = "form";

    /// <summary>plan: 계획을 볼 SQL 문장 하나. 없으면 앞 SQL 탭의 커서 문장.</summary>
    public const string Sql = "sql";

    /// <summary>table_spec: 소유자(스키마) 목록. 없으면 접속 계정.</summary>
    public const string Owners = "owners";

    /// <summary>table_spec: 테이블 이름 패턴(<c>*</c>·<c>%</c> 와일드카드, <c>_</c> 는 글자 그대로).</summary>
    public const string NamePattern = "name_pattern";

    /// <summary>table_spec: 뺄 컬럼 이름 패턴(<c>*</c>·<c>?</c>).</summary>
    public const string ExcludeColumns = "exclude_columns";

    /// <summary>table_spec: <c>tables</c>(표마다 정의서) 또는 <c>columns</c>(컬럼 주석 목록).</summary>
    public const string Layout = "layout";

    /// <summary>table_spec·columns: 같은 컬럼명·주석을 한 줄로 묶고 테이블 이름을 콤마로 잇는다.</summary>
    public const string MergeSame = "merge_same";

    /// <summary>table_spec·columns: 띄어쓰기만 고친 주석(<c>{comment, fixed}</c> 목록). 띄어쓰기 말고 다른 것이 바뀐 항목은 받지 않는다.</summary>
    public const string CommentFixes = "comment_fixes";

    /// <summary>table_spec·columns: 돌려줄 주석 목록의 시작 위치(쪽 나눔).</summary>
    public const string CommentOffset = "comment_offset";

    /// <summary>table_spec: 파일 형식 <c>xlsx</c>·<c>md</c>·<c>html</c>.</summary>
    public const string Format = "format";

    /// <summary>ddl_compare·data_compare: 객체(<c>OWNER.NAME</c> 또는 <c>NAME</c>).</summary>
    public const string ObjectName = "object";

    /// <summary>ddl_compare: 객체 유형(기본 TABLE).</summary>
    public const string ObjectType = "object_type";

    /// <summary>ddl_compare·data_compare: 견줄 다른 접속의 이름. 없으면 이 대화의 접속.</summary>
    public const string OtherConnection = "other_connection";

    /// <summary>ddl_compare·data_compare: 다른 쪽 객체. 없으면 <see cref="ObjectName"/> 와 같은 이름.</summary>
    public const string OtherObject = "other_object";

    /// <summary>data_compare: 비교 키 열. 없으면 기본 키.</summary>
    public const string KeyColumns = "key_columns";

    /// <summary>data_compare: 두 쪽에 함께 거는 조건(WHERE 뒤 식).</summary>
    public const string Where = "where";

    /// <summary>data_compare: 맞추는 스크립트에 대상에만 있는 행의 DELETE 를 넣는다.</summary>
    public const string DeleteExtra = "delete_extra";

    /// <summary>data_compare: 맞추는 스크립트가 바꿀 쪽 — <c>other</c>(기본, 다른 접속을 이 접속에 맞춘다)·<c>this</c>(이 접속을 다른 접속에 맞춘다).</summary>
    public const string ScriptFor = "script_for";

    /// <summary>lock_monitor·sql_monitor: 창이 이미 열려 있어도 지금 다시 읽는다(기본은 열린 창의 마지막 읽기).</summary>
    public const string Refresh = "refresh";

    /// <summary>sql_monitor: 정렬 — <c>elapsed</c>·<c>cpu</c>·<c>buffer_gets</c>·<c>disk_reads</c>·<c>executions</c>·<c>elapsed_per_exec</c>. 주면 그 순서로 다시 읽는다.</summary>
    public const string OrderBy = "order_by";

    /// <summary>sql_monitor: 돌려줄 줄 수(기본 20, 최대 50).</summary>
    public const string Top = "top";

    /// <summary>change_journal: 기간 시작(ISO 날짜·시각, 이 PC 시간대). 없으면 끝에서 24시간 전.</summary>
    public const string From = "from";

    /// <summary>change_journal: 기간 끝(날짜만 주면 그날 끝까지). 없으면 지금.</summary>
    public const string To = "to";

    /// <summary>change_journal: 되돌릴 DML 묶음 번호(목록의 group_id). 주면 그 묶음의 원복 스크립트를 연다.</summary>
    public const string GroupId = "group_id";
}

/// <summary><c>open_with</c> 정의. <see cref="AssistantTools.All"/> 끝에 붙는다.</summary>
public static class AssistantOpenTools
{
    /// <summary>모든 화면에 붙는 끝 문장.</summary>
    private const string Common =
        "The app never chooses a file: the user saves with the window's button and picks the path. status done means the window was opened and filled; status needs_user means nothing happened yet and the user must press the button on the card in this chat. An error means nothing was opened.";

    private const string PlanText =
        "form plan: shows the expected execution plan of sql (one statement; omit sql for the statement at the cursor of the SQL tab in front) in the plan window of this connection; then read the plan with explain_plan to explain it. ";

    private const string TableSpecText =
        "form table_spec: opens the table specification screen of this connection for owners, name_pattern (Oranda pattern: * or % is a wildcard and _ is a plain letter, for example TB_*) and format; "
        + "layout columns makes one list of the column comments instead of one specification per table, leaves out exclude_columns (patterns such as CREATION_*) and with merge_same puts columns with the same name and comment on one line with the table names joined by commas. "
        + "With layout columns the result lists the distinct comments (page with comment_offset). To add a column with comments whose word spacing you fixed (for example 공정코드 → 공정 코드), call again with the same values and comment_fixes; a fix that changes anything but spaces is refused. ";

    private const string DdlCompareText =
        "form ddl_compare: reads the DDL of object (OWNER.NAME or NAME, object_type default TABLE) on this chat's connection and of other_object (default the same name) on other_connection (a saved connection name; default this connection), "
        + "opens a comparison window for the user and returns the differences (for a table: columns, keys and indexes; owner names are aligned). Both connections need the AI access level Metadata. "
        + "If other_connection is not open the status is needs_user: after the user presses the card, call again with the same values to get the differences. ";

    private const string DataCompareText =
        "form data_compare: compares the rows of table object on this chat's connection with other_object (default the same name) on other_connection, matching rows by key_columns (default the primary key) under the optional where condition for both sides. "
        + "Connections without a database link work too: the app reads both sides itself, so never ask for or suggest a database link or copying data first. "
        + "The user always presses a card first (status needs_user); the window then compares and, if the tables differ, writes a script that makes the script_for side (default other) match the other side into a new SQL tab without running it (rows only on that side are deleted only with delete_extra). "
        + "Call again with the same values after the press to get the counts; row values are never returned. ";

    private const string MonitorText =
        "form lock_monitor: opens the lock monitor of this chat's connection (or uses the one already open) and returns every blocking chain: holder first, then the sessions it blocks, with wait times, locked objects and lock modes. "
        + "form sql_monitor: opens the SQL monitor (or uses the one already open) and returns its top SQL list (elapsed, CPU, executions, buffer gets per SQL); order_by re-reads it in that order. "
        + "Both read only the server's performance views and need the AI access level Metadata; with refresh they read again instead of using the window's last read. "
        + "User, machine and program names may come as placeholders (USER1, HOST1) and SQL literals as :v1 when the connection hides them; say them as given. "
        + "Neither form can end a session: only the user can kill or disconnect a session, from the lock monitor window. ";

    private const string ChangeJournalText =
        "form change_journal: lists the changes this chat's connection made from Oranda between from and to (ISO dates or times in the user's time zone; a date alone for to means the end of that day; default the last 24 hours): DDL kept in the change journal and committed DML groups with tables, row counts and whether a rollback script exists. "
        + "Statement texts are included only at the AI access level Query and rows, never for a production connection. "
        + "To undo one DML group, call again with only its group_id: the app opens the change journal on that group and its rollback script in a new SQL tab without running it; only the user runs it. ";

    public static IReadOnlyList<AgentToolDefinition> All { get; } =
    [
        new(AssistantOpenNames.OpenWith,
            "Opens one Oranda window already filled with the values you pass, so the user does not have to type them. "
            + PlanText
            + TableSpecText
            + DdlCompareText
            + DataCompareText
            + MonitorText
            + ChangeJournalText
            + Common,
            AiAccessLevel.Off,
            """
            { "type": "object", "additionalProperties": false, "required": ["form"], "properties": {
              "form": { "type": "string", "enum": ["plan", "table_spec", "ddl_compare", "data_compare", "lock_monitor", "sql_monitor", "change_journal"], "description": "The window to open." },
              "sql": { "type": "string", "description": "plan: one SQL statement. Omit it for the statement at the cursor of the SQL tab in front." },
              "owners": { "type": "array", "items": { "type": "string" }, "maxItems": 20, "description": "table_spec: owners (schemas). Omit for the user of the connection." },
              "name_pattern": { "type": "string", "description": "table_spec: table name pattern; * or % is a wildcard, _ is a plain letter. Omit for all tables." },
              "layout": { "type": "string", "enum": ["tables", "columns"], "description": "table_spec: tables = one specification per table (default), columns = one list of column comments." },
              "exclude_columns": { "type": "array", "items": { "type": "string" }, "maxItems": 100, "description": "table_spec with layout columns: column name patterns to leave out; * and ? are wildcards." },
              "merge_same": { "type": "boolean", "description": "table_spec with layout columns: one line for the same column name and comment, table names joined by commas. Default true." },
              "comment_fixes": { "type": "array", "maxItems": 500, "items": { "type": "object", "properties": { "comment": { "type": "string" }, "fixed": { "type": "string" } } }, "description": "table_spec with layout columns: comments whose word spacing you fixed, as {comment, fixed}. Only spaces may differ." },
              "comment_offset": { "type": "integer", "minimum": 0, "description": "table_spec with layout columns: the first comment to list (paging)." },
              "format": { "type": "string", "enum": ["xlsx", "md", "html"], "description": "table_spec: file format. Default xlsx." },
              "object": { "type": "string", "description": "ddl_compare, data_compare: OWNER.NAME or NAME on this chat's connection." },
              "object_type": { "type": "string", "description": "ddl_compare: TABLE (default), VIEW, PACKAGE, PROCEDURE, FUNCTION, INDEX, SEQUENCE, TRIGGER, TYPE, ..." },
              "other_connection": { "type": "string", "description": "ddl_compare, data_compare: the saved connection name of the other side. Omit for this connection." },
              "other_object": { "type": "string", "description": "ddl_compare, data_compare: OWNER.NAME or NAME on the other side. Omit for the same name." },
              "key_columns": { "type": "array", "items": { "type": "string" }, "maxItems": 30, "description": "data_compare: columns that identify a row. Omit for the primary key." },
              "where": { "type": "string", "description": "data_compare: condition (after WHERE) applied to both sides." },
              "delete_extra": { "type": "boolean", "description": "data_compare: the script also deletes rows found only on the side it changes. Default false." },
              "script_for": { "type": "string", "enum": ["other", "this"], "description": "data_compare: the side the script changes. other (default) = other_connection, this = this chat's connection." },
              "refresh": { "type": "boolean", "description": "lock_monitor, sql_monitor: read again now even if the window is already open. Default false." },
              "order_by": { "type": "string", "enum": ["elapsed", "cpu", "buffer_gets", "disk_reads", "executions", "elapsed_per_exec"], "description": "sql_monitor: order of the top SQL list. Omit to keep the window's order." },
              "top": { "type": "integer", "minimum": 1, "maximum": 50, "description": "sql_monitor: how many SQL to return. Default 20." },
              "from": { "type": "string", "description": "change_journal: start of the period, ISO date or date and time in the user's time zone. Default 24 hours before to." },
              "to": { "type": "string", "description": "change_journal: end of the period; a date alone means the end of that day. Default now." },
              "group_id": { "type": "integer", "minimum": 1, "description": "change_journal: the DML group to undo (group_id from the list). Opens its rollback script without running it; pass it alone." }
            } }
            """,
            Host: AgentToolHost.App,
            Safety: AgentToolSafety.Ui),
    ];
}
