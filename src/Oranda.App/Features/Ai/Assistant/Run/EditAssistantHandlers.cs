using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.External.Editor;
using Oranda.App.Features.Ai.External.Run;
using Oranda.App.Features.SqlEditor;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;
using Oranda.Core.Connection;

namespace Oranda.App.Features.Ai.Assistant.Run;

/// <summary>
/// 앱 안 대화의 <c>check_sql</c>·<c>format_sql</c> 입력(「이 쿼리 정리하고 문법 봐줘」): <c>sql</c> 인자, 없으면 탭 글(탭을 주지 않으면 앞에 있는 SQL 탭).
/// 탭 글은 대화의 허가로 읽는다(<c>get_tab</c> 과 같은 규칙: 다른 접속은 잠김, 운영 + 클라우드 모델·끔은 거부, 접속 없는 탭은 거부).
/// 리터럴을 가리는 대화면 입력 글 전체를 대화 사전으로 가린 뒤 검사·정리한다: 결과(정리한 글·진단 메시지·위치)가 가린 글 기준이 되어 값이 모델에게 가지 않고,
/// 모델이 그 글을 <c>propose_edit</c> 로 보내면 관문이 자리표시를 원래 값으로 되돌린다. 가릴 수 없으면(사전 없음·읽지 못하는 글) 보내지 않는다.
/// </summary>
internal static class AssistantSqlInput
{
    /// <summary>탭 글을 읽는 최대 글자 수(<c>get_tab</c> 의 최대). 넘으면 일부만 검사·정리하지 않고 거부한다.</summary>
    private const int MaxChars = 50_000;

    public static async Task<(string? Text, ExternalTabContent? Tab, AgentToolOutput? Denial)> ReadAsync(
        ExternalEditorService service, AssistantRunScope scope, JsonObject args, ExternalTabScope tabScope, ISqlLiteralMasker? masker)
    {
        string text;
        ExternalTabContent? tab = null;
        if (AppToolArgs.Text(args, AgentFields.Sql) is { } sql)
        {
            text = sql;
        }
        else
        {
            var tabText = AppToolArgs.Text(args, AppFields.Tab);
            Guid? tabId = tabText is null ? null : Guid.TryParse(tabText.Trim(), out var id) ? id : Guid.Empty;
            var read = await ExternalRunSupport.OnUiAsync(() => Task.FromResult(service.GetTab(new GrantTabAccess(scope.Grant), tabId, tabScope, MaxChars))).ConfigureAwait(false);
            if (!read.IsOk)
            {
                return (null, null, AppToolOutputs.Deny(read.Error!, read.Message ?? AssistantRunMessages.TabNotFound));
            }

            tab = read.Value!;
            if (tab.Truncated)
            {
                return (null, tab, AppToolOutputs.Deny(AgentErrorCodes.ResultTooLarge, AssistantRunMessages.TabTooLong));
            }

            text = tab.Text;
        }

        if (!scope.MaskLiterals)
        {
            return (text, tab, null);
        }

        if (scope.Literals is not { } vault || masker is null)
        {
            return (null, tab, AppToolOutputs.Deny(AgentErrorCodes.LiteralMaskUnavailable, AssistantRunMessages.MaskUnavailable));
        }

        var masked = masker.Mask(text, vault);
        return masked.Succeeded
            ? (masked.Text, tab, null)
            : (null, tab, AppToolOutputs.Deny(AgentErrorCodes.LiteralMaskUnavailable, AssistantRunMessages.MaskFailed));
    }

    /// <summary>탭을 읽었으면 결과에 <c>tab_id</c>·<c>version</c> 을 붙이고 그 탭의 접속을 알린다(관문의 행 값 가림 기준).</summary>
    public static AgentToolOutput WithTab(AgentToolOutput output, ExternalTabContent? tab)
    {
        if (tab is null || output.IsError || output.Result is not { } result)
        {
            return output;
        }

        result["tab_id"] = tab.TabId.ToString();
        result["version"] = tab.Version;
        return output with { ProfileId = tab.ConnectionProfileId };
    }

    /// <summary>언어 도구 처리자(이름으로, 부를 때 꺼낸다 — 처리자끼리 생성자에서 서로 기대지 않게).</summary>
    public static IAppToolHandler? Tool(IServiceProvider services, string name) =>
        (services.GetService(typeof(IEnumerable<IAppToolHandler>)) as IEnumerable<IAppToolHandler> ?? []).FirstOrDefault(h => h.ToolName == name);
}

