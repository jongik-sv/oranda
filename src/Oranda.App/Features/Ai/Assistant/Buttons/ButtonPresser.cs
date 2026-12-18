using System.Collections.Frozen;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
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

    /// <summary>누르지 않는다(사람만 실행하는 메뉴 명령, 또는 이름이 DB·파일에 쓰거나 돌리는 일을 말하는 단추).</summary>
    UserOnly,
}

/// <summary>
/// 단추의 등급, 자동화 피어로 누르기, 확인 뒤 다시 보고 누르기. 도구(<see cref="PressButtonHandler"/>)·카드(<see cref="AssistantButtonCard"/>)·확인 창(<see cref="ButtonConfirmWindow"/>)이 같이 쓴다.
/// UI 스레드에서 부른다.
/// </summary>
internal static partial class ButtonPresser
{
    /// <summary>
    /// 메뉴 명령이 아닌 단추를 사람 몫으로 만드는 한국어 낱말(이름 어디에 있어도). 같은 일의 메뉴 명령이 사람 몫이라(실행·트랜잭션·세션 끝내기·컴파일·휴지통·복사)
    /// 카드 한 번으로 비켜 가지 못하게 한다. 「지우기」 는 넣지 않는다(출력·거르기·검색 지우기는 앱 안의 글만 지운다).
    /// </summary>
    private static readonly string[] UserOnlyKorean =
    [
        "실행", "커밋", "롤백", "반영", "원복", "컴파일", "비우기", "끊기", "끝내기", "세션 종료", "삭제", "복사", "적용", "생성", "수집", "권한",
        "내보내기", "가져오기", "덮어쓰기", "트레이스", "다시 넣기",
    ];

    /// <summary>한국어 단추와 그 영어가 짝으로 사람 몫인 이름들(한쪽만 걸려도 둘 다). 영어 화면의 「Clear all」(=전체 비우기)도 막는다.</summary>
    private static readonly Lazy<FrozenSet<string>> UserOnlyPairs = new(() =>
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (korean, english) in LiteralTranslator.Table)
        {
            if (UserOnlyWords(korean) || UserOnlyWords(english))
            {
                names.Add(UiLiterals.Normalize(korean));
                names.Add(UiLiterals.Normalize(english));
            }
        }

        return names.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    });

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

    /// <summary>메뉴 명령이 아닌 단추의 이름(한국어나 영어)이 DB·파일에 쓰거나 돌리는 일을 말하면 사람 몫이다. 짝의 다른 말도 본다.</summary>
    internal static bool IsUserOnlyName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var normalized = UiLiterals.Normalize(name);
        return UserOnlyWords(normalized) || UserOnlyPairs.Value.Contains(normalized);
    }

    private static bool UserOnlyWords(string text)
    {
        foreach (var word in UserOnlyKorean)
        {
            if (text.Contains(word, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return UserOnlyEnglish().IsMatch(text) || (SaveWord().IsMatch(text) && DatabaseWord().IsMatch(text));
    }

    /// <summary>영어 낱말은 낱말 첫머리에서만 본다(「skill」 의 kill, 「truncate」 의 run 을 잡지 않게).</summary>
    [GeneratedRegex(@"\b(?:run|rerun|execute|commit|roll ?back|apply|revert|restore|compile|recompile|purge|disconnect|kill|end session|delete|copy|create|drop|truncate|gather|grant|revoke|export|import|overwrite|trace)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UserOnlyEnglish();

    /// <summary>「저장」 은 DB 에 저장할 때만 사람 몫이다(파일 저장은 저장 대화상자에서 사람이 마친다).</summary>
    [GeneratedRegex(@"저장|\bsave", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SaveWord();

    [GeneratedRegex(@"\bdb|database|데이터베이스", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DatabaseWord();

    /// <summary>
    /// 사람만 누르는 단추: 사람 몫 표시(<see cref="AssistantButtons.UserOnlyProperty"/>)가 있거나, 메뉴 명령에 묶여 그 명령이 사람만 실행하는 것이거나,
    /// 메뉴 명령이 아니고 이름이 DB·파일에 쓰거나 돌리는 일을 말한다. 목록은 이 단추에 사람 몫 표시를 붙이고 누르기는 거절한다.
    /// </summary>
    public static bool IsUserOnly(ScreenButton button)
    {
        ArgumentNullException.ThrowIfNull(button);
        return button.IsMarkedUserOnly
            || (button.CommandId is { } id ? AssistantCommandGrades.Grade(id) == AssistantCommandGrade.UserOnly : IsUserOnlyName(button.Name));
    }

    /// <summary>
    /// 사람 몫(<see cref="IsUserOnly"/>)이면 거절. 그 밖에 메뉴 명령에 묶인 단추는 그 명령의 앱 안 등급(<see cref="AssistantCommandGrades.Grade"/>)을 그대로 쓰고,
    /// 바로 실행해도 열린 튜닝 도우미의 벤치마크를 지우면 묻는다.
    /// 메뉴 명령이 아닌 단추는 펼치기·접기·모두 펼치기·모두 접기만 바로, 그 밖은 확인(새로고침·찾기도 DB 에 쿼리를 보낼 수 있고 다음은 마법사를 넘긴다).
    /// </summary>
    public static ButtonGrade Grade(ScreenButton button, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(button);
        if (IsUserOnly(button))
        {
            return ButtonGrade.UserOnly;
        }

        if (button.CommandId is not { } id)
        {
            return NowNames.Value.Contains(button.Name) ? ButtonGrade.Now : ButtonGrade.Confirm;
        }

        return AssistantCommandGrades.Grade(id) switch
        {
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
    /// 확인한 단추를 지금도 누를 수 있는지 다시 본다: 창이 열려 있고, 단추가 보이고 켜져 있고 숨김 밖이며 이름이 있고, 그 위에 다른 대화상자가 없고,
    /// 같은 메뉴 명령에 묶여 있고 사람 몫(<see cref="IsUserOnly"/>)이 되지 않았다. 누를 수 있으면 null, 아니면 까닭(화면 언어).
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

        return IsUserOnly(found) ? AssistantButtonText.L(AssistantButtonText.UserOnlyNow) : null;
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
