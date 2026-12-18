using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Threading;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Ai.Assistant.Buttons;

/// <summary>
/// 앱 안 대화의 <c>list_buttons</c>(설계 2026-12-18 wiki-app-tools-and-buttons C): 한 창의 누를 수 있는 단추(이름·종류·켬/끔·사람 몫)와 열린 창 이름. 읽기만 한다.
/// 창을 말하지 않으면 맨 위 대화상자 → 앞 창 → 주 창. 이름은 모두 <see cref="ScreenSnapshot"/> 이 거른 UI 글이다 — 가린 대화의 사전은 이 결과를 덮지 않으므로 이 규칙이 유일한 막이다.
/// </summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class ListButtonsHandler(IServiceProvider services) : IAssistantToolHandler
{
    public string ToolName => AssistantToolNames.ListButtons;

    /// <summary>훑을 창들(시험이 바꾼다).</summary>
    internal ScreenWindows Screen { get; init; } = ScreenWindows.From(services);

    /// <summary>본문을 UI 스레드로 넘긴다(시험 = 바로). 창과 단추는 UI 상태다.</summary>
    internal Func<Func<Task<AgentToolOutput>>, Task<AgentToolOutput>> OnUiThread { get; init; } = body =>
        Application.Current is null || Dispatcher.UIThread.CheckAccess() ? body() : Dispatcher.UIThread.InvokeAsync(body);

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        return AppToolOutputs.Guard(async () =>
        {
            var window = AppToolArgs.Text(invocation.Arguments, AssistantFields.Window);
            return await OnUiThread(() => Task.FromResult(Handle(window, ct))).ConfigureAwait(false);
        });
    }

    private AgentToolOutput Handle(string? wanted, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var snapshot = ScreenSnapshot.Scan(Screen);
        ScreenWindow? window;
        if (string.IsNullOrWhiteSpace(wanted))
        {
            window = snapshot.Default;
            if (window is null)
            {
                return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "No Oranda window is open.");
            }
        }
        else if (snapshot.FindWindow(wanted) is { } found)
        {
            window = found;
        }
        else
        {
            return AppToolOutputs.Deny(AgentErrorCodes.CommandDenied, ButtonPresser.WithNames("No open window has this name. Open windows:", snapshot.Windows.Select(w => w.Label)));
        }

        var json = new JsonObject { ["window"] = window.Label };
        var buttons = new JsonArray();
        if (window.IsUserOnly)
        {
            json["user_only"] = true;
            json["note"] = "Only the user may press the buttons of this window. Tell them what to press.";
        }
        else if (window.IsBlocked && snapshot.TopModal is { } top)
        {
            json["blocked_by"] = top.Label;
            json["note"] = "A dialog is open over this window. Only the dialog's buttons can be pressed now.";
        }
        else
        {
            foreach (var button in snapshot.In(window))
            {
                var item = new JsonObject { ["name"] = button.Name, ["kind"] = button.Kind };
                if (button.State is { } state)
                {
                    item["state"] = state;
                }

                if (ButtonPresser.IsUserOnly(button))
                {
                    item["user_only"] = true; // 목록에는 두어 모델이 사용자에게 어디 있는지 말하게 한다. 누르기는 거절된다.
                }

                buttons.Add(item);
            }
        }

        json["buttons"] = buttons;
        json["windows"] = Windows(snapshot);
        return AgentToolOutput.Ok(json) with { AuditNote = "buttons=" + buttons.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) };
    }

    /// <summary>열린 창 이름과 그 상태(앞에 있음·대화상자·막힘·사람만).</summary>
    internal static JsonArray Windows(ScreenSnapshot snapshot)
    {
        var windows = new JsonArray();
        foreach (var window in snapshot.Windows)
        {
            var item = new JsonObject { ["name"] = window.Label };
            if (window.IsMain)
            {
                item["main"] = true;
            }

            if (window.IsActive)
            {
                item["active"] = true;
            }

            if (window.IsModal)
            {
                item["dialog"] = true;
            }

            if (window.IsBlocked)
            {
                item["blocked"] = true;
            }

            if (window.IsUserOnly)
            {
                item["user_only"] = true;
            }

            windows.Add(item);
        }

        return windows;
    }
}
