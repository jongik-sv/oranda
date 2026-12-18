using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Ai.Assistant.Commands;

/// <summary>
/// 앱 안 대화의 <c>run_menu_command</c>(설계 2026-12-16 ai-menu-help §3.2·§3.3): 메뉴에서 고른 것과 같이 명령을 실행하거나 도구 창을 연다.
/// 확인 등급은 실행하지 않고 그 실행의 대화에 카드(<see cref="AssistantCommandCard"/>)를 남긴 뒤 <c>needs_user</c> 를 바로 돌려준다(사람을 기다리지 않는다).
/// 켜고 끄는 명령은 원하는 상태(<c>state</c>)를 받으면 지금 상태와 견준다: 이미 그 상태면 실행하지 않고 <c>unchanged</c>, 지금 상태를 모르면 등급과 상관없이 카드로 묻는다.
/// 실행하지 않은 것은 늘 오류나 <c>needs_user</c>·<c>unchanged</c> 로 알린다.
/// </summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class RunMenuCommandHandler(IServiceProvider services) : IAssistantToolHandler
{
    public string ToolName => AssistantToolNames.RunMenuCommand;

    /// <summary>본문을 UI 스레드로 넘긴다(시험 = 바로). 문맥 키·메뉴 명령·카드는 UI 상태다.</summary>
    internal Func<Func<Task<AgentToolOutput>>, Task<AgentToolOutput>> OnUiThread { get; init; } = body =>
        Application.Current is null || Dispatcher.UIThread.CheckAccess() ? body() : Dispatcher.UIThread.InvokeAsync(body);

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        return AppToolOutputs.Guard(async () =>
        {
            var id = AppToolArgs.RequiredText(invocation.Arguments, AssistantFields.Id);
            var wanted = AppToolArgs.Text(invocation.Arguments, AssistantFields.State);
            return await OnUiThread(() => HandleAsync(invocation.Session.RunId, id, wanted, ct)).ConfigureAwait(false);
        });
    }

    private async Task<AgentToolOutput> HandleAsync(string runId, string id, string? wanted, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (AssistantMenuCommands.From(services) is not { } menu)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.NotImplemented, "Menu commands are not available right now.");
        }

        if (menu.Find(id) is not { } item)
        {
            // 「실패」(command_not_found)로 세면 일부 CLI 드라이버가 답 전체를 버리므로 거부로 돌려준다.
            return AppToolOutputs.Deny(AgentErrorCodes.CommandDenied, "No menu command has this id. Use an id that search_oranda returned.");
        }

        switch (item.Grade)
        {
            case AssistantCommandGrade.UserOnly when menu.WhyNotOnFrontDocument(item) is { } reason:
                return AppToolOutputs.Deny(
                    AgentErrorCodes.CommandDisabled,
                    (menu.ForAgent(item, reason)?.Explain(tabArgument: false) ?? "Not run: it cannot be used on the tab in front. Reason: " + reason)
                    + " Even then only the user may run it: " + Where(menu, item) + ".");
            case AssistantCommandGrade.UserOnly:
                return AppToolOutputs.Deny(AgentErrorCodes.CommandDenied, "Not run: only the user may run this. Tell them where it is: " + Where(menu, item) + ".");
        }

        var state = menu.State(item);
        if (state is null)
        {
            wanted = null; // 켜고 끄는 명령이 아니다
        }

        if (menu.IsAlreadyThere(item, wanted))
        {
            return Ok(item, AssistantStatus.Unchanged, state, wanted);
        }

        if (item.Grade == AssistantCommandGrade.Confirm || (wanted is not null && state == AssistantToggleStates.Unknown) || menu.ClearsBenchmark(item))
        {
            return AskUser(menu, item, runId, state, wanted);
        }

        var run = await menu.RunAsync(item, wanted, confirmed: false, ct).ConfigureAwait(true);

        // 2초 뒤에 실패하면 들을 카드가 없다. 예외는 실행기가 이미 기록했으니 「관찰되지 않은 예외」 로 또 남기지 않는다.
        _ = run.Pending?.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return run.Status switch
        {
            AssistantRunStatus.Done => Ok(item, AssistantStatus.Done, run.State, wanted, run.Running),
            AssistantRunStatus.AlreadyThere => Ok(item, AssistantStatus.Unchanged, run.State, wanted),
            AssistantRunStatus.NotUsable => Disabled(run.Reason, run.Front),
            AssistantRunStatus.Unchanged => AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "The command was started, but nothing changed: it is still " + run.State + "."),
            _ => AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "The command failed with an error. Do not say it was done; ask the user to look at the Oranda window."),
        };
    }

    private AgentToolOutput AskUser(AssistantMenuCommands menu, AssistantMenuItem item, string runId, string? state, string? wanted)
    {
        if (menu.WhyNotUsable(item) is { } reason)
        {
            return Disabled(reason, menu.ForAgent(item, reason));
        }

        // 말하지 않았어도 카드는 한쪽으로만 바꾼다: 누르기 전에 사람이 메뉴에서 바꿨으면 도로 뒤집지 않는다(카드의 알림도 이 방향을 말한다).
        var aim = wanted ?? state switch
        {
            AssistantToggleStates.On => AssistantToggleStates.Off,
            AssistantToggleStates.Off => AssistantToggleStates.On,
            _ => null,
        };
        var target = menu.Target(item);
        var card = new AssistantCommandCard(
            item.Title,
            item.MenuPath,
            AssistantMenuCommands.OnConfirm(services, item.Id, aim, stateKnown: state != AssistantToggleStates.Unknown, target),
            wanted is not null && state == AssistantToggleStates.Unknown ? AssistantCommandText.L(AssistantCommandText.StateUnknown)
                : item.Id == AssistantMenuCommands.ResetLayout ? AssistantCommandText.L(AssistantCommandText.ResetsLayout)
                : menu.ClearsBenchmark(item) ? AssistantCommandText.L(AssistantCommandText.ClearsBenchmark)
                : item.Id == AssistantCommandGrades.SplitOnBlankLine && state != AssistantToggleStates.On ? AssistantCommandText.L(AssistantCommandText.SplitsOnBlankLine)
                : AssistantCommandGrades.ChangesHowSqlRuns(item.Id) ? AssistantCommandText.L(AssistantCommandText.ChangesRuns)
                : target?.Note,
            target?.Name)
        {
            Request = (item.Id, aim, target?.Key),
        };
        return services.GetService(typeof(AssistantCardHost)) is AssistantCardHost host && host.TryAdd(runId, card)
            ? Ok(item, AssistantStatus.NeedsUser, state, wanted)
            : AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "Not run: this command needs the user's confirmation, and there is no open chat to ask in.");
    }

    /// <summary>쓸 수 없어 실행하지 않았다. 앞 화면 규칙의 까닭(<paramref name="front"/>)은 영어로, 다른 까닭은 화면 언어 그대로 붙인다. 카드·메뉴의 글은 바꾸지 않는다.</summary>
    private static AgentToolOutput Disabled(string? reason, FrontRefusal? front) =>
        AppToolOutputs.Deny(AgentErrorCodes.CommandDisabled, front?.Explain(tabArgument: false) ?? "Not run: it cannot be used right now. Reason: " + reason);

    /// <summary>메뉴 자리와 단축키. 메뉴에 없으면 명령 팔레트에서 찾을 이름, 팔레트에도 없으면 이름만.</summary>
    private static string Where(AssistantMenuCommands menu, AssistantMenuItem item)
    {
        var place = item.MenuPath is { } path ? "menu " + path
            : (item.Command is { ShowInPalette: true } ? "command palette, " : string.Empty) + "\"" + item.Title + "\"";
        return menu.Shortcut(item) is { Length: > 0 } shortcut ? place + " (shortcut " + shortcut + ")" : place;
    }

    /// <param name="state">켜고 끄는 명령의 지금 상태(<c>needs_user</c> 면 아직 바꾸기 전). 아니면 null.</param>
    /// <param name="wanted">원하는 상태(감사에 남긴다). 말하지 않았으면 null.</param>
    /// <param name="running">시작했지만 아직 끝나지 않았다. AI 가 「했다」 고 말하지 않게 <c>running</c> 칸으로 알린다.</param>
    private static AgentToolOutput Ok(AssistantMenuItem item, string status, string? state, string? wanted, bool running = false)
    {
        var json = new JsonObject
        {
            ["status"] = status,
            ["title"] = item.Title,
        };
        if (item.MenuPath is { } path)
        {
            json["menu_path"] = path;
        }

        if (state is not null)
        {
            json["state"] = state;
        }

        if (running)
        {
            json["running"] = true;
        }

        // 대화의 도구 카드(ToolCardText)가 여기서 첫 status 를 읽는다. 꼴은 시험이 붙잡아 둔다.
        return AgentToolOutput.Ok(json) with
        {
            AuditNote = "grade=" + AssistantCommandGrades.ToWire(item.Grade) + ",status=" + status
                + (running ? ",running=true" : string.Empty)
                + (wanted is null ? string.Empty : ",wanted=" + wanted),
        };
    }
}
