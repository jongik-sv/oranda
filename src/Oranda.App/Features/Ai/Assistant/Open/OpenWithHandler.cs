using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Ai.Assistant.Open;

/// <summary>
/// 앱 안 대화의 <c>open_with</c>(ai-chat-1221 레인 B): 인자를 받아 창을 미리 채워 연다. 화면마다 <see cref="IOpenWithForm"/> 하나가 인자를 읽고 규칙을 보고 연다.
/// 게이트는 앱 도구에 허용 수준·운영·리터럴 검사를 하지 않으므로 그 판단은 화면 쪽이 <see cref="OpenWithRules"/> 로 한다.
/// 확인이 필요하면 카드를 넣고 <c>needs_user</c> 를 바로 돌려준다(사람을 기다리지 않는다). 파일 경로는 정하지 않는다(저장은 사람이 창의 단추로 한다).
/// </summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class OpenWithHandler : IAssistantToolHandler
{
    public OpenWithHandler(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Forms = new IOpenWithForm[]
        {
            new OpenPlanForm(services),
            new OpenTableSpecForm(services),
            new OpenDdlCompareForm(services),
            new OpenDataCompareForm(services),
            new OpenLockMonitorForm(services),
            new OpenSqlMonitorForm(services),
            new OpenChangeJournalForm(services),
        }.ToDictionary(f => f.Form, StringComparer.Ordinal);
    }

    /// <summary>시험용: 화면을 바꿔 넣는다.</summary>
    internal OpenWithHandler(IEnumerable<IOpenWithForm> forms)
    {
        Forms = forms.ToDictionary(f => f.Form, StringComparer.Ordinal);
        OnUiThread = body => body();
    }

    public string ToolName => AssistantOpenNames.OpenWith;

    internal IReadOnlyDictionary<string, IOpenWithForm> Forms { get; }

    /// <summary>본문을 UI 스레드로 넘긴다(시험 = 바로). 탭·창·카드는 UI 상태다.</summary>
    internal Func<Func<Task<AgentToolOutput>>, Task<AgentToolOutput>> OnUiThread { get; init; } = body =>
        Application.Current is null || Dispatcher.UIThread.CheckAccess() ? body() : Dispatcher.UIThread.InvokeAsync(body);

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        return AppToolOutputs.Guard(async () =>
        {
            var name = AppToolArgs.RequiredText(invocation.Arguments, AssistantOpenFields.Form);
            if (!Forms.TryGetValue(name, out var form))
            {
                return AppToolOutputs.Deny(AgentErrorCodes.InvalidArguments, "form must be one of: " + string.Join(", ", AssistantOpenForms.All) + ".");
            }

            // 다른 화면의 인자를 함께 주면 무엇을 열지 헷갈린다: 받지 않는 인자는 미리 거부한다.
            if (invocation.Arguments.Select(p => p.Key).FirstOrDefault(k => k != AssistantOpenFields.Form && !form.Fields.Contains(k)) is { } stray)
            {
                return AppToolOutputs.Deny(AgentErrorCodes.InvalidArguments, $"form {name} does not take '{stray}'. It takes: {string.Join(", ", form.Fields)}.");
            }

            var call = new OpenWithCall(invocation.Session, invocation.Arguments);
            return await OnUiThread(() => form.OpenAsync(call, ct)).ConfigureAwait(false);
        });
    }
}

/// <summary><c>open_with</c> 로 채워 열 수 있는 화면 하나.</summary>
internal interface IOpenWithForm
{
    /// <summary><see cref="AssistantOpenForms"/> 값.</summary>
    string Form { get; }

    /// <summary>이 화면이 받는 인자(<see cref="AssistantOpenFields"/>, <c>form</c> 빼고).</summary>
    IReadOnlySet<string> Fields { get; }

    /// <summary>UI 스레드에서 부른다. 사람을 기다리지 않는다.</summary>
    Task<AgentToolOutput> OpenAsync(OpenWithCall call, CancellationToken ct);
}

/// <summary>한 번의 <c>open_with</c> 호출.</summary>
/// <param name="Session">도구를 부른 실행. 접속(<see cref="AgentSession.Profile"/>)·허용 수준·리터럴 사전·카드를 넣을 대화(<see cref="AgentSession.RunId"/>).</param>
/// <param name="Args">게이트가 정리한 인자.</param>
internal sealed record OpenWithCall(AgentSession Session, JsonObject Args)
{
    public string? Text(string name) => AppToolArgs.Text(Args, name) is { } text && text.Trim().Length > 0 ? text.Trim() : null;

    public IReadOnlyList<string> Texts(string name) =>
        [.. AppToolArgs.Texts(Args, name).Select(t => t.Trim()).Where(t => t.Length > 0)];

    public bool Flag(string name, bool fallback) => AppToolArgs.Flag(Args, name, fallback);

    public int Number(string name, int fallback, int min = int.MinValue, int max = int.MaxValue) => AppToolArgs.Number(Args, name, fallback, min, max);
}
