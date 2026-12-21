using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.ExecutionPlan;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;

namespace Oranda.App.Features.Ai.Assistant.Open;

/// <summary>
/// <c>open_with</c> form <c>plan</c>(기능 4 「이 SQL 실행계획 보여줘」): 문장의 예상 계획을 계획 창에 띄운다. 해설은 AI 가 게이트를 거치는 <c>explain_plan</c> 으로 읽어 한다
/// (이 도구는 계획 글을 돌려주지 않는다 — 술어의 리터럴 가림·감사는 그 도구가 맡는다).
/// 규칙은 <c>explain_plan</c> 과 같다: 이 대화 접속의 허용 수준이 Plan 이상이고 접속의 EXPLAIN PLAN 허용이 켜져 있어야 한다. 운영 접속이면 카드로 묻는다.
/// <c>sql</c> 이 있으면 새 SQL 탭(이 대화의 접속)에 쓰고, 없으면 앞 SQL 탭의 커서 문장을 쓴다(그 탭이 이 대화의 접속일 때만).
/// </summary>
internal sealed class OpenPlanForm(IServiceProvider services) : IOpenWithForm
{
    public const string CommandId = "oranda.plan.explain";

    public string Form => AssistantOpenForms.Plan;

    public IReadOnlySet<string> Fields { get; } = new HashSet<string>(StringComparer.Ordinal) { AssistantOpenFields.Sql };

    /// <summary>시험용: 탭·계획 창을 다루는 길.</summary>
    internal IPlanDesk Desk { get; init; } = new AppPlanDesk(services);

    public async Task<AgentToolOutput> OpenAsync(OpenWithCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var session = call.Session;
        var profile = session.Profile;
        if (OpenWithRules.RequireLevel(session, profile, AiAccessLevel.Plan, "the execution plan") is { } low)
        {
            return low;
        }

        if (!AiAccessPolicy.ExplainPlanEnabled(profile))
        {
            return AppToolOutputs.Deny(AgentErrorCodes.ExplainPlanDisabled,
                "Not opened: EXPLAIN PLAN is not allowed for this connection. The user can allow it in the connection settings.");
        }

        var sql = call.Text(AssistantOpenFields.Sql) is { } given ? OpenWithRules.Restore(session, given) : null;
        PlanTab? tab = null;
        if (sql is null)
        {
            // 앞 탭은 지금 잡는다: 카드를 누를 때 앞 탭이 바뀌어도 AI 가 본 그 탭의 계획이다.
            tab = Desk.Front();
            if (tab is null)
            {
                return AppToolOutputs.Deny(AgentErrorCodes.NoStatement, "Not opened: there is no SQL tab in front. Pass the statement as sql.");
            }

            if (Refusal(tab, profile.Id) is { } refused)
            {
                return refused;
            }
        }

        if (OpenWithRules.AsksFirst(AssistantCommandGrade.Now, profile))
        {
            var request = (AssistantOpenNames.OpenWith, Form, profile.Id, sql ?? tab!.Key.ToString());
            return OpenWithResults.AskUser(services, session, Form, CommandId, OpenWithText.PlanTitle,
                token => PressedAsync(sql, tab, profile.Id, token),
                OpenWithText.L(sql is null ? OpenWithText.PlanNote : OpenWithText.PlanNoteNewTab),
                profile.Name, request);
        }

        tab ??= Desk.NewTab(sql!, profile.Id);
        var outcome = await Desk.ExplainAsync(tab, profile.Id, ct).ConfigureAwait(true);
        if (outcome is not null)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "The plan window did not show a plan: " + outcome.Value.ForAi);
        }

        return OpenWithResults.Ok(Form, AssistantStatus.Done, new JsonObject
        {
            ["tab"] = tab.Title,
            ["new_tab"] = sql is not null,
            ["next"] = "The plan window shows the expected plan. To explain it, read the same statement's plan with explain_plan; do not guess.",
        });
    }

    /// <summary>카드를 눌렀다: 그때의 탭·접속을 다시 보고 계획을 띄운다.</summary>
    private async Task<AssistantRunResult> PressedAsync(string? sql, PlanTab? tab, Guid profileId, CancellationToken ct)
    {
        if (tab is not null && Desk.Recheck(tab, profileId) is { } why)
        {
            return new AssistantRunResult(AssistantRunStatus.NotUsable, OpenWithText.L(why));
        }

        tab ??= Desk.NewTab(sql!, profileId);
        var outcome = await Desk.ExplainAsync(tab, profileId, ct).ConfigureAwait(true);
        return outcome is { } failed
            ? new AssistantRunResult(AssistantRunStatus.NotUsable, OpenWithText.L(failed.Reason))
            : new AssistantRunResult(AssistantRunStatus.Done);
    }

    private AgentToolOutput? Refusal(PlanTab tab, Guid profileId) => Desk.Recheck(tab, profileId) switch
    {
        null => null,
        OpenWithText.TabOtherConnection => AppToolOutputs.Deny(AgentErrorCodes.Connection,
            "Not opened: the SQL tab in front uses another connection than this chat. Pass the statement as sql to open it in a new tab of this connection."),
        OpenWithText.TabNotConnected => AppToolOutputs.Deny(AgentErrorCodes.Connection, "Not opened: the SQL tab in front is not connected."),
        OpenWithText.NoStatementAtCaret => AppToolOutputs.Deny(AgentErrorCodes.NoStatement, "Not opened: there is no statement at the cursor of the SQL tab in front."),
        _ => AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "Not opened: the SQL tab in front cannot be used."),
    };
}

