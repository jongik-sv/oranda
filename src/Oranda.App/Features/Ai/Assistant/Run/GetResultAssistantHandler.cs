using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.External.Results;
using Oranda.App.Features.Ai.External.Run;
using Oranda.App.Features.SqlEditor;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;
using Oranda.Core.Connection;

namespace Oranda.App.Features.Ai.Assistant.Run;

/// <summary>
/// 앱 안 대화의 <c>get_result</c>(「결과 몇 건이야」): 탭을 주지 않으면 앞에 있는 SQL 탭을 고른 뒤 외부 연결의 <see cref="GetResultHandler"/> 를
/// 대화 범위의 허가(대화의 접속 하나)로 부른다. 수준·잠김·민감 열 가림은 그 처리자가, 행 값 지우기·리터럴 가림은 관문이 한 번 더 한다.
/// 사람이 누른 실행과 달리 수준을 올리지 않는다: 모델이 값을 받으므로 Query 미만이면 거부하고, 행 값은 QueryRows(로컬 모델이면 더 낮아도) 에서만 준다.
/// </summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class GetResultAssistantHandler(AssistantCardHost cards, IServiceProvider services) : IAssistantToolHandler
{
    private readonly AssistantCardHost _cards = cards ?? throw new ArgumentNullException(nameof(cards));

    public string ToolName => AppToolNames.GetResult;

    internal GetResultHandler Reader { get; set; } = new();

    internal SqlEditorHost? Host { get; set; }

    internal Func<Guid, CancellationToken, Task<ConnectionProfile?>> Profiles { get; set; } = (id, ct) => AssistantRunScopes.ProfileAsync(services, id, ct);

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct) => AppToolOutputs.Guard(async () =>
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var args = (JsonObject)invocation.Arguments.DeepClone();
        var tabId = AppToolArgs.Text(args, AppFields.Tab);
        var (scope, _) = await AssistantRunTargets.ScopeAsync(_cards.Runs, invocation.Session.RunId, Profiles, ct).ConfigureAwait(false);
        if (scope.Connection is null)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.ConnectionRequired, AssistantRunMessages.ChatNoConnection);
        }

        var host = Host ?? SqlEditorHost.Current;
        var tab = await ExternalRunSupport.OnUiAsync(() => Task.FromResult(tabId is null ? host.Active : ExternalToolSupport.FindTab(host, tabId))).ConfigureAwait(false);
        if (tab is null)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.TabNotFound, tabId is null ? AssistantRunMessages.NoActiveTab : AssistantRunMessages.TabNotFound);
        }

        args[AppFields.Tab] = tab.TabId.ToString();
        Reader.Host = host;
        return await Reader.ExecuteAsync(new AppToolInvocation(scope.Grant, AssistantRunPolicy.Client, args), ct).ConfigureAwait(false);
    });
}
