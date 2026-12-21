using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.External.Editor;
using Oranda.App.Features.Ai.External.Run;
using Oranda.App.Features.Execution;
using Oranda.App.Features.SqlEditor;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;
using Oranda.Core.Connection;

namespace Oranda.App.Features.Ai.Assistant.Run;

/// <summary>
/// 앱 안 대화의 <c>get_binds</c>: 탭을 주지 않으면 앞에 있는 SQL 탭. 외부 <c>get_binds</c> 와 같은 모양·같은 가림(값은 행 값 수준에서만, 비밀 이름은 값 없음)을
/// 대화 범위의 허가(대화의 접속 하나)로 만든다. 다른 접속의 탭과 탭 글을 읽을 수 없는 허가(운영 + 클라우드 모델, 끔)는 <c>get_tab</c> 과 같은 코드로 거부한다.
/// </summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class GetBindsAssistantHandler(AssistantCardHost cards, IServiceProvider services) : IAssistantToolHandler
{
    private readonly AssistantCardHost _cards = cards ?? throw new ArgumentNullException(nameof(cards));

    public string ToolName => AppToolNames.GetBinds;

    internal SqlEditorHost? Host { get; set; }

    internal Func<Guid, CancellationToken, Task<ConnectionProfile?>> Profiles { get; set; } = (id, ct) => AssistantRunScopes.ProfileAsync(services, id, ct);

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct) => AppToolOutputs.Guard(async () =>
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var tabId = AppToolArgs.Text(invocation.Arguments, AppFields.Tab);
        var (scope, _) = await AssistantRunTargets.ScopeAsync(_cards.Runs, invocation.Session.RunId, Profiles, ct).ConfigureAwait(false);
        return await ExternalRunSupport.OnUiAsync(() => Task.FromResult(Read(scope, tabId))).ConfigureAwait(false);
    });

    private AgentToolOutput Read(AssistantRunScope scope, string? tabId)
    {
        var (tab, denied) = AssistantRunTargets.Pick(Host ?? SqlEditorHost.Current, scope, tabId);
        if (denied is not null)
        {
            return denied;
        }

        if (ExternalBindFill.RefuseUnreadable(scope.Grant, tab!) is { } unreadable)
        {
            return unreadable with { ProfileId = tab!.ConnectionProfileId };
        }

        var shown = ExternalEditorService.DescribeBinds(new GrantTabAccess(scope.Grant), tab!);
        return AgentToolOutput.Ok(new JsonObject { ["binds"] = GetBindsToolHandler.BindsJson(shown) }) with { ProfileId = tab!.ConnectionProfileId };
    }
}

/// <summary>
/// 앱 안 대화의 <c>set_binds</c>: 탭의 「바인드 변수」 목록에 값을 넣는다. 실행하지 않고 카드도 없다(사람이 바인드 창에서 값을 보고, 실행은 「실행」 카드나 사람이 한다).
/// <list type="bullet">
/// <item>대상은 실행 카드와 같다(<see cref="AssistantRunTargets.Resolve"/>: 대화의 접속 탭, 수준 끔·운영 실행 금지면 거부). 모델이 행을 받지 않으므로 수준 Query 를 요구하지 않는다.</item>
/// <item>탭 글을 읽을 수 없는 허가(운영 + 클라우드 모델)는 외부와 같게 거부한다(결정 ③ — <c>bind_invalid</c> 로 이름을 더듬지 못하게).</item>
/// <item><c>base_version</c> 이 지금 판과 다르면 넣지 않고 <c>stale</c>. 값 검사·넣기는 외부 <c>set_binds</c> 와 같은 <see cref="ExternalBindFill"/>.</item>
/// <item>사람이 보는 표시: 바인드 창의 값, 탭 띠 「Oranda AI 가 바인드 값 N개를 채웠습니다」, 메시지 창 한 줄.</item>
/// </list>
/// </summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class SetBindsAssistantHandler(AssistantCardHost cards, IServiceProvider services) : IAssistantToolHandler
{
    private readonly AssistantCardHost _cards = cards ?? throw new ArgumentNullException(nameof(cards));

    public string ToolName => AppToolNames.SetBinds;

    internal SqlEditorHost? Host { get; set; }

    /// <summary>메시지 창 줄을 남길 부품(시험이 바꾼다). 없으면 메시지 창 줄 없이 넣는다.</summary>
    internal ExternalRunParts? Parts { get; set; }

    internal Func<Guid, CancellationToken, Task<ConnectionProfile?>> Profiles { get; set; } = (id, ct) => AssistantRunScopes.ProfileAsync(services, id, ct);

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct) => AppToolOutputs.Guard(async () =>
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var args = invocation.Arguments;
        var tabId = AppToolArgs.Text(args, AppFields.Tab);
        var baseVersion = args.ContainsKey(AppFields.BaseVersion) ? (long?)AppToolArgs.Number(args, AppFields.BaseVersion, 0, 0) : null;
        var binds = ExternalBindFill.Arg(args) ?? throw new AppToolArgumentException(AppFields.Binds, "is required");
        var (scope, _) = await AssistantRunTargets.ScopeAsync(_cards.Runs, invocation.Session.RunId, Profiles, ct).ConfigureAwait(false);
        Parts ??= ExternalRunParts.From(services);
        return await ExternalRunSupport.OnUiAsync(() => Task.FromResult(Set(scope, tabId, baseVersion, binds))).ConfigureAwait(false);
    });

    private AgentToolOutput Set(AssistantRunScope scope, string? tabId, long? baseVersion, JsonObject binds)
    {
        var target = AssistantRunTargets.Resolve(Host ?? SqlEditorHost.Current, scope, tabId);
        var output = target.Denial ?? SetOn(scope, target.Tab!, baseVersion, binds);
        return output with { ProfileId = target.Tab?.ConnectionProfileId };
    }

    private AgentToolOutput SetOn(AssistantRunScope scope, SqlEditorViewModel tab, long? baseVersion, JsonObject binds)
    {
        if (ExternalBindFill.RefuseUnreadable(scope.Grant, tab) is { } unreadable)
        {
            return unreadable;
        }

        if (baseVersion is { } expected && expected != tab.Version)
        {
            return AgentToolOutput.Ok(new JsonObject { ["status"] = AppToolValues.BindStatus.Stale, ["version"] = tab.Version });
        }

        var plan = ExternalBindFill.Plan(tab, binds);
        if (plan.Denial is { } bad)
        {
            return bad;
        }

        var log = Parts?.Controller.Log;
        var names = ExternalBindFill.Apply(tab, plan, log is null ? null : line => log.AddMessage(MessageKind.Info, line), AssistantRunPolicy.Client);
        if (names.Count > 0)
        {
            ExternalRunSupport.ShowStatus(tab, new AgentBarItem(AgentBarItemKind.Notice, () => ExternalRunText.BindsSet(AssistantRunPolicy.Client, names.Count)));
        }

        var shown = ExternalEditorService.DescribeBinds(new GrantTabAccess(scope.Grant), tab);
        return AgentToolOutput.Ok(new JsonObject
        {
            ["status"] = AppToolValues.BindStatus.Set,
            ["version"] = tab.Version,
            ["binds"] = GetBindsToolHandler.BindsJson(shown),
        });
    }
}
