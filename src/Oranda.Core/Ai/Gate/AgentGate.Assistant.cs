using System.Text.Json.Nodes;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;

namespace Oranda.Core.Ai.Gate;

// 앱 안 일반 대화의 앱 도구(설계 2026-12-16 ai-menu-help §3.1): AgentRunScope.Assistant 를 켠 실행만, 허용 수준·DB 세션 없이 IAssistantToolHandler 로 간다.
public sealed partial class AgentGate
{
    private Dictionary<string, IAssistantToolHandler>? _assistantHandlers;

    /// <summary>시험용: 앱 도구 처리자를 직접 넣는다(없으면 서비스에서 처음 쓸 때 찾는다).</summary>
    public IEnumerable<IAssistantToolHandler>? AssistantHandlers
    {
        init => _assistantHandlers = value is null ? null : MapAssistantHandlers(value);
    }

    /// <summary>이 실행에 앱 도구를 여는가. 외부 허가의 하위 세션은 표시가 켜져 있어도 열지 않는다.</summary>
    private static bool OpensAssistantTools(AgentSession session) => session.Run is { Assistant: true, External: false };

    /// <summary>
    /// 인자 정리를 마친 앱 도구 호출. 폐기 검사·감사·<see cref="ToolCompleted"/>·한 번에 하나 처리는 부르는 쪽(<see cref="CallToolAsync(AgentSession, string, JsonNode?, CancellationToken)"/>)이 다른 도구와 같게 한다.
    /// 행 값 가림과 「가릴 수 있는 모양」 검사는 하지 않는다: DB 값을 다루지 않고, 도움말 본문에는 JSON 예시가 들어 있다.
    /// </summary>
    private async ValueTask<GateOutcome> EvaluateAssistantAsync(
        AgentSession session, AgentToolDefinition tool, CallState state, CancellationToken ct, CancellationToken token)
    {
        AgentToolOutput? output;
        try
        {
            // 처리자를 처음 찾다가 난 조립 예외도 처리자 예외처럼 형 이름만 보인다.
            if (!AssistantHandlerMap().TryGetValue(tool.Name, out var handler))
            {
                return Fail(AgentErrorCodes.NotImplemented, "This tool is not implemented yet.");
            }

            output = await handler.ExecuteAsync(new AssistantToolInvocation(session, state.Clean), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 호출자의 취소가 아닌 취소(세션 폐기·처리자 안의 시간 초과)는 실패로 본다.
            if (ex is OperationCanceledException && session.IsRevoked)
            {
                return Deny(AgentErrorCodes.RunRevoked, "This run has ended and no longer accepts tool calls.");
            }

            // 앱 도구 예외 글에는 파일 경로·탭 글이 섞일 수 있다. 수준과 관계없이 형 이름만 보이고 원문은 로그에 남긴다.
            LogFailure(session, tool.Name, ex.GetType().Name, ex.Message);
            return Fail(AgentErrorCodes.ToolException, ex.GetType().Name + ": " + FailedGenericText);
        }

        if (session.IsRevoked)
        {
            return Deny(AgentErrorCodes.RunRevoked, "This run has ended and no longer accepts tool calls.");
        }

        if (output is null)
        {
            return Fail(AgentErrorCodes.ToolFailed, "The tool returned no result.");
        }

        if (output.IsError)
        {
            LogFailure(session, tool.Name, output.ErrorMessage!, output.LogDetail);
            return AppErrorOutcome(output);
        }

        return AppResultOutcome(output.Result ?? new JsonObject(), removed: 0, output);
    }

    private Dictionary<string, IAssistantToolHandler> AssistantHandlerMap()
    {
        if (_assistantHandlers is { } map)
        {
            return map;
        }

        var found = _services?.GetService(typeof(IEnumerable<IAssistantToolHandler>)) as IEnumerable<IAssistantToolHandler> ?? [];
        map = MapAssistantHandlers(found);
        Interlocked.CompareExchange(ref _assistantHandlers, map, null);
        return _assistantHandlers!;
    }

    /// <summary>같은 도구 이름의 처리자가 둘이면 조립 오류다.</summary>
    private static Dictionary<string, IAssistantToolHandler> MapAssistantHandlers(IEnumerable<IAssistantToolHandler> handlers)
    {
        var map = new Dictionary<string, IAssistantToolHandler>(StringComparer.Ordinal);
        foreach (var handler in handlers)
        {
            if (!map.TryAdd(handler.ToolName, handler))
            {
                throw new ArgumentException($"Two assistant tool handlers are registered for tool '{handler.ToolName}'.", nameof(handlers));
            }
        }

        return map;
    }
}
