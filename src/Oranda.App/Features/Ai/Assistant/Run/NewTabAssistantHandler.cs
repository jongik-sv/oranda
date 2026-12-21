using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.External.Editor;
using Oranda.App.Features.Ai.External.Run;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;
using Oranda.Core.Connection;

namespace Oranda.App.Features.Ai.Assistant.Run;

/// <summary>
/// 앱 안 대화의 <c>new_tab</c>: 대화의 접속에 묶인 새 SQL 탭을 연다(실행하지 않는다). 외부 연결의 새 탭과 같은 서비스(<see cref="ExternalEditorService.NewTab"/>: 제목 「AI·」·변경문 검토 띠·1분 10개)를 쓴다.
/// 외부 연결과 달리 운영 접속에도 연다 — 사람이 카드로 실행할 SELECT 를 쓰는 자리라서다. 다만 운영 접속에는 변경문(DML·DDL·PL/SQL)을 쓰지 않는다(사용자 결정 2026-12-21).
/// 결과에 탭 이름을 싣지 않는다(id 와 판만).
/// </summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class NewTabAssistantHandler(ExternalEditorService service, AssistantCardHost cards, IServiceProvider services) : IAssistantToolHandler
{
    private readonly ExternalEditorService _service = service ?? throw new ArgumentNullException(nameof(service));
    private readonly AssistantCardHost _cards = cards ?? throw new ArgumentNullException(nameof(cards));

    public string ToolName => AppToolNames.NewTab;

    internal Func<Guid, CancellationToken, Task<ConnectionProfile?>> Profiles { get; set; } = (id, ct) => AssistantRunScopes.ProfileAsync(services, id, ct);

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct) => AppToolOutputs.Guard(async () =>
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var text = AppToolArgs.RequiredText(invocation.Arguments, AppFields.Text, allowEmpty: true);
        var title = AppToolArgs.Text(invocation.Arguments, AppFields.Title);
        var (scope, _) = await AssistantRunTargets.ScopeAsync(_cards.Runs, invocation.Session.RunId, Profiles, ct).ConfigureAwait(false);
        return await ExternalRunSupport.OnUiAsync(() => Task.FromResult(Open(_service, scope, text, title))).ConfigureAwait(false);
    });

    /// <summary>대화의 접속에 새 탭을 연다(UI 스레드). 운영 접속이면 DML·DDL·PL/SQL 은 거부한다(<c>open_history</c> 도 같은 규칙).</summary>
    internal static AgentToolOutput Open(ExternalEditorService service, AssistantRunScope scope, string text, string? title)
    {
        var connection = scope.Connection;
        if (connection is { Environment: ConnectionEnvironment.Production } && ExternalEditorService.HasChangeStatement(text))
        {
            return AppToolOutputs.Deny(AgentErrorCodes.Environment, AssistantRunMessages.ProductionChange) with { ProfileId = connection.ProfileId };
        }

        var result = service.NewTab(new ChatTabAccess(connection?.ProfileId), text, title, connection?.ProfileId, AssistantRunPolicy.Client);
        if (!result.IsOk)
        {
            return AppToolOutputs.Deny(result.Error ?? AgentErrorCodes.ToolFailed, result.Message ?? "The editor refused the call.");
        }

        return AgentToolOutput.Ok(new JsonObject { ["tab_id"] = result.Value!.TabId.ToString(), ["version"] = result.Value.Version }) with { ProfileId = connection?.ProfileId };
    }

    /// <summary>대화의 접속(또는 접속 없는 탭)에만 새 탭을 연다.</summary>
    private sealed class ChatTabAccess(Guid? chat) : IExternalTabAccess
    {
        public bool CanReadText(Guid? connectionProfileId) => connectionProfileId is null || connectionProfileId == chat;
    }
}