/// <summary>앱 안 대화의 <c>check_sql</c>: <see cref="AssistantSqlInput"/> 의 글을 언어 도구 <c>check_sql</c> 로 검사한다(DB 없음).</summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class CheckSqlAssistantHandler(ExternalEditorService service, AssistantCardHost cards, IServiceProvider services) : IAssistantToolHandler
{
    private readonly ExternalEditorService _service = service ?? throw new ArgumentNullException(nameof(service));
    private readonly AssistantCardHost _cards = cards ?? throw new ArgumentNullException(nameof(cards));

    public string ToolName => AppToolNames.CheckSql;

    /// <summary>언어 도구(시험이 바꾼다). 기본은 서비스의 처리자 목록에서 이름으로.</summary>
    internal Func<string, IAppToolHandler?> Tools { get; set; } = name => AssistantSqlInput.Tool(services, name);

    internal ISqlLiteralMasker? Masker { get; set; } = services.GetService(typeof(ISqlLiteralMasker)) as ISqlLiteralMasker;

    internal Func<Guid, CancellationToken, Task<ConnectionProfile?>> Profiles { get; set; } = (id, ct) => AssistantRunScopes.ProfileAsync(services, id, ct);

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct) => AppToolOutputs.Guard(async () =>
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var args = invocation.Arguments;
        var lint = AppToolArgs.Flag(args, AppFields.Lint, true);
        var (scope, _) = await AssistantRunTargets.ScopeAsync(_cards.Runs, invocation.Session.RunId, Profiles, ct).ConfigureAwait(false);
        var (text, tab, denied) = await AssistantSqlInput.ReadAsync(_service, scope, args, ExternalTabScope.Document, Masker).ConfigureAwait(false);
        if (denied is not null)
        {
            return denied;
        }

        if (Tools(AppToolNames.CheckSql) is not { } check)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.NotImplemented, AssistantRunMessages.LanguageMissing);
        }

        var output = await check.ExecuteAsync(new AppToolInvocation(scope.Grant, AssistantRunPolicy.Client, new JsonObject { [AgentFields.Sql] = text, [AppFields.Lint] = lint }), ct).ConfigureAwait(false);
        if (scope.MaskLiterals && scope.Literals is { } vault && output.Result?["binds"] is JsonArray binds)
        {
            // 가린 글의 자리표시(:v1)는 바인드가 아니다.
            foreach (var own in binds.Where(b => b is JsonValue v && v.TryGetValue<string>(out var name) && vault.IsOwnPlaceholder(":" + name.TrimStart(':'))).ToList())
            {
                binds.Remove(own);
            }
        }

        return AssistantSqlInput.WithTab(output, tab);
    });
}

/// <summary>앱 안 대화의 <c>format_sql</c>: <see cref="AssistantSqlInput"/> 의 글을 사용자 서식 설정으로 정리해 글로 돌려준다. 탭은 바꾸지 않는다.</summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class FormatSqlAssistantHandler(ExternalEditorService service, AssistantCardHost cards, IServiceProvider services) : IAssistantToolHandler
{
    private readonly ExternalEditorService _service = service ?? throw new ArgumentNullException(nameof(service));
    private readonly AssistantCardHost _cards = cards ?? throw new ArgumentNullException(nameof(cards));

    public string ToolName => AppToolNames.FormatSql;

    internal Func<string, IAppToolHandler?> Tools { get; set; } = name => AssistantSqlInput.Tool(services, name);

    internal ISqlLiteralMasker? Masker { get; set; } = services.GetService(typeof(ISqlLiteralMasker)) as ISqlLiteralMasker;

    internal Func<Guid, CancellationToken, Task<ConnectionProfile?>> Profiles { get; set; } = (id, ct) => AssistantRunScopes.ProfileAsync(services, id, ct);

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct) => AppToolOutputs.Guard(async () =>
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var args = invocation.Arguments;
        var tabScope = (AppToolArgs.Text(args, AppFields.Scope) ?? AppToolValues.Scopes.Document) switch
        {
            AppToolValues.Scopes.Document => ExternalTabScope.Document,
            AppToolValues.Scopes.Selection => ExternalTabScope.Selection,
            AppToolValues.Scopes.Statement => ExternalTabScope.Statement,
            _ => throw new AppToolArgumentException(AppFields.Scope, "must be document, selection or statement"),
        };
        var (scope, _) = await AssistantRunTargets.ScopeAsync(_cards.Runs, invocation.Session.RunId, Profiles, ct).ConfigureAwait(false);
        var (text, tab, denied) = await AssistantSqlInput.ReadAsync(_service, scope, args, tabScope, Masker).ConfigureAwait(false);
        if (denied is not null)
        {
            return denied;
        }

        if (Tools(AppToolNames.FormatSql) is not { } format)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.NotImplemented, AssistantRunMessages.LanguageMissing);
        }

        var output = await format.ExecuteAsync(new AppToolInvocation(scope.Grant, AssistantRunPolicy.Client, new JsonObject { [AgentFields.Sql] = text }), ct).ConfigureAwait(false);
        return AssistantSqlInput.WithTab(output, tab);
    });
}

