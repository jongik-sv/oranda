using System.Text.Json.Nodes;

namespace Oranda.Core.Ai.Gate;

/// <summary>
/// 앱 안 일반 대화의 앱 도구 처리자(설계 2026-12-16 ai-menu-help §3). <c>AssistantTools.All</c> 의 도구마다 하나를
/// <c>[OrandaService(typeof(IAssistantToolHandler))]</c> 로 등록하고 게이트가 <see cref="ToolName"/> 으로 찾는다.
/// 외부 허가의 <see cref="IAppToolHandler"/> 와 다른 길이다: 허가가 없고 실행 세션(<see cref="AgentSession"/>)을 받는다.
/// <para>
/// 게이트가 미리 하는 일: 폐기 검사, 인자 정리(스키마에 선언된 키만), 감사 한 줄, 결과 80,000자 한도. 접속의 허용 수준은 보지 않고 DB 세션도 잡지 않는다.
/// 처리자가 하는 일: 사람을 기다리지 않는다(확인이 필요하면 카드를 넣고 <c>needs_user</c> 를 바로 돌려준다).
/// 실패는 예외 대신 <see cref="AgentToolOutput.Error(string, string)"/>(코드 = <c>AgentErrorCodes</c>)로 돌려준다.
/// UI 스레드 밖에서 불린다 — 화면을 만지는 처리자가 스스로 옮긴다.
/// </para>
/// </summary>
public interface IAssistantToolHandler
{
    /// <summary><c>AssistantToolNames</c> 의 값.</summary>
    string ToolName { get; }

    ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct);
}

/// <summary>게이트가 <see cref="IAssistantToolHandler"/> 에게 넘기는 호출 정보.</summary>
/// <param name="Session">도구를 부른 실행. <see cref="AgentSession.RunId"/> 로 카드를 넣을 대화를 찾는다.</param>
/// <param name="Arguments">정리된 인자(스키마의 snake_case 이름, <c>AssistantFields</c>).</param>
public sealed record AssistantToolInvocation(AgentSession Session, JsonObject Arguments);
