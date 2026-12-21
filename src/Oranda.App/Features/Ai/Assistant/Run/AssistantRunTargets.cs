using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.External.Results;
using Oranda.App.Features.SqlEditor;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.Language;
using Oranda.Language.Lexing;

namespace Oranda.App.Features.Ai.Assistant.Run;

/// <summary>실행 카드·저장 카드가 고른 탭과 그 접속(거부면 <see cref="Denial"/>).</summary>
internal sealed record AssistantRunTarget(SqlEditorViewModel? Tab, AgentGrantConnection? Connection, AgentToolOutput? Denial);

/// <summary>앱 안 실행·저장 처리자 공통: 범위 읽기, 탭 고르기(대화의 접속 탭만), 사람이 누른 실행의 호출 만들기.</summary>
internal static class AssistantRunTargets
{
    /// <summary>미리 보기로 카드에 보일 문장 앞부분의 최대 글자.</summary>
    private const int PreviewChars = 400;

    /// <summary>
    /// 이 실행의 범위를 지금 프로필로 만든다. 대화가 붙지 않았으면(차례가 끝났다) <see cref="AssistantRunScope.None"/>.
    /// </summary>
    public static async Task<(AssistantRunScope Scope, AssistantRunInfo? Info)> ScopeAsync(
        AssistantRunRegistry runs, string runId, Func<Guid, CancellationToken, Task<ConnectionProfile?>> profiles, CancellationToken ct)
    {
        if (runs.Find(runId) is not { } info)
        {
            return (AssistantRunScope.None, null);
        }

        return (await ReloadAsync(runId, info, profiles, ct).ConfigureAwait(true), info);
    }

    /// <summary>카드를 누를 때: 차례가 끝난 뒤라 등록부에는 없다. 카드가 쥔 값으로 지금 프로필을 다시 읽는다(수준·환경이 그사이 바뀌었을 수 있다).</summary>
    public static async Task<AssistantRunScope> ReloadAsync(string runId, AssistantRunInfo info, Func<Guid, CancellationToken, Task<ConnectionProfile?>> profiles, CancellationToken ct)
    {
        var profile = info.ConnectionId is { } id ? await profiles(id, ct).ConfigureAwait(true) : null;
        return AssistantRunScopes.ScopeOf(runId, info, profile);
    }

    /// <summary>
    /// 읽기 도구의 탭(UI 스레드): <paramref name="tabId"/> 가 없으면 앞에 있는 SQL 탭. 대화에 접속이 없으면 <c>connection_required</c>, 탭이 없으면 <c>tab_not_found</c>.
    /// 접속·잠김·수준은 부르는 쪽이 허가로 본다(실행 관문 <see cref="Resolve"/> 와 달리 운영 실행 금지를 보지 않는다).
    /// </summary>
    public static (SqlEditorViewModel? Tab, AgentToolOutput? Denial) Pick(SqlEditorHost host, AssistantRunScope scope, string? tabId)
    {
        if (scope.Connection is null)
        {
            return (null, AppToolOutputs.Deny(AgentErrorCodes.ConnectionRequired, AssistantRunMessages.ChatNoConnection));
        }

        var tab = tabId is null ? host.Active : ExternalToolSupport.FindTab(host, tabId);
        return tab is null
            ? (null, AppToolOutputs.Deny(AgentErrorCodes.TabNotFound, tabId is null ? AssistantRunMessages.NoActiveTab : AssistantRunMessages.TabNotFound))
            : (tab, null);
    }

