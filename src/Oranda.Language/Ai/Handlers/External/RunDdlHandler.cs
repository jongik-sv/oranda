using System.Diagnostics;
using System.Text.Json.Nodes;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.History;
using Oranda.Core.Language;
using Oranda.Language.Errors;
using Oranda.Language.Lexing;

namespace Oranda.Language.Ai.Handlers.External;

/// <summary>
/// <c>run_ddl</c>(D-073): 운영이 아닌 접속에서 DDL 한 문장을 에이전트 세션으로 실행한다.
/// <list type="bullet">
/// <item>게이트가 운영을 먼저 거부하고(<see cref="AgentToolDefinition.NeverProduction"/>), 처리자가 환경·읽기 전용·문장을 다시 보고,
/// 정책 규칙 0 이 같은 허용 목록(<see cref="AgentDdl"/>)으로 한 번 더 본다.</item>
/// <item>바인드·치환 변수가 있는 문장은 거부한다(값을 묻는 창을 띄우지 않는다).</item>
/// <item>확인이 필요한 문장(시험 접속의 DROP)은 사람에게 묻는 지금 규칙 그대로다. <c>timeout_s</c> 가 지난 뒤 사람이 승인해도 실행하지 않는다(명령 잠금에서 취소). 확인 창은 닫히지 않으므로 응답은 사람이 답한 뒤에 온다.</item>
/// </list>
/// </summary>
[OrandaService(typeof(IAgentToolHandler))]
internal sealed class RunDdlHandler(IExecutionService execution) : ExternalDbHandlerBase
{
    private static readonly IReadOnlyDictionary<string, BindValue> NoBinds = new Dictionary<string, BindValue>();

    public override string ToolName => AppToolNames.RunDdl;

    protected override async Task<JsonNode> RunAsync(AgentToolInvocation inv, CancellationToken ct)
    {
        var sql = AppToolArgs.RequiredText(inv.Arguments, AgentFields.Sql);
        var timeout = AppToolArgs.Number(inv.Arguments, AppFields.TimeoutSeconds, AppToolValues.DefaultTimeoutSeconds, 1, AppToolValues.MaxTimeoutSeconds);

        if (!inv.Session.Run.External)
        {
            throw new ExternalToolException(AgentErrorCodes.NotAllowed, ExternalToolText.QueryDenied);
        }

        // 실행 범위의 접속(시작 때 사본)과 실제 DB 세션의 접속이 둘 다 운영이 아니어야 한다.
        if (!AgentDdl.IsAllowedIn(inv.Session.Profile.Environment) || !AgentDdl.IsAllowedIn(inv.Db.Profile.Environment))
        {
            throw new ExternalToolException(AgentErrorCodes.Environment, ExternalToolText.DdlProduction);
        }

        // 에이전트 DDL 은 게이트의 SELECT 검사를 지나지 않아 MayExecuteSql 이 거짓이다. 수준은 여기서 본다.
        if (inv.Session.Level < AiAccessLevel.Query)
        {
            throw new ExternalToolException(AgentErrorCodes.Level, ExternalToolText.DdlLevel);
        }

        if (inv.Session.Profile.ReadOnly || inv.Db.Profile.ReadOnly)
        {
            throw new ExternalToolException(AgentErrorCodes.ReadOnly, ExternalToolText.DdlReadOnly);
        }

        var all = StatementSplitter.Split(sql, SplitOptions.Default);
        if (all.Count != 1 || !AgentDdl.IsAllowedStatement(all[0]))
        {
            throw new ExternalToolException(AgentErrorCodes.SqlNotDdl, ExternalToolText.DdlNotAllowed);
        }

        var stmt = all[0];
        if (stmt.BindNames.Count > 0 || stmt.SubstitutionNames.Count > 0)
        {
            throw new ExternalToolException(AgentErrorCodes.SqlNotDdl, ExternalToolText.DdlVariables);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(timeout));
        var clock = Stopwatch.StartNew();
        ExecutionResult result;
        try
        {
            result = await execution.ExecuteAsync(
                inv.Db, stmt, NoBinds, new ExecutionOptions { Source = HistorySource.Agent, AgentDdl = true }, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && limit.IsCancellationRequested)
        {
            throw new ExternalToolException(AgentErrorCodes.Canceled, ExternalToolText.DdlTimeout);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new ExternalToolException(AgentErrorCodes.ToolFailed, ExternalToolText.DdlFailed(DbErrorClassification.CodeOf(ex)), ex);
        }

        switch (result.Status)
        {
            case ExecutionStatus.Succeeded:
                return new JsonObject
                {
                    ["status"] = AppToolValues.RunStatus.Succeeded,
                    ["verb"] = stmt.Verb,
                    ["elapsed_ms"] = clock.ElapsedMilliseconds,
                };
            case ExecutionStatus.Denied:
                throw new ExternalToolException(AgentErrorCodes.NotAllowed, ExternalToolText.QueryDenied);
            case ExecutionStatus.Cancelled:
                ct.ThrowIfCancellationRequested();
                throw new ExternalToolException(AgentErrorCodes.Canceled, limit.IsCancellationRequested ? ExternalToolText.DdlTimeout : ExternalToolText.DdlCanceled);
            default:
                throw new ExternalToolException(
                    AgentErrorCodes.ToolFailed, ExternalToolText.DdlFailed(result.Error?.Code),
                    result.Error is { } e ? new InvalidOperationException(e.Code + ": " + e.Message) : null);
        }
    }
}
