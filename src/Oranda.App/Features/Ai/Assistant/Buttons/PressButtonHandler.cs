using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Ai.Assistant.Buttons;

/// <summary>
/// 앱 안 대화의 <c>press_button</c>(설계 2026-12-18 wiki-app-tools-and-buttons C): 이름으로 단추 하나를 찾아 자동화 피어로 누르거나 확인을 받는다.
/// <list type="bullet">
/// <item>찾기: 이름은 공백·대소문자를 무시하고 전체가 같아야 한다. 창을 말하지 않으면 맨 위 대화상자 → 앞 창 → 주 창, 거기 없고 대화상자가 없으면 다른 창도 본다.
/// 없으면 가까운 이름 5개, 여럿이면 창 이름과 함께 후보를 오류로 준다(모두 거른 UI 글).</item>
/// <item>등급(<see cref="ButtonPresser.Grade"/>): 메뉴 명령에 묶인 단추는 그 명령의 등급, 아니면 펼치기·접기만 바로.</item>
/// <item>확인: 대화상자가 없으면 대화에 카드(명령에 묶인 단추는 명령 카드), 있으면 맨 위 대화상자가 주인인 확인 창. 둘 다 <c>needs_user</c> 를 바로 돌려준다.</item>
/// </list>
/// AI 대화 패널·숨김 표시 아래·사람만 누르는 창의 단추는 찾지 않는다(<see cref="ScreenSnapshot"/>).
/// </summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class PressButtonHandler(IServiceProvider services) : IAssistantToolHandler
{
    /// <summary>사람 몫인 단추를 거절하는 까닭. 단추가 하는 일은 말하지 않는 고정 문장이다(이름 말고는 모델에 더 알리지 않는다).</summary>
    internal const string UserOnlyReason = "Not pressed: the user must press this button themselves.";

    public string ToolName => AssistantToolNames.PressButton;

    /// <summary>훑을 창들(시험이 바꾼다).</summary>
    internal ScreenWindows Screen { get; init; } = ScreenWindows.From(services);

    /// <summary>누른 뒤 새 창이 뜨기를 기다리는 가장 긴 시간(시험이 줄인다).</summary>
    internal TimeSpan OpenWait { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>본문을 UI 스레드로 넘긴다(시험 = 바로).</summary>
    internal Func<Func<Task<AgentToolOutput>>, Task<AgentToolOutput>> OnUiThread { get; init; } = body =>
        Application.Current is null || Dispatcher.UIThread.CheckAccess() ? body() : Dispatcher.UIThread.InvokeAsync(body);

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        return AppToolOutputs.Guard(async () =>
        {
            var button = AppToolArgs.RequiredText(invocation.Arguments, AssistantFields.Button);
            var window = AppToolArgs.Text(invocation.Arguments, AssistantFields.Window);
            return await OnUiThread(() => HandleAsync(invocation.Session.RunId, button, window, ct)).ConfigureAwait(false);
        });
    }

    private async Task<AgentToolOutput> HandleAsync(string runId, string name, string? wanted, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var snapshot = ScreenSnapshot.Scan(Screen);

        // 확인 창이 사람을 기다린다: 같은 부탁이면 그대로 기다리고, 다른 부탁은 받지 않는다(그 창은 사람만 누른다).
        if (snapshot.TopModal?.Window is ButtonConfirmWindow waiting)
        {
            var same = string.Equals(waiting.ButtonName, UiLiterals.Normalize(name), StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrWhiteSpace(wanted) || string.Equals(waiting.WindowLabel, UiLiterals.Normalize(wanted), StringComparison.OrdinalIgnoreCase));
            return same
                ? NeedsUser(waiting.ButtonName, waiting.WindowLabel, ButtonGrade.Confirm, "window")
                : AppToolOutputs.Deny(AgentErrorCodes.CommandDisabled, "Not pressed: a confirmation window for another button is waiting for the user. Try again after they answer it.");
        }

        if (Resolve(snapshot, name, wanted) is not { } found)
        {
            return Refusal(snapshot, name, wanted);
        }

        var grade = ButtonPresser.Grade(found, services);
        return grade switch
        {
            ButtonGrade.UserOnly => AppToolOutputs.Deny(AgentErrorCodes.CommandDenied, UserOnlyReason),
            ButtonGrade.Now => await PressNowAsync(found, grade).ConfigureAwait(true),
            _ => Ask(snapshot, found, runId),
        };
    }

    /// <summary>찾는 단추. 못 찾았거나 여럿이면 null(까닭은 <see cref="Refusal"/>).</summary>
    private static ScreenButton? Resolve(ScreenSnapshot snapshot, string name, string? wanted)
    {
        if (Target(snapshot, wanted) is not { IsUserOnly: false, IsBlocked: false } window)
        {
            return null;
        }

        var here = snapshot.In(window).Where(b => ScreenSnapshot.Matches(b, name)).ToList();
        if (here.Count > 0 || !string.IsNullOrWhiteSpace(wanted) || snapshot.TopModal is not null)
        {
            return here.Count == 1 ? here[0] : null;
        }

        var elsewhere = Pressable(snapshot).Where(b => ScreenSnapshot.Matches(b, name)).ToList();
        return elsewhere.Count == 1 ? elsewhere[0] : null;
    }

    /// <summary>창을 말했으면 그 창, 아니면 기본 창(맨 위 대화상자 → 앞 창 → 주 창).</summary>
    private static ScreenWindow? Target(ScreenSnapshot snapshot, string? wanted) =>
        string.IsNullOrWhiteSpace(wanted) ? snapshot.Default : snapshot.FindWindow(wanted);

    /// <summary>지금 누를 수 있는 창(막히지 않고 사람만 누르는 창이 아닌)의 단추.</summary>
    private static IEnumerable<ScreenButton> Pressable(ScreenSnapshot snapshot) =>
        snapshot.Buttons.Where(b => b is { Window.IsBlocked: false, Window.IsUserOnly: false });

    /// <summary>누르지 못한 까닭. 이름 목록은 모두 거른 UI 글이다(모델이 보낸 이름은 되풀이하지 않는다).</summary>
    private static AgentToolOutput Refusal(ScreenSnapshot snapshot, string name, string? wanted)
    {
        var window = Target(snapshot, wanted);
        if (window is null)
        {
            return string.IsNullOrWhiteSpace(wanted)
                ? AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "No Oranda window is open.")
                : AppToolOutputs.Deny(AgentErrorCodes.CommandDenied, ButtonPresser.WithNames("No open window has this name. Open windows:", snapshot.Windows.Select(w => w.Label)));
        }

        if (window.IsUserOnly)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.CommandDenied, "Not pressed: only the user may press the buttons of the window \"" + window.Label + "\". Tell them what to press.");
        }

        if (window.IsBlocked && snapshot.TopModal is { } top)
        {
            return AppToolOutputs.Deny(
                AgentErrorCodes.CommandDisabled,
                "Not pressed: the dialog \"" + top.Label + "\" is open over this window. Only that dialog's buttons can be pressed now; ask the user to close it first.");
        }

        var here = snapshot.In(window).Where(b => ScreenSnapshot.Matches(b, name)).ToList();
        if (here.Count > 1)
        {
            return AppToolOutputs.Deny(
                AgentErrorCodes.CommandDenied,
                "Not pressed: " + here.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " buttons in \"" + window.Label + "\" have this name and cannot be told apart. Ask the user to press the right one.");
        }

        var elsewhere = here.Count == 0 && string.IsNullOrWhiteSpace(wanted) && snapshot.TopModal is null
            ? Pressable(snapshot).Where(b => ScreenSnapshot.Matches(b, name)).ToList()
            : [];
        if (elsewhere.Count > 1)
        {
            return AppToolOutputs.Deny(
                AgentErrorCodes.CommandDenied,
                ButtonPresser.WithNames("Not pressed: buttons with this name are in more than one window. Pass window, one of:", elsewhere.Select(b => b.Window.Label).Distinct(StringComparer.Ordinal)));
        }

        var names = (string.IsNullOrWhiteSpace(wanted) && snapshot.TopModal is null ? Pressable(snapshot) : snapshot.In(window)).Select(b => b.Name).Distinct(StringComparer.Ordinal);
        return AppToolOutputs.Deny(
            AgentErrorCodes.CommandDenied,
            ButtonPresser.WithNames("Not pressed: no button in \"" + window.Label + "\" has this name. Call list_buttons. Closest names:", Closest(names, name).Take(5)));
    }

    /// <summary>가까운 이름 차례: 한쪽이 다른 쪽을 품는 것 먼저, 그다음 고칠 글자 수가 적은 것.</summary>
    private static IEnumerable<string> Closest(IEnumerable<string> names, string wanted)
    {
        var target = UiLiterals.Normalize(wanted).ToUpperInvariant();
        return names
            .Select(n => (Name: n, Key: n.ToUpperInvariant()))
            .OrderBy(n => n.Key.Contains(target, StringComparison.Ordinal) || target.Contains(n.Key, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(n => Distance(n.Key, target))
            .ThenBy(n => n.Name, StringComparer.Ordinal)
            .Select(n => n.Name);
    }

    private static int Distance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    private async Task<AgentToolOutput> PressNowAsync(ScreenButton found, ButtonGrade grade)
    {
        var before = ScreenSnapshot.Scan(Screen).Windows.Select(w => w.Window).ToList();
        try
        {
            if (!ButtonPresser.Press(found.Control))
            {
                return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "Not pressed: this button cannot be pressed by the app.");
            }
        }
        catch (Exception ex)
        {
            // 처리기 예외 글에는 탭 글·경로가 섞일 수 있다: 기록에만 남긴다.
            Trace.TraceError("AI 가 누른 단추에서 예외: {0}", ex);
            return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "The button was pressed but failed with an error. Do not say it was done; ask the user to look at the Oranda window.");
        }

        var opened = await ButtonPresser.OpenedAsync(Screen, before, OpenWait).ConfigureAwait(true);
        var json = Describe(found, AssistantStatus.Done);
        if (found.State is { } state)
        {
            json["state"] = state;
        }

        json["opened"] = new JsonArray([.. opened.Select(label => (JsonNode?)label)]);
        return AgentToolOutput.Ok(json) with { AuditNote = Note(grade, AssistantStatus.Done) };
    }

    private AgentToolOutput Ask(ScreenSnapshot snapshot, ScreenButton found, string runId)
    {
        var target = new WeakReference<Button>(found.Control);
        var window = found.Window.Window;
        var commandId = found.CommandId;
        var screen = Screen;
        var asked = new ButtonRequest(found.Window.Label, found.Name);

        // 대화상자가 열려 있으면 대화 패널은 그 뒤에 막혀 있다: 맨 위 대화상자 위에 확인 창을 띄운다(기다리지 않는다).
        if (snapshot.TopModal is { } top)
        {
            var confirm = new ButtonConfirmWindow(
                found.Name,
                found.Window.Label,
                self => ButtonPresser.WhyNot(screen, target, window, commandId, ignore: self),
                () => ButtonPresser.PressConfirmed(screen, target, window, commandId));
            _ = confirm.ShowDialog(top.Window);
            return NeedsUser(found.Name, found.Window.Label, ButtonGrade.Confirm, "window", found);
        }

        object card = commandId is not null && AssistantMenuCommands.From(services) is { } menu && menu.Find(commandId) is { } item
            ? new AssistantCommandCard(item.Title, item.MenuPath, _ => Task.FromResult(ButtonPresser.PressConfirmed(screen, target, window, commandId))) { Request = asked }
            : new AssistantButtonCard(found.Name, found.Window.Label, () => ButtonPresser.PressConfirmed(screen, target, window, commandId)) { Request = asked };
        return services.GetService(typeof(AssistantCardHost)) is AssistantCardHost host && host.TryAdd(runId, card)
            ? NeedsUser(found.Name, found.Window.Label, ButtonGrade.Confirm, "card", found)
            : AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "Not pressed: this button needs the user's confirmation, and there is no open chat to ask in.");
    }

    private static AgentToolOutput NeedsUser(string button, string window, ButtonGrade grade, string via, ScreenButton? found = null)
    {
        var json = new JsonObject
        {
            ["status"] = AssistantStatus.NeedsUser,
            ["window"] = window,
            ["button"] = button,
        };
        if (found is not null)
        {
            json["kind"] = found.Kind;
        }

        json["ask"] = via;
        return AgentToolOutput.Ok(json) with { AuditNote = Note(grade, AssistantStatus.NeedsUser) };
    }

    private static JsonObject Describe(ScreenButton button, string status) => new()
    {
        ["status"] = status,
        ["window"] = button.Window.Label,
        ["button"] = button.Name,
        ["kind"] = button.Kind,
    };

    /// <summary>대화의 도구 카드(<c>ToolCardText.ActionOf</c>)가 첫 <c>status</c> 를 읽는다.</summary>
    private static string Note(ButtonGrade grade, string status) =>
        "grade=" + (grade == ButtonGrade.Now ? "now" : "confirm") + ",status=" + status;
}

/// <summary>확인을 받는 부탁 하나(값으로 견준다): 창 이름과 단추 이름(정리한 것).</summary>
internal sealed record ButtonRequest(string Window, string Button);
