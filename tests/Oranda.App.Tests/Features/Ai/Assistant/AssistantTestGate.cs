using System.Text.Json.Nodes;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.Sessions;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>앱 도구 시험이 함께 쓰는 진짜 <see cref="AgentGate"/>: DB 세션은 세기만 하고 감사는 버린다.</summary>
internal static class AssistantTestGate
{
    public static AgentGate Create(CountingDatabase database, IEnumerable<IAssistantToolHandler> handlers, params IAgentToolHandler[] databaseHandlers) =>
        new(database, new NoReferences(), databaseHandlers, new NoAudit()) { AssistantHandlers = handlers };

    /// <summary>실행·결과 도구용: 대화 범위와 리터럴 가림을 넣는다.</summary>
    public static AgentGate Create(
        CountingDatabase database, IEnumerable<IAssistantToolHandler> handlers, ISqlLiteralMasker? masker, IAssistantRunScopes runScopes, IEnumerable<IAppToolHandler>? appHandlers = null) =>
        new(database, new NoReferences(), [], new NoAudit(), masker: masker) { AssistantHandlers = handlers, AssistantRunScopes = runScopes, AppHandlers = appHandlers ?? [] };

    private sealed class NoReferences : IStatementReferenceExtractor
    {
        public ValueTask<AgentStatementInfo> AnalyzeAsync(ISession db, string sql, string? defaultSchema, CancellationToken ct) =>
            ValueTask.FromResult(new AgentStatementInfo(StatementKind.Query, false, [], 1));

        public ValueTask<AgentObjectRef?> ResolveAsync(ISession db, string name, string? defaultSchema, CancellationToken ct) => ValueTask.FromResult<AgentObjectRef?>(null);

        public ValueTask<IReadOnlyList<AgentObjectRef>> GetRelatedAsync(ISession db, IReadOnlyList<AgentObjectRef> objects, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<AgentObjectRef>>([]);
    }

    private sealed class NoAudit : IAgentAuditStore
    {
        public ValueTask AppendAsync(AgentAuditEntry entry, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask<IReadOnlyList<AgentAuditEntry>> ListRecentAsync(int limit, Guid? profileId, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<AgentAuditEntry>>([]);
    }
}

/// <summary>DB 세션을 몇 번 얻었는지 센다(앱에서는 여기서 비밀번호 창이 뜰 수 있다).</summary>
internal sealed class CountingDatabase : IAgentSessionSource
{
    public int Acquired { get; private set; }

    public AgentSession? Find(string runId) => null;

    public ValueTask<ISession> AcquireDbSessionAsync(AgentSession session, CancellationToken ct)
    {
        Acquired++;
        return ValueTask.FromResult<ISession>(new Oranda.Testing.FakeSession());
    }
}

/// <summary>받은 호출을 기록하고 정해 둔 답을 내는 앱 도구 처리자.</summary>
internal sealed class FakeAssistantHandler(string toolName, Func<AssistantToolInvocation, AgentToolOutput>? reply = null) : IAssistantToolHandler
{
    public string ToolName { get; } = toolName;

    public List<AssistantToolInvocation> Calls { get; } = [];

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct)
    {
        Calls.Add(invocation);
        return ValueTask.FromResult(reply?.Invoke(invocation) ?? AgentToolOutput.Ok(new JsonObject { ["ok"] = true }));
    }
}
