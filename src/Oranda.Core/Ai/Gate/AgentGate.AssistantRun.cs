using System.Text.Json.Nodes;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;

namespace Oranda.Core.Ai.Gate;

// 앱 안 일반 대화의 실행·결과 도구(AssistantRunTools, 사용자 문제 보고 2026-12-21). AgentRunScope.Assistant 를 켠 실행만 쓴다.
// 처리: 대화의 범위(IAssistantRunScopes: 접속·리터럴 사전) → 모델이 쓴 SQL 글의 자리표시 되돌리기 → 앱 안 처리자(IAssistantToolHandler, 카드를 넣는 것)
// 또는 외부 연결 처리자(IAppToolHandler, 대화 범위의 허가로) → 결과 가림(행 값 = 접속 수준, SQL 글 = 대화 사전) → 크기.
public sealed partial class AgentGate
{
    /// <summary>모델이 SQL 을 써 넣는 인자(자리표시를 대화 사전으로 되돌린다).</summary>
    private static readonly string[] RunTextArguments = [AppFields.Text, AppFields.NewText, AgentFields.Sql];

    private IAssistantRunScopes? _assistantRunScopes;

    /// <summary>시험용: 대화 범위를 직접 넣는다(없으면 서비스에서 처음 쓸 때 찾는다).</summary>
    public IAssistantRunScopes? AssistantRunScopes
    {
        init => _assistantRunScopes = value;
    }

    /// <summary>
    /// 앱 안 대화의 실행·결과 도구 정의인가(이 세션에서 쓸 수 있는지는 <see cref="FindTool"/> 이 본다). 외부 도구(AppTools)와 이름이 같으므로 이름이 아니라 정의 자체로 가린다.
    /// </summary>
    private static bool IsAssistantRunTool(AgentToolDefinition tool) => ReferenceEquals(AssistantRunTools.Find(tool.Name), tool);

    /// <summary>
    /// SQL 글을 돌려줄 수 있는 도구. 대화가 리터럴을 가려야 하는데 사전이 없으면 이 도구들은 거부한다(닫힌 쪽, <c>literal_mask_unavailable</c>).
    /// 실행·저장 카드·새 탭·이력 열기·바인드 목록(이름·형식)은 SQL 글을 돌려주지 않는다.
    /// </summary>
    private static bool ReturnsRunSqlText(string toolName) =>
        toolName is not (AppToolNames.NewTab or AppToolNames.RunTab or AppToolNames.ExportResult or AppToolNames.GetBinds or AppToolNames.SetBinds or AssistantRunTools.OpenHistory);

    /// <summary>
    /// 바인드 값(<c>binds</c> 의 값, <c>{"value": …}</c> 의 value) 중 글 전체가 이 사전의 자리표시 하나(<c>:v1</c>, 따옴표로 감싼 <c>':v1'</c>)인 것을 원래 값으로 되돌린다.
    /// 문자열 리터럴은 따옴표를 벗기고(<c>''</c> → <c>'</c>), <c>DATE '…'</c>·<c>TIMESTAMP '…'</c> 는 안의 글만 쓴다. 앞의 <c>:</c> 가 없는 글(<c>v1</c>)은 값 그대로 둔다.
    /// 사전의 모양인데 사전에 없으면 <c>literal_unknown</c> 으로 거부한다(지어낸 값을 넣지 않는다).
    /// </summary>
    private static GateOutcome? RestoreBindValues(JsonObject binds, LiteralVault vault)
    {
        foreach (var (name, node) in binds.ToList())
        {
            var typed = node as JsonObject;
            var value = typed is null ? node : typed["value"];
            if (value is not JsonValue v || !v.TryGetValue<string>(out var text))
            {
                continue;
            }

            var token = text.Trim();
            if (token.Length > 2 && token[0] == '\'' && token[^1] == '\'')
            {
                token = token[1..^1];
            }

            if (!token.StartsWith(':') || !vault.IsOwnPlaceholder(token))
            {
                continue;
            }

            if (!vault.TryGetRaw(token, out var raw))
            {
                return Deny("literal_unknown", $"The bind value uses the placeholder '{Clip(token, 40)}' that this chat did not create; use only the placeholders that appear in the statement you were given.");
            }

            var restored = JsonValue.Create(BindLiteralText(raw));
            if (typed is null)
            {
                binds[name] = restored;
            }
            else
            {
                typed["value"] = restored;
            }
        }

        return null;
    }

    /// <summary>SQL 리터럴 토큰 → 바인드 창 글: <c>'a''b'</c> → <c>a'b</c>, <c>DATE '2026-01-01'</c> → <c>2026-01-01</c>, 숫자는 그대로.</summary>
    private static string BindLiteralText(string raw)
    {
        var text = raw.Trim();
        var quote = text.IndexOf('\'');
        if (quote < 0 || text[^1] != '\'' || text.Length - quote < 2)
        {
            return text;
        }

        var head = text[..quote].Trim();
        return head.Length == 0 || head.Equals("DATE", StringComparison.OrdinalIgnoreCase) || head.Equals("TIMESTAMP", StringComparison.OrdinalIgnoreCase)
            || head.Equals("N", StringComparison.OrdinalIgnoreCase)
            ? text[(quote + 1)..^1].Replace("''", "'", StringComparison.Ordinal)
            : text;
    }

    private IAssistantRunScopes? RunScopes() =>
        _assistantRunScopes ??= _services?.GetService(typeof(IAssistantRunScopes)) as IAssistantRunScopes;