    /// <summary>
    /// 탭을 고른다(UI 스레드): <paramref name="tabId"/> 가 없으면 앞에 있는 SQL 탭. 대화의 접속에 묶인 탭이어야 하고, 그 접속에서 사람이 실행할 수 있어야 한다
    /// (<see cref="AssistantRunPolicy.RunRefusal"/>). 접속 없는 탭은 새 탭으로 옮기게 한다(어느 접속에서 돌지 대화가 정하지 않는다).
    /// </summary>
    public static AssistantRunTarget Resolve(SqlEditorHost host, AssistantRunScope scope, string? tabId)
    {
        if (scope.Connection is null)
        {
            return new(null, null, AppToolOutputs.Deny(AgentErrorCodes.ConnectionRequired, AssistantRunMessages.ChatNoConnection));
        }

        var tab = tabId is null ? host.Active : ExternalToolSupport.FindTab(host, tabId);
        if (tab is null)
        {
            return new(null, null, AppToolOutputs.Deny(AgentErrorCodes.TabNotFound, tabId is null ? AssistantRunMessages.NoActiveTab : AssistantRunMessages.TabNotFound));
        }

        if (tab.ConnectionProfileId is not { } profileId)
        {
            return new(tab, null, AppToolOutputs.Deny(AgentErrorCodes.ConnectionRequired, AssistantRunMessages.Unbound));
        }

        if (scope.Grant.FindConnection(profileId) is not { } connection)
        {
            return new(tab, null, AppToolOutputs.Deny(AgentErrorCodes.Locked, AssistantRunMessages.OtherConnection));
        }

        return AssistantRunPolicy.RunRefusal(connection) switch
        {
            null => new(tab, connection, null),
            AgentErrorCodes.Level => new(tab, connection, AppToolOutputs.Deny(AgentErrorCodes.Level, AssistantRunMessages.LevelOff)),
            var code => new(tab, connection, AppToolOutputs.Deny(code, AssistantRunMessages.ProductionOff)),
        };
    }

    /// <summary>
    /// 카드를 만들기 전 문장 검사(실행은 다시 가드를 지난다): document 범위는 탭이 SELECT·WITH 한 문장이어야 한다. statement 범위는 커서 문장을 누를 때 고르므로 보지 않는다.
    /// </summary>
    public static AgentToolOutput? CheckStatement(SqlEditorViewModel tab, bool caretStatement)
    {
        if (caretStatement)
        {
            return null;
        }

        var all = StatementSplitter.Split(tab.Text, SplitOptions.Default);
        return all.Count switch
        {
            0 => AppToolOutputs.Deny(AgentErrorCodes.NoStatement, AssistantRunMessages.NoStatement),
            > 1 => AppToolOutputs.Deny(AgentErrorCodes.SqlNotSingleQuery, AssistantRunMessages.ManyStatements),
            _ when all[0].Kind != StatementKind.Query => AppToolOutputs.Deny(AgentErrorCodes.SqlNotSingleQuery, AssistantRunMessages.NotSelect),
            _ => null,
        };
    }

    /// <summary>카드에 보일 문장 앞부분(사람 화면에만). 길면 자르고 「…」.</summary>
    public static string Preview(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= PreviewChars ? trimmed : trimmed[..PreviewChars] + "…";
    }

    /// <summary>
    /// 사람이 누른 실행·저장의 처리자 호출: 그 접속 하나만 든 허가(수준은 <see cref="AssistantRunPolicy.ForHumanRun"/>). 결과는 카드에만 보인다.
    /// </summary>
    public static AppToolInvocation HumanCall(AssistantRunScope scope, AgentGrantConnection connection, JsonObject arguments) =>
        new(scope.Grant with { Connections = [AssistantRunPolicy.ForHumanRun(connection)] }, AssistantRunPolicy.Client, arguments);

    /// <summary>모델에게 돌려줄 「카드를 넣었다」 결과.</summary>
    public static AgentToolOutput NeedsUser(SqlEditorViewModel tab, string card) =>
        AgentToolOutput.Ok(new JsonObject
        {
            ["status"] = AssistantStatus.NeedsUser,
            ["card"] = card,
            ["tab_id"] = tab.TabId.ToString(),
            ["version"] = tab.Version,
        }) with { ProfileId = tab.ConnectionProfileId };
}