/// <summary>계획을 띄울 SQL 탭(시험에서는 가짜). <see cref="Key"/> 는 같은 부탁의 카드를 또 넣지 않는 데 쓴다.</summary>
internal sealed record PlanTab(object Handle, string Title, Guid Key);

/// <summary>계획을 띄우지 못한 까닭: 사람에게(한국어 원문) · AI 에게(영어).</summary>
internal readonly record struct PlanFailure(string Reason, string ForAi);

/// <summary>탭·계획 창을 다루는 길. UI 스레드에서 부른다.</summary>
internal interface IPlanDesk
{
    /// <summary>앞 SQL 탭. 없으면 null.</summary>
    PlanTab? Front();

    /// <summary>쓸 수 없으면 까닭(<see cref="OpenWithText"/> 상수), 쓸 수 있으면 null: 닫힘·다른 접속·접속 안 됨·커서 문장 없음.</summary>
    string? Recheck(PlanTab tab, Guid profileId);

    /// <summary>글을 새 SQL 탭(그 접속)에 쓰고 앞으로 가져온다. 실행하지 않는다.</summary>
    PlanTab NewTab(string sql, Guid profileId);

    /// <summary>그 탭의 커서 문장의 예상 계획을 계획 창에 띄운다. 띄웠으면 null.</summary>
    Task<PlanFailure?> ExplainAsync(PlanTab tab, Guid profileId, CancellationToken ct);
}

/// <summary>앱의 SQL 탭·계획 창.</summary>
internal sealed class AppPlanDesk(IServiceProvider services) : IPlanDesk
{
    public PlanTab? Front() => SqlEditorHost.Current.Active is { } tab ? Wrap(tab) : null;

    public string? Recheck(PlanTab tab, Guid profileId)
    {
        var editor = (SqlEditorViewModel)tab.Handle;
        if (!SqlEditorHost.Current.Tabs.Contains(editor))
        {
            return OpenWithText.TabClosed;
        }

        if (editor.ConnectionProfileId is { } bound && bound != profileId)
        {
            return OpenWithText.TabOtherConnection;
        }

        if (SessionRouter.ForTab(services, editor) is not { } session)
        {
            return OpenWithText.TabNotConnected;
        }

        if (session.Profile.Id != profileId)
        {
            return OpenWithText.TabOtherConnection;
        }

        return editor.GetStatementAtCaret() is null ? OpenWithText.NoStatementAtCaret : null;
    }

    public PlanTab NewTab(string sql, Guid profileId)
    {
        var host = SqlEditorHost.Current;
        var editor = host.NewDocument(sql);
        editor.ConnectionProfileId = profileId;
        host.Active = editor;
        return Wrap(editor);
    }

    public async Task<PlanFailure?> ExplainAsync(PlanTab tab, Guid profileId, CancellationToken ct)
    {
        if (Recheck(tab, profileId) is { } why)
        {
            return new PlanFailure(why, "the tab cannot be used (" + why switch
            {
                OpenWithText.TabClosed => "it was closed",
                OpenWithText.TabOtherConnection => "it uses another connection",
                OpenWithText.TabNotConnected => "it is not connected",
                _ => "no statement at the cursor",
            } + ").");
        }

        var editor = (SqlEditorViewModel)tab.Handle;
        if (services.GetService(typeof(IShellUi)) is not IShellUi shell)
        {
            return new PlanFailure(OpenWithText.PlanServiceMissing, "the plan window is not available.");
        }

        SqlEditorHost.Current.Active = editor;
        shell.Docking.ShowTool(ExecutionPlanCommands.PanelId);
        var plan = await ExecutionPlanCommandHandler.FindPanelAsync(editor).ConfigureAwait(true);
        if (plan is null || SessionRouter.ForTab(services, editor) is not { } session || editor.GetStatementAtCaret() is not { } statement)
        {
            return new PlanFailure(OpenWithText.PlanServiceMissing, "the plan window is not available.");
        }

        var before = plan.CurrentPlan;
        await plan.ExplainAsync(session, statement, ct).ConfigureAwait(true);

        // 계획 창은 결과를 UI 스레드에 나중에 넣는다: 한 바퀴 돌린 뒤 본다.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, ct);
        return plan.CurrentPlan is { } now && !ReferenceEquals(now, before)
            ? null
            : new PlanFailure(OpenWithText.PlanFailed, "the server did not return a plan; the plan window shows why.");
    }

    private static PlanTab Wrap(SqlEditorViewModel tab) => new(tab, tab.Title, tab.TabId);
}
