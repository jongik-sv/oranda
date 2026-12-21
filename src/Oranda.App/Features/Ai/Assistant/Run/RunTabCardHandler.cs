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
/// 앱 안 대화의 <c>run_tab</c>(사용자 결정 2026-12-21): 실행하지 않는다. 대화의 접속 탭이고 SELECT 한 문장이면 대화에 「실행」 카드를 넣고 <c>needs_user</c> 를 바로 돌려준다.
/// 사람이 누르면 외부 연결의 <see cref="RunTabHandler"/> 와 같은 길(그 탭 결과 그리드·출처 Agent·문장 가드·시간 상한)로 실행하고, 결과는 카드에만 보인다.
/// 누를 때 카드를 만들 때의 판(<c>base_version</c>)을 넘겨, 그사이 탭 글이 바뀌었으면 실행하지 않는다(사람이 본 문장만 돈다).
/// </summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class RunTabCardHandler(AssistantCardHost cards, IServiceProvider services) : IAssistantToolHandler
{
    private readonly AssistantCardHost _cards = cards ?? throw new ArgumentNullException(nameof(cards));

    public string ToolName => AppToolNames.RunTab;

    /// <summary>사람이 누를 때 부르는 실행 처리자(시험이 부품을 바꾼다).</summary>
    internal RunTabHandler Runner { get; set; } = new(services);

    /// <summary>편집기 호스트. 기본은 프로세스의 호스트.</summary>
    internal SqlEditorHost? Host { get; set; }

    /// <summary>접속 id → 지금 프로필(기본: 접속 저장소).</summary>
    internal Func<Guid, CancellationToken, Task<ConnectionProfile?>> Profiles { get; set; } = (id, ct) => AssistantRunScopes.ProfileAsync(services, id, ct);

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct) => AppToolOutputs.Guard(async () =>
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var args = invocation.Arguments;
        var tabId = AppToolArgs.Text(args, AppFields.Tab);
        var range = AppToolArgs.Text(args, AppFields.Range) ?? AppToolValues.Scopes.Document;
        if (range is not (AppToolValues.Scopes.Document or AppToolValues.Scopes.Statement))
        {
            throw new AppToolArgumentException(AppFields.Range, "must be document or statement");
        }

        var runId = invocation.Session.RunId;
        var (scope, info) = await AssistantRunTargets.ScopeAsync(_cards.Runs, runId, Profiles, ct).ConfigureAwait(false);
        return await ExternalRunSupport.OnUiAsync(() => Task.FromResult(Offer(runId, scope, info, tabId, range == AppToolValues.Scopes.Statement))).ConfigureAwait(false);
    });

    private AgentToolOutput Offer(string runId, AssistantRunScope scope, AssistantRunInfo? info, string? tabId, bool caretStatement)
    {
        var target = AssistantRunTargets.Resolve(Host ?? SqlEditorHost.Current, scope, tabId);
        if (target.Denial is { } denied)
        {
            return denied;
        }

        var tab = target.Tab!;
        if (AssistantRunTargets.CheckStatement(tab, caretStatement) is { } bad)
        {
            return bad with { ProfileId = tab.ConnectionProfileId };
        }

        var version = tab.Version;
        var note = AssistantRunText.L(caretStatement ? AssistantRunText.RunNoteStatement : AssistantRunText.RunNote)
            + (target.Connection!.Environment == ConnectionEnvironment.Production ? " " + AssistantRunText.L(AssistantRunText.ProductionNote) : string.Empty);
        var card = new AssistantActionCard(
            AssistantRunText.L(AssistantRunText.RunTitle),
            tab.Title,
            caretStatement ? null : AssistantRunTargets.Preview(tab.Text),
            note,
            AssistantRunText.L(AssistantRunText.Run),
            ct => PressAsync(runId, info!, tab.TabId, version, caretStatement, ct))
        {
            Request = (ToolName, tab.TabId, version, caretStatement),
        };

        return _cards.TryAdd(runId, card)
            ? AssistantRunTargets.NeedsUser(tab, "run")
            : AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, AssistantRunMessages.NoChat);
    }

    /// <summary>「실행」: 범위를 지금 프로필로 다시 만들고 탭·접속을 다시 본 뒤 실행 처리자를 부른다.</summary>
    private async Task<AssistantActionResult> PressAsync(string runId, AssistantRunInfo info, Guid tabId, long version, bool caretStatement, CancellationToken ct)
    {
        var scope = await AssistantRunTargets.ReloadAsync(runId, info, Profiles, ct).ConfigureAwait(true);
        var target = AssistantRunTargets.Resolve(Host ?? SqlEditorHost.Current, scope, tabId.ToString());
        if (target.Denial is { } denied)
        {
            return Describe(denied);
        }

        var args = new JsonObject
        {
            [AppFields.Tab] = tabId.ToString(),
            [AppFields.BaseVersion] = version,
            [AppFields.Range] = caretStatement ? AppToolValues.Scopes.Statement : AppToolValues.Scopes.Document,
        };
        var output = await Runner.ExecuteAsync(AssistantRunTargets.HumanCall(scope, target.Connection!, args), ct).ConfigureAwait(true);
        return Describe(output);
    }

    /// <summary>실행 처리자의 결과를 카드 알림으로. 다시 누르면 될 수 있는 것(접속·바쁨·바인드·취소)은 단추를 남긴다.</summary>
    internal static AssistantActionResult Describe(AgentToolOutput output)
    {
        if (output.IsError)
        {
            return output.ErrorCode switch
            {
                AgentErrorCodes.TabNotFound => new(AssistantRunText.L(AssistantRunText.TabGone), true),
                AgentErrorCodes.Connection or AgentErrorCodes.ConnectionRequired => new(AssistantRunText.L(AssistantRunText.NotConnected), false),
                AgentErrorCodes.TabBusy => new(AssistantRunText.L(AssistantRunText.Busy), false),
                AgentErrorCodes.InvalidArguments => new(AssistantRunText.L(AssistantRunText.MissingBinds), false),
                AgentErrorCodes.SqlUnsafe or AgentErrorCodes.SqlNotSingleQuery or AgentErrorCodes.SqlSchemaUnresolved or AgentErrorCodes.NoStatement
                    => new(AssistantRunText.L(AssistantRunText.NotSelect), true),
                AgentErrorCodes.Level or AgentErrorCodes.Environment or AgentErrorCodes.Locked => new(AssistantRunText.L(AssistantRunText.NotAllowed), true),
                var code => new(AssistantRunText.F(AssistantRunText.NotDone, code), false),
            };
        }

        var result = output.Result;
        var fetched = result?["fetched"] is JsonValue f && f.TryGetValue<long>(out var n) ? n : 0;
        var more = result?["more"] is JsonValue m && m.TryGetValue<bool>(out var b) && b;
        return (result?["status"] as JsonValue)?.GetValue<string>() switch
        {
            AppToolValues.RunStatus.Succeeded => new(AssistantRunText.F(more ? AssistantRunText.RanMore : AssistantRunText.Ran, fetched), true),
            AppToolValues.RunStatus.Canceled => new(AssistantRunText.L(AssistantRunText.RunCanceled), false),
            AppToolValues.RunStatus.Stale => new(AssistantRunText.L(AssistantRunText.Stale), true),
            _ => new(AssistantRunText.L(AssistantRunText.RunFailed), true),
        };
    }
}
