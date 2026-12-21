using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Localization;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;

namespace Oranda.App.Features.Ai.Assistant.Open;

/// <summary>
/// <c>open_with</c> 의 규칙 한 곳(ai-chat-1221 레인 B). 게이트는 앱 도구에 허용 수준·운영·리터럴 검사를 하지 않으므로 화면이 여기서 묻는다.
/// <list type="bullet">
/// <item>운영 접속이 끼면 늘 확인 카드(공통 규칙). 실행·쓰기 등급(바탕 명령이 확인 등급이거나 사용자 테이블을 읽는 화면)도 카드.</item>
/// <item>AI 로 돌려주는 글(주석·DDL·계획)은 그 접속의 허용 수준이 그 수준 이상일 때만. 행 값은 돌려주지 않는다(건수만).</item>
/// <item>운영 접속(또는 리터럴 가림이 켜진 실행)에서 온 SQL·DDL 글은 이 실행의 리터럴 사전으로 가리고, 사전이 없으면 보내지 않는다.</item>
/// </list>
/// 허용 수준은 실행·결과 도구와 같은 함수(<see cref="AssistantRunPolicy.ChatLevel"/>, 운영 + 클라우드 모델이면 Query 상한)로 본다(통합 2026-12-21).
/// 카드 규칙(<see cref="AsksFirst"/>)은 화면만의 것이다: 메타데이터만 읽는 화면은 운영이라도 카드 없이 둔다(사용자 결정 2026-12-21).
/// </summary>
internal static class OpenWithRules
{
    public static bool IsProduction(ConnectionProfile profile) => profile.Environment == ConnectionEnvironment.Production;

    /// <summary>
    /// 카드로 물어야 하는가: 바탕 명령이 확인 등급이거나 운영 접속이 하나라도 끼었다. 실행·쓰기를 하는 form(계획: EXPLAIN PLAN 이 계획 표에 쓴다,
    /// 데이터 비교: 행을 읽는다)만 쓴다. 메타데이터만 읽는 form(정의서·DDL 비교)은 허용 수준(Metadata)으로 거르고 운영이라도 묻지 않는다(common.md 「운영 접속은 늘 카드」 는 실행·쓰기 등급 도구의 규칙).
    /// </summary>
    public static bool AsksFirst(AssistantCommandGrade grade, params ConnectionProfile[] profiles) =>
        grade != AssistantCommandGrade.Now || profiles.Any(IsProduction);

    /// <summary>
    /// 접속의 허용 수준. 이 대화의 접속이면 실행의 수준(시작 때 정해짐), 다른 접속이면 그 접속 설정의 수준.
    /// 운영 접속을 클라우드 모델로 보내면 실행·결과 도구와 같이 Query 로 줄인다(<see cref="AssistantRunPolicy.ChatLevel"/>).
    /// </summary>
    public static AiAccessLevel LevelOf(AgentSession session, ConnectionProfile profile) =>
        AssistantRunPolicy.ChatLevel(
            profile.Environment, profile.Id == session.Profile.Id ? session.Level : AiAccessPolicy.Effective(profile), session.Context.LocalAi);

    /// <summary>그 접속의 글을 AI 로 보내려면 리터럴을 가려야 하는가(운영이거나 이 실행에서 가림이 켜짐, 로컬 AI 는 아님).</summary>
    public static bool MasksLiterals(AgentSession session, ConnectionProfile profile) =>
        !session.Context.LocalAi && (IsProduction(profile) || session.Run.MaskLiteralsRequired);

    /// <summary>수준이 모자라면 거부, 넉넉하면 null.</summary>
    public static AgentToolOutput? RequireLevel(AgentSession session, ConnectionProfile profile, AiAccessLevel needed, string what)
    {
        var level = LevelOf(session, profile);
        return level >= needed
            ? null
            : AppToolOutputs.Deny(AgentErrorCodes.Level,
                $"Not opened: {what} needs the AI access level {needed} on connection \"{profile.Name}\", and it is {level}. The user can raise it in the connection settings.");
    }