/// <summary>
/// 앱 안 대화의 <c>propose_edit</c>: 외부 연결과 같은 제안(탭 위 알림 → 사람이 비교 창에서 받아들임·고침·거절, 받아들일 때만 탭이 바뀜, 되돌리기 한 번)을
/// 대화의 허가로 만든다. 대화는 답을 기다리지 않고 <c>pending</c> 을 바로 돌려준다(차례가 사람의 답을 막지 않게). 받아들인 글(<c>final_text</c>)은 모델에게 주지 않는다.
/// 가리는 대화: <c>new_text</c> 의 자리표시는 관문이 되돌린 뒤 온다. 제목·까닭은 사람에게 보이는 글이라 자리표시를 원래 값으로 바꿔 보인다.
/// </summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class ProposeEditAssistantHandler(ExternalEditorService service, AssistantCardHost cards, IServiceProvider services) : IAssistantToolHandler
{
    private readonly ExternalEditorService _service = service ?? throw new ArgumentNullException(nameof(service));
    private readonly AssistantCardHost _cards = cards ?? throw new ArgumentNullException(nameof(cards));

    public string ToolName => AppToolNames.ProposeEdit;

    internal SqlEditorHost? Host { get; set; }

    internal Func<Guid, CancellationToken, Task<ConnectionProfile?>> Profiles { get; set; } = (id, ct) => AssistantRunScopes.ProfileAsync(services, id, ct);

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct) => AppToolOutputs.Guard(async () =>
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var args = invocation.Arguments;
        var tabId = AppToolArgs.Text(args, AppFields.Tab);
        var baseVersion = AppToolArgs.Number(args, AppFields.BaseVersion, 0, 0);
        var newText = AppToolArgs.RequiredText(args, AppFields.NewText, allowEmpty: true);
        var parsed = AppToolArgs.Range(args, AppFields.Range, AppToolValues.Scopes.Document);
        var range = parsed.Keyword switch
        {
            null => ExternalRange.Of(parsed.Start, parsed.Length),
            AppToolValues.Scopes.Selection => ExternalRange.Selection,
            AppToolValues.Scopes.Statement => ExternalRange.Statement,
            AppToolValues.Scopes.Caret => ExternalRange.Caret,
            _ => ExternalRange.Document,
        };
        var (scope, _) = await AssistantRunTargets.ScopeAsync(_cards.Runs, invocation.Session.RunId, Profiles, ct).ConfigureAwait(false);
        var shown = scope.MaskLiterals ? scope.Literals : null;
        return await ExternalRunSupport.OnUiAsync(() => Task.FromResult(Propose(scope, tabId, new ExternalProposalRequest(Guid.Empty, baseVersion, range, newText)
        {
            Title = Shown(AppToolArgs.Text(args, AppFields.Title), shown),
            Reason = Shown(AppToolArgs.Text(args, AppFields.Reason), shown),
            Client = AssistantRunPolicy.Client,
        }))).ConfigureAwait(false);
    });

    private static string? Shown(string? text, LiteralVault? vault) => text is null || vault is null ? text : vault.RestoreForDisplay(text);

    private AgentToolOutput Propose(AssistantRunScope scope, string? tabId, ExternalProposalRequest request)
    {
        var (tab, denied) = AssistantRunTargets.Pick(Host ?? SqlEditorHost.Current, scope, tabId);
        if (denied is not null)
        {
            return denied;
        }

        var proposed = _service.Propose(new GrantTabAccess(scope.Grant), request with { TabId = tab!.TabId });
        if (!proposed.IsOk)
        {
            return AppToolOutputs.Deny(proposed.Error!, proposed.Message ?? AssistantRunMessages.TabNotFound) with { ProfileId = tab.ConnectionProfileId };
        }

        var view = proposed.Value!;
        var json = new JsonObject { ["proposal_id"] = view.ProposalId, ["status"] = view.StatusText, ["tab_id"] = tab.TabId.ToString() };
        if (view.Version is { } version)
        {
            json["version"] = version;
        }

        return AgentToolOutput.Ok(json) with { ProfileId = tab.ConnectionProfileId };
    }
}
