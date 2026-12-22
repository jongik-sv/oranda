using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;

namespace Oranda.Core.Ai.Gate;

/// <summary>
/// 앱 안 일반 대화 한 차례가 실행·결과 도구(<see cref="AssistantRunTools"/>)에 쓰는 범위: 이 대화의 접속(허가 하나로 본다)과 대화의 리터럴 사전.
/// 대화가 차례를 시작할 때 앱이 실행 id 로 붙이고(<see cref="IAssistantRunScopes"/>), 게이트·처리자가 도구를 부를 때마다 지금 프로필로 다시 만든다.
/// </summary>
/// <param name="Grant">
/// 대화의 접속 하나만 든 허가 사본(<see cref="AssistantRunPolicy.ConnectionFor"/>). 접속 없는 대화면 접속이 없다. 수준 = 접속의 실효 수준(외부 상한 없음),
/// <see cref="AgentGrantView.LocalModel"/> = 이 차례를 「로컬 AI」 로 보냈는가. 탭 글 읽기는 대화의 접속 탭만(<see cref="AgentGrantView.AllowUnboundTabText"/> 거짓).
/// </param>
/// <param name="Literals">대화의 리터럴 사전(가리는 대화만). 모델이 쓴 SQL 글의 자리표시를 되돌리고, 결과의 SQL 글을 같은 사전으로 가린다.</param>
/// <param name="MaskLiterals">이 대화가 리터럴을 가려야 한다(운영이거나 설정이 켜짐, 「로컬 AI」 아님). 참인데 사전이 없으면 SQL 글을 돌려주는 도구를 막는다.</param>
public sealed record AssistantRunScope(AgentGrantView Grant, LiteralVault? Literals, bool MaskLiterals)
{
    /// <summary>범위를 찾지 못한 실행: 접속 없음, 가림 필요(닫힌 쪽).</summary>
    public static AssistantRunScope None { get; } = new(AssistantRunPolicy.GrantFor("assistant", null, localModel: false), null, MaskLiterals: true);

    /// <summary>대화의 접속. 없으면 null.</summary>
    public AgentGrantConnection? Connection => Grant.Connections.Count > 0 ? Grant.Connections[0] : null;
}

/// <summary>실행 id → 앱 안 대화의 실행 범위. 앱이 구현한다(대화가 차례마다 붙이고 뗀다).</summary>
public interface IAssistantRunScopes
{
    /// <summary>이 실행의 범위(접속은 지금 프로필로). 붙은 대화가 없으면 null.</summary>
    ValueTask<AssistantRunScope?> FindAsync(string runId, CancellationToken ct);
}

/// <summary>
/// 앱 안 대화의 실행·결과 도구 규칙(사용자 결정 2026-12-21). 운영 접속 판단은 외부 연결과 같은 스위치(<see cref="AgentGrantPolicy.ExecutesIn"/>) 하나를 부른다 —
/// 앱 안 대화에서는 <c>query</c> 의 <c>DevTestOnly</c> 와 <c>run_tab</c>·<c>export_result</c> 처리자의 <see cref="AgentGrantPolicy.MayExecute"/> 로 갈라져 있던 규칙을 이 한 곳으로 본다.
/// <list type="bullet">
/// <item>실행·파일 쓰기는 사람이 카드를 눌러야 한다(<see cref="NeedsCard"/>). 운영 접속은 늘 카드다.</item>
/// <item>사람이 누른 실행은 사람의 F5 와 같다: 접속의 AI 허용 수준이 「끔」 이 아니면 된다(<see cref="MayRun"/>). 행 값을 AI 에게 줄지는 따로 수준(<see cref="AiAccessPolicy.DataLevel"/>)이 정한다.</item>
/// </list>
/// </summary>
public static class AssistantRunPolicy
{
    /// <summary>앱 안 대화가 처리자에게 넘기는 클라이언트 이름(탭 띠 「Oranda AI 가 이 문장을 실행했습니다」·메시지 창).</summary>
    public const string Client = "Oranda AI";

    /// <summary>대화의 접속을 허가 안 접속 하나로(밖으로 내도 되는 값만). 수준 = 접속의 실효 수준.</summary>
    public static AgentGrantConnection ConnectionFor(ConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return new AgentGrantConnection(
            profile.Id,
            profile.Name,
            profile.Environment,
            profile.Dbms,
            AiAccessPolicy.Effective(profile),
            profile.ReadOnly,
            AiAccessPolicy.ExplainPlanEnabled(profile),
            AiAccessPolicy.MasksSensitiveColumns(profile));
    }

    /// <summary>대화 범위의 허가 사본: 접속이 있으면 그것 하나, 없으면 빈 목록. 접속 없는 탭 글은 읽지 않는다.</summary>
    public static AgentGrantView GrantFor(string runId, ConnectionProfile? profile, bool localModel) =>
        new("assistant:" + runId, profile is null ? [] : [ChatConnection(profile, localModel)], DateTimeOffset.UnixEpoch, null, [Client], AllowUnboundTabText: false)
        {
            LocalModel = localModel,
        };

