using System.Diagnostics;
using System.Text;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Localization;

namespace Oranda.App.Features.Ai.Assistant.Buttons;

/// <summary>단추 하나를 AI 가 다루는 방법.</summary>
internal enum ButtonGrade
{
    /// <summary>바로 누른다(펼치기·접기, 바로 실행하는 메뉴 명령).</summary>
    Now,

    /// <summary>사람이 카드나 확인 창에서 「누르기」(명령 카드면 「실행」)를 눌러야 누른다.</summary>
    Confirm,

    /// <summary>누르지 않는다(사람만 실행하는 메뉴 명령).</summary>
    UserOnly,
}

/// <summary>
/// 단추의 등급, 자동화 피어로 누르기, 확인 뒤 다시 보고 누르기. 도구(<see cref="PressButtonHandler"/>)·카드(<see cref="AssistantButtonCard"/>)·확인 창(<see cref="ButtonConfirmWindow"/>)이 같이 쓴다.
/// UI 스레드에서 부른다.
/// </summary>
internal static class ButtonPresser
{
    /// <summary>메뉴 명령이 아닌 단추 가운데 바로 누르는 이름(한국어와 그 영어). 보기만 바꾼다.</summary>
    private static readonly string[] ExpandCollapse = ["펼치기", "접기", "모두 펼치기", "모두 접기"];

    private static readonly Lazy<HashSet<string>> NowNames = new(() =>
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var korean in ExpandCollapse)
        {
            names.Add(korean);
            if (LiteralTranslator.Table.TryGetValue(korean, out var english))
            {
                names.Add(UiLiterals.Normalize(english));
            }
        }