    /// <summary>이름으로 접속을 찾는다(대소문자 무시, 전체 일치). 없으면 거부 결과를 돌려준다.</summary>
    public static (ConnectionProfile? Profile, AgentToolOutput? Refusal) FindConnection(IReadOnlyList<ConnectionProfile> profiles, string name)
    {
        var found = profiles.Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        return found.Count switch
        {
            1 => (found[0], null),
            0 => (null, AppToolOutputs.Deny(AgentErrorCodes.Connection,
                $"No saved connection is named \"{name}\". Connections: {string.Join(", ", profiles.Select(p => p.Name).Take(40))}.")),
            _ => (null, AppToolOutputs.Deny(AgentErrorCodes.Connection, $"More than one saved connection is named \"{name}\". Ask the user which one.")),
        };
    }

    /// <summary>
    /// AI 로 보낼 SQL·DDL 글. 가림이 필요 없으면 그대로, 필요하면 이 실행의 리터럴 사전에 값을 더하며 가린 글(<see cref="ISqlLiteralMasker.Mask"/>).
    /// 사전·가리개가 없거나 가리지 못하면 null(보내지 않는다, 닫힌 쪽으로 실패).
    /// </summary>
    public static string? ForAi(AgentSession session, ConnectionProfile profile, string text, ISqlLiteralMasker? masker)
    {
        if (!MasksLiterals(session, profile))
        {
            return text;
        }

        if (session.Run.Literals is not { } vault || masker is null)
        {
            return null;
        }

        var masked = masker.Mask(text, vault);
        return masked.Succeeded ? masked.Text : null;
    }

    /// <summary>AI 가 쓴 SQL 의 자리표시(<c>:v1</c>)를 이 실행의 사전으로 원래 글로 되돌린다. 사전이 없으면 그대로.</summary>
    public static string Restore(AgentSession session, string sql) =>
        session.Run.Literals is { } vault ? vault.RestoreForDisplay(sql) : sql;
}

/// <summary><c>open_with</c> 결과 모양.</summary>
internal static class OpenWithResults
{
    /// <summary>열었다(<c>done</c>) 또는 카드를 넣었다(<c>needs_user</c>). 메모의 <c>status=</c> 를 대화의 도구 카드가 읽는다.</summary>
    public static AgentToolOutput Ok(string form, string status, JsonObject? extra = null, long rows = 0)
    {
        var json = new JsonObject
        {
            ["status"] = status,
            ["form"] = form,
        };
        if (extra is not null)
        {
            foreach (var (key, value) in extra.ToList())
            {
                extra.Remove(key);
                json[key] = value;
            }
        }

        var output = AgentToolOutput.Ok(json) with { AuditNote = "form=" + form + ",status=" + status };
        return rows > 0 ? output with { RowCount = rows } : output;
    }

    /// <summary>
    /// 확인 카드를 넣고 <c>needs_user</c>. 카드의 이름·메뉴 자리는 바탕 명령의 것(<paramref name="commandId"/>, 메뉴에 없으면 <paramref name="fallbackTitle"/>).
    /// 대화가 없어 넣지 못하면 거부.
    /// </summary>
    public static AgentToolOutput AskUser(
        IServiceProvider services, AgentSession session, string form, string commandId, string fallbackTitle,
        Func<CancellationToken, Task<AssistantRunResult>> run, string note, string? target, object request, JsonObject? extra = null)
    {
        var (title, path) = Describe(services, commandId, fallbackTitle);
        var card = new AssistantCommandCard(title, path, run, note, target) { Request = request };
        return services.GetService(typeof(AssistantCardHost)) is AssistantCardHost host && host.TryAdd(session.RunId, card)
            ? Ok(form, AssistantStatus.NeedsUser, extra)
            : AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "Not opened: this needs the user's confirmation, and there is no open chat to ask in.");
    }

    /// <summary>바탕 명령의 지금 화면 언어 이름과 메뉴 자리. 셸이 없거나 명령이 없으면 대신할 이름.</summary>
    public static (string Title, string? MenuPath) Describe(IServiceProvider services, string commandId, string fallbackTitle) =>
        AssistantMenuCommands.From(services)?.Find(commandId) is { } item ? (item.Title, item.MenuPath) : (OpenWithText.L(fallbackTitle), null);
}