    /// <summary>
    /// 대화 허가의 접속: <see cref="ConnectionFor"/> 에서 운영 접속을 클라우드 모델로 보낼 때는 수준을 Query 로 줄인다(사용자 결정 2026-12-21 「운영 접속은 클라우드 모델에 행 값을 보내지 않는다」).
    /// 사람이 운영 수준을 QueryRows 로 올려 두었어도 앱 안 대화의 결과 읽기는 행 수·열만 준다(외부 허가보다 좁다). 로컬 모델이면 줄이지 않는다.
    /// </summary>
    public static AgentGrantConnection ChatConnection(ConnectionProfile profile, bool localModel)
    {
        var connection = ConnectionFor(profile);
        return connection with { Level = ChatLevel(connection.Environment, connection.Level, localModel) };
    }

    /// <summary>
    /// 앱 안 대화가 한 접속에 쓰는 허용 수준: 운영 접속을 클라우드 모델로 보내면 Query 로 줄인다(사용자 결정 2026-12-21, 통합 때 「유지」 확인). 로컬 모델이면 줄이지 않는다.
    /// 실행·결과 도구의 허가(<see cref="ChatConnection"/>)와 「값을 채워 화면 열기」(open_with, 앱의 <c>OpenWithRules.LevelOf</c>)가 이 한 함수를 쓴다.
    /// </summary>
    public static AiAccessLevel ChatLevel(ConnectionEnvironment environment, AiAccessLevel level, bool localModel) =>
        environment == ConnectionEnvironment.Production && !localModel && level > AiAccessLevel.Query ? AiAccessLevel.Query : level;

    /// <summary>
    /// 실행한 SQL 글(실행 이력의 <c>sql_text</c>, 변경 일지의 문장 글)을 AI 에 보내는가(사용자 결정 2026-12-22 「SQL 은 빼지 말자, 빼면 고쳐 달라는 말을 못 한다」):
    /// 운영 접속이어도 보낸다. 리터럴을 가려야 하는 대화(운영이거나 가림이 켜짐, 로컬 AI 아님)면 가릴 수 있을 때(대화 사전과 가리개가 있음)만 가려서 보내고, 못 가리면 뺀다.
    /// 앱 안 대화의 get_history 와 「값을 채워 화면 열기」 의 변경 일지(open_with change_journal)가 이 한 함수를 쓴다.
    /// 사전이 없는 가리는 대화의 get_history 는 관문이 먼저 거부한다(<c>literal_mask_unavailable</c>, 닫힌 쪽). 원문을 새 탭에 여는 open_history 는 글이 AI 로 가지 않으므로 무관하다.
    /// </summary>
    /// <param name="masksLiterals">이 대화가 그 접속의 글을 AI 로 보낼 때 리터럴을 가려야 한다.</param>
    /// <param name="canMask">가릴 수 있다: 대화의 리터럴 사전과 가리개가 있다.</param>
    public static bool SendsRunSqlText(bool masksLiterals, bool canMask) => !masksLiterals || canMask;

    /// <summary>사람이 카드로 실행해도 되는 접속인가: 수준이 「끔」 이 아니고 그 환경에서 실행할 수 있다(운영 = <see cref="AgentGrantPolicy.ExecutesIn"/>).</summary>
    public static bool MayRun(AgentGrantConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.Level != AiAccessLevel.Off && AgentGrantPolicy.ExecutesIn(connection.Environment);
    }

    /// <summary>실행할 수 없는 까닭의 코드(<see cref="AgentErrorCodes.Level"/>·<see cref="AgentErrorCodes.Environment"/>). 되면 null.</summary>
    public static string? RunRefusal(AgentGrantConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.Level == AiAccessLevel.Off ? AgentErrorCodes.Level
            : !AgentGrantPolicy.ExecutesIn(connection.Environment) ? AgentErrorCodes.Environment
            : null;
    }

    /// <summary>
    /// 사람이 카드를 누른 뒤 실행·내보내기 처리자에 넘길 접속: 처리자의 관문(수준 Query 이상)을 사람의 실행으로 지나게 수준만 올린다.
    /// 이 접속으로 만든 결과는 카드(사람)에만 보이고 AI 에게 가지 않는다 — AI 가 읽는 결과(<c>get_result</c>)는 원래 수준을 쓴다.
    /// </summary>
    public static AgentGrantConnection ForHumanRun(AgentGrantConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.Level >= AiAccessLevel.Query ? connection : connection with { Level = AiAccessLevel.Query };
    }

    /// <summary>
    /// 앱 안 처리자(카드를 넣는 것)로만 처리하는 등급: 실행·디스크 쓰기·새 탭. 외부 연결 처리자(허가로 바로 실행·저장한다)로 넘기지 않는다.
    /// 읽기·화면·제안(사람이 받아들여야 들어간다) 등급은 외부 처리자를 대화 범위의 허가로 쓸 수 있다.
    /// </summary>
    public static bool NeedsChatHandler(AgentToolSafety safety) =>
        safety is AgentToolSafety.Execute or AgentToolSafety.Confirm or AgentToolSafety.New;

    /// <summary>
    /// 이 도구를 이 환경에서 부르면 카드로 사람에게 맡기는가: 실행(<c>run_tab</c>)·파일 쓰기(<c>export_result</c>)는 언제나,
    /// 바인드 값 채우기(<c>set_binds</c>)는 운영 접속에서만(실행하지 않지만 운영 탭의 값이 바뀐다).
    /// </summary>
    public static bool NeedsCard(string toolName, ConnectionEnvironment environment) =>
        toolName is AppToolNames.RunTab or AppToolNames.ExportResult
        || (toolName == AppToolNames.SetBinds && environment == ConnectionEnvironment.Production);
}