        return names;
    });

    /// <summary>
    /// 메뉴 명령에 묶인 단추는 그 명령의 앱 안 등급(<see cref="AssistantCommandGrades.Grade"/>)을 그대로 쓰고, 바로 실행해도 열린 튜닝 도우미의 벤치마크를 지우면 묻는다.
    /// 메뉴 명령이 아닌 단추는 펼치기·접기·모두 펼치기·모두 접기만 바로, 그 밖은 확인(새로고침·찾기도 DB 에 쿼리를 보낼 수 있고 다음은 마법사를 넘긴다).
    /// </summary>
    public static ButtonGrade Grade(ScreenButton button, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(button);
        if (button.CommandId is not { } id)
        {
            return NowNames.Value.Contains(button.Name) ? ButtonGrade.Now : ButtonGrade.Confirm;
        }

        return AssistantCommandGrades.Grade(id) switch
        {
            AssistantCommandGrade.UserOnly => ButtonGrade.UserOnly,
            AssistantCommandGrade.Now when AssistantMenuCommands.From(services) is { } menu && menu.Find(id) is { } item && menu.ClearsBenchmark(item) => ButtonGrade.Confirm,
            AssistantCommandGrade.Now => ButtonGrade.Now,
            _ => ButtonGrade.Confirm,
        };
    }

    /// <summary>사람이 누른 것과 같은 길(자동화 피어): 켜고 끄는 단추는 <see cref="IToggleProvider.Toggle"/>, 그 밖은 <see cref="IInvokeProvider.Invoke"/>. 누를 길이 없으면 거짓.</summary>
    public static bool Press(Button button)
    {
        ArgumentNullException.ThrowIfNull(button);
        var peer = ControlAutomationPeer.CreatePeerForElement(button);
        if (button is ToggleButton && peer.GetProvider<IToggleProvider>() is { } toggle)
        {
            toggle.Toggle();
            return true;
        }

        if (peer.GetProvider<IInvokeProvider>() is { } invoke)
        {
            invoke.Invoke();
            return true;
        }

        if (peer.GetProvider<IToggleProvider>() is { } other)
        {
            other.Toggle();
            return true;
        }

        return false;
    }

    /// <summary>
    /// 확인한 단추를 지금도 누를 수 있는지 다시 본다: 창이 열려 있고, 단추가 보이고 켜져 있고 숨김 밖이며 이름이 UI 글이고, 그 위에 다른 대화상자가 없고,
    /// 같은 메뉴 명령에 묶여 있고 그 명령이 사람만 실행하는 것이 되지 않았다. 누를 수 있으면 null, 아니면 까닭(화면 언어).
    /// </summary>
    /// <param name="ignore">없는 셈 치는 창(확인 창 자신).</param>
    public static string? WhyNot(ScreenWindows source, WeakReference<Button> target, Window window, string? commandId, Window? ignore = null)
    {
        if (!target.TryGetTarget(out var button))
        {
            return AssistantButtonText.L(AssistantButtonText.Gone);
        }

        var snapshot = ScreenSnapshot.Scan(source, ignore);
        if (snapshot.Find(window) is null)
        {
            return AssistantButtonText.L(AssistantButtonText.WindowClosed);
        }

        if (snapshot.Find(button) is not { } found || found.CommandId != commandId || !ReferenceEquals(found.Window.Window, window))
        {
            return AssistantButtonText.L(AssistantButtonText.Gone);
        }

        if (found.Window.IsBlocked)
        {
            return AssistantButtonText.L(AssistantButtonText.Blocked);
        }

        return commandId is not null && AssistantCommandGrades.Grade(commandId) == AssistantCommandGrade.UserOnly
            ? AssistantButtonText.L(AssistantButtonText.UserOnlyNow)
            : null;
    }

    /// <summary>사람이 확인한 뒤: 다시 보고 누른다. 카드와 확인 창이 부른다.</summary>
    public static AssistantRunResult PressConfirmed(ScreenWindows source, WeakReference<Button> target, Window window, string? commandId)
    {
        if (WhyNot(source, target, window, commandId) is { } reason)
        {
            return new AssistantRunResult(AssistantRunStatus.NotUsable, reason);
        }

        try
        {
            return target.TryGetTarget(out var button) && Press(button)
                ? new AssistantRunResult(AssistantRunStatus.Done)
                : new AssistantRunResult(AssistantRunStatus.NotUsable, AssistantButtonText.L(AssistantButtonText.Gone));
        }
        catch (Exception ex)
        {
            Trace.TraceError("AI 가 확인받아 누른 단추에서 예외: {0}", ex);
            return new AssistantRunResult(AssistantRunStatus.Failed);
        }
    }

    /// <summary>누른 뒤 새로 열린 창이 생길 때까지 잠깐 기다린다(처리기가 창을 늦게 띄울 수 있다). 새 창 이름(UI 글 규칙)을 돌려준다.</summary>
    public static async Task<IReadOnlyList<string>> OpenedAsync(ScreenWindows source, IReadOnlyCollection<Window> before, TimeSpan wait)
    {
        var started = Stopwatch.GetTimestamp();
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        while (true)
        {
            var snapshot = ScreenSnapshot.Scan(source);
            var opened = snapshot.Windows.Where(w => !before.Contains(w.Window)).Select(w => w.Label).ToList();
            if (opened.Count > 0 || Stopwatch.GetElapsedTime(started) >= wait)
            {
                return opened;
            }

            await Task.Delay(30, CancellationToken.None).ConfigureAwait(true);
        }
    }

    /// <summary>오류 글 끝에 이름 목록을 붙인다. 관문이 300자에서 자르므로 넘지 않는 데까지만 넣는다.</summary>
    public static string WithNames(string message, IEnumerable<string> names, int limit = 290)
    {
        var sb = new StringBuilder(message);
        var first = true;
        foreach (var name in names)
        {
            var piece = (first ? " " : ", ") + "\"" + name + "\"";
            if (sb.Length + piece.Length + 1 > limit)
            {
                break;
            }

            sb.Append(piece);
            first = false;
        }

        if (!first)
        {
            sb.Append('.');
        }

        return sb.ToString();
    }
}