    /// <summary>
    /// 인자 정리를 마친 실행·결과 도구 호출. 폐기 검사·감사·<see cref="ToolCompleted"/>·한 번에 하나 처리는 부르는 쪽이 다른 도구와 같게 한다.
    /// 앱 도구(<see cref="EvaluateAssistantAsync"/>)와 달리 결과의 행 값과 SQL 글을 가린다.
    /// </summary>
    private async ValueTask<GateOutcome> EvaluateAssistantRunAsync(
        AgentSession session, AgentToolDefinition tool, CallState state, CancellationToken ct, CancellationToken token)
    {
        var scope = (RunScopes() is { } scopes ? await scopes.FindAsync(session.RunId, token).ConfigureAwait(false) : null) ?? AssistantRunScope.None;
        var connection = scope.Connection;
        state.LocalAi = scope.Grant.LocalModel;
        if (connection is { Level: AiAccessLevel.Off })
        {
            return Deny(AgentErrorCodes.Level, "AI access is turned off for the connection of this chat.");
        }

        if (tool.MinimumLevel > AiAccessLevel.Off && (connection is null || connection.Level < tool.MinimumLevel))
        {
            return Deny(AgentErrorCodes.Level, $"The access level of the connection of this chat ({connection?.Level ?? AiAccessLevel.Off}) does not allow this tool.");
        }

        // 가리는 대화: 모델이 쓴 SQL 글의 자리표시(:v1)를 원래 값으로 되돌린다. 사전에 없는 자리표시는 거부한다(지어낸 값을 쓰지 않는다).
        var literals = scope.MaskLiterals ? scope.Literals : null;
        if (literals is not null && _masker is null)
        {
            return Deny(AgentErrorCodes.LiteralMaskUnavailable, "Literal masking is required for this chat but is not available; SQL tools are disabled.");
        }

        if (literals is null && scope.MaskLiterals && ReturnsRunSqlText(tool.Name))
        {
            return Deny(AgentErrorCodes.LiteralMaskUnavailable, "Literal masking is required for this chat but is not available; this tool is disabled.");
        }

        if (literals is not null)
        {
            state.LiteralMasking = true;
            foreach (var name in RunTextArguments)
            {
                if (TryGetString(state.Clean, name, out var text))
                {
                    var restored = _masker!.Restore(text, literals);
                    if (!restored.Succeeded)
                    {
                        return UnknownLiteral(restored);
                    }

                    state.Clean[name] = JsonValue.Create(restored.Text);
                }
            }

            if (state.Clean[AppFields.Binds] is JsonObject binds && RestoreBindValues(binds, literals) is { } unknown)
            {
                return unknown;
            }
        }

        AgentToolOutput? output;
        try
        {
            if (AssistantHandlerMap().TryGetValue(tool.Name, out var assistant))
            {
                // 카드를 넣는 앱 안 처리자(실행·저장·새 탭): 대화 범위는 처리자가 같은 실행 id 로 다시 읽는다.
                output = await assistant.ExecuteAsync(new AssistantToolInvocation(session, state.Clean), token).ConfigureAwait(false);
            }
            else if (AssistantRunPolicy.NeedsChatHandler(tool.Safety))
            {
                // 실행·쓰기·새 탭 등급은 카드를 넣는 앱 안 처리자로만 간다: 그 처리자가 없다고 같은 이름의 외부 처리자로 바로 실행하지 않는다(닫힌 쪽).
                return Fail(AgentErrorCodes.NotImplemented, "This tool is not available in this chat right now.");
            }
            else if (AppHandlerMap().TryGetValue(tool.Name, out var app))
            {
                // 외부 연결 처리자를 대화 범위의 허가로 부른다(탭은 대화의 접속만, 수준·가림은 그 접속 값).
                output = await app.ExecuteAsync(new AppToolInvocation(scope.Grant, AssistantRunPolicy.Client, state.Clean, connection), token).ConfigureAwait(false);
            }
            else
            {
                return Fail(AgentErrorCodes.NotImplemented, "This tool is not implemented yet.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException && session.IsRevoked)
            {
                return Deny(AgentErrorCodes.RunRevoked, "This run has ended and no longer accepts tool calls.");
            }

            // 탭 글·파일 경로가 섞일 수 있다. 수준과 관계없이 형 이름만 보이고 원문은 로그에 남긴다.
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

        // 결과 가림: 처리자가 알린 탭 접속(없으면 대화의 접속)의 값 수준으로 행 값을, 대화 사전으로 SQL 글을 가린다.
        var result = output.Result?.DeepClone() ?? new JsonObject();
        var used = output.ProfileId is { } profileId ? scope.Grant.FindConnection(profileId) : connection;
        var dataLevel = AiAccessPolicy.DataLevel(used?.Level ?? AiAccessLevel.Off, scope.Grant.LocalModel);
        var removed = MaskRowValues(ref result, tool.Name, dataLevel, state.Clean, scope.Grant.LocalModel || used is { MaskSensitiveColumns: false });
        if (literals is not null)
        {
            if (!IsMaskableShape(result))
            {
                return Deny(AgentErrorCodes.UnsafeResult, "The tool result has a shape whose SQL text cannot be masked; it was withheld.");
            }

            MaskSqlTextFields(ref result, literals);
        }

        if (dataLevel < AiAccessLevel.QueryRows && !IsMaskableShape(result))
        {
            return Deny(AgentErrorCodes.UnsafeResult, "The tool result has a shape whose row values cannot be masked; it was withheld.");
        }

        return AppResultOutcome(result, removed, output);
    }
}