/// <summary><c>open_with</c> 의 화면 글(한국어 원문, 영어는 literals-en.json).</summary>
internal static class OpenWithText
{
    public const string PlanTitle = "실행 계획";
    public const string PlanNote = "운영 접속입니다. 누르면 이 문장의 예상 계획(EXPLAIN PLAN)을 서버에서 만들어 계획 창에 보입니다. 문장은 실행하지 않습니다.";
    public const string PlanNoteNewTab = "운영 접속입니다. 누르면 AI 가 준 문장을 새 SQL 탭에 쓰고 예상 계획(EXPLAIN PLAN)을 계획 창에 보입니다. 문장은 실행하지 않습니다.";
    public const string TabClosed = "그 SQL 탭이 닫혔습니다.";
    public const string TabOtherConnection = "그 SQL 탭이 이 대화의 접속이 아닌 접속을 씁니다.";
    public const string TabNotConnected = "그 SQL 탭이 접속되어 있지 않습니다.";
    public const string NoStatementAtCaret = "커서 자리에 문장이 없습니다.";
    public const string PlanServiceMissing = "실행 계획 창을 열 수 없습니다.";
    public const string PlanFailed = "계획을 만들지 못했습니다. 계획 창의 알림을 보세요.";

    public const string TableSpecTitle = "테이블 정의서";

    public const string DdlCompareTitle = "DDL 비교";

    public const string DdlSame = "두 DDL 이 같습니다.";

    public const string DdlDiffCount = "다른 줄: 오른쪽에만 {0}줄, 왼쪽에만 {1}줄. 소유자 이름은 같게 맞춰 비교했습니다.";

    public const string SideBySide = "나란히 보기";

    public const string DdlConnectNote = "접속 「{0}」 이 열려 있지 않습니다. 누르면 그 접속에 연결해(비밀번호를 물을 수 있습니다) 두 DDL 을 읽고 비교 창을 엽니다. 비교가 끝나면 그 연결을 닫습니다.";

    public const string DdlHereClosed = "이 대화의 접속이 닫혔습니다.";

    public const string DdlNotConnected = "다른 접속에 연결하지 않았습니다.";

    public const string DdlReadFailed = "DDL 을 읽지 못했습니다. 객체 이름과 종류를 확인하세요.";

    public const string DataCompareTitle = "데이터 비교";

    public const string DataCompareNote = "누르면 데이터 비교 창을 채워 두 테이블의 행을 읽어 견줍니다(DB 링크 없이 앱이 두 접속을 따로 읽습니다). 다르면 「{0}」 의 테이블을 원본과 같게 만드는 스크립트를 새 SQL 탭에 쓰고, 실행하지는 않습니다.";

    public const string DataCompareNoWindow = "데이터 비교 창을 열지 못했습니다.";

    public const string DataCompareBusy = "데이터 비교 창이 다른 비교를 하는 중입니다.";

    public const string DataCompareNoConnection = "그 접속이 접속 목록에 없습니다.";

    /// <summary>영어 화면이면 문구 표의 영어로, 아니면(또는 표에 없으면) 그대로.</summary>
    public static string L(string korean) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(korean, out var english) ? english : korean;

    /// <summary>번역한 틀에 값을 채운다(지금 문화권).</summary>
    public static string F(string korean, params object?[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, L(korean), args);
}
