using System.Collections.Frozen;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Localization;
using Oranda.App.Shell;
using Oranda.App.Shell.Controls;
using Oranda.App.Shell.Menus;

namespace Oranda.App.Features.Ai.Assistant.Buttons;

/// <summary>
/// 단추 도구가 보는 창들: 주 창, 데스크톱 수명 주기의 창(소유자 없는 떠 있는 도구 창 포함), 그 창들이 소유한 창(대화상자). 보이는 것만, 주 창이 먼저다.
/// 시험은 주 창과 그 밖의 창을 직접 준다(헤드리스에는 데스크톱 수명 주기가 없다).
/// </summary>
internal sealed class ScreenWindows(Func<Window?> main, Func<IEnumerable<Window>> others)
{
    public static ScreenWindows From(IServiceProvider services) => new(
        () => (services.GetService(typeof(ShellController)) as ShellController)?.MainWindow ?? DialogShell.MainWindow,
        () => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows ?? []);

    public Window? Main => main();

    /// <summary>보이는 창. 주 창, 그 밖의 창(열린 차례), 각 창이 소유한 창(그 창 바로 뒤). 같은 창은 한 번만.</summary>
    public IReadOnlyList<Window> Visible()
    {
        var list = new List<Window>();
        var seen = new HashSet<Window>(ReferenceEqualityComparer.Instance);
        void Add(Window window)
        {
            if (!seen.Add(window) || !window.IsVisible)
            {
                return;
            }

            list.Add(window);
            foreach (var owned in window.OwnedWindows)
            {
                Add(owned);
            }
        }

        if (Main is { } first)
        {
            Add(first);
        }

        foreach (var window in others())
        {
            Add(window);
        }

        return list;
    }
}

/// <summary>열린 창 하나.</summary>
/// <param name="Label">모델에 보내는 이름: 제목(없으면 자동화 이름)이 UI 글이면 그 글, 아니면 「주 창」·「창 n」.</param>
/// <param name="IsModal">대화상자(모달)로 열렸다.</param>
/// <param name="IsBlocked">대화상자가 열려 있고 이 창은 맨 위 대화상자가 아니다: 누를 수 없다.</param>
/// <param name="IsUserOnly">허가·비밀번호 창처럼 사람만 누르는 창(<see cref="AssistantButtons.HiddenProperty"/>, 비밀번호 칸, 숨김 표시가 있는 창이 띄운 창): 단추를 보지 않는다.</param>
internal sealed record ScreenWindow(Window Window, string Label, bool IsMain, bool IsActive, bool IsModal, bool IsBlocked, bool IsUserOnly);

/// <summary>누를 수 있는(보이고 켜진, 숨김 밖의, 이름이 UI 글이거나 내장 명령 제목인) 단추 하나.</summary>
/// <param name="Name">정리한 이름(앞뒤 공백을 빼고 사이 공백을 하나로).</param>
/// <param name="CommandId">메뉴 명령에 묶인 단추(<see cref="RegistryCommand"/>)면 그 명령 id.</param>
/// <param name="IsMarkedUserOnly">단추나 그 위의 판에 <see cref="AssistantButtons.UserOnlyProperty"/> 가 있다(사람만 누른다).</param>
internal sealed record ScreenButton(Button Control, string Name, ScreenWindow Window, string? CommandId, bool IsMarkedUserOnly = false)
{
    public bool IsToggle => Control is ToggleButton;

    /// <summary><c>button</c>·<c>toggle</c>.</summary>
    public string Kind => IsToggle ? "toggle" : "button";

    /// <summary>켜고 끄는 단추의 지금 상태(<c>on</c>·<c>off</c>). 아니거나 정해지지 않았으면 null.</summary>
    public string? State => Control is ToggleButton toggle ? toggle.IsChecked switch { true => "on", false => "off", _ => null } : null;
}

/// <summary>
/// 지금 화면의 창과 단추 한 벌. <c>list_buttons</c>·<c>press_button</c>·확인 뒤 다시 보기가 모두 이것만 쓴다(설계 2026-12-18 wiki-app-tools-and-buttons C).
/// 데이터는 모델에 보내지 않는다: 단추 이름과 창 이름은 앱이 정한 UI 글(<see cref="UiLiterals"/>)만이다. UI 스레드에서 부른다.
/// </summary>
internal sealed class ScreenSnapshot
{
    private ScreenSnapshot(IReadOnlyList<ScreenWindow> windows, IReadOnlyList<ScreenButton> buttons, ScreenWindow? topModal)
    {
        Windows = windows;
        Buttons = buttons;
        TopModal = topModal;
    }

    /// <summary>보이는 창(주 창이 먼저).</summary>
    public IReadOnlyList<ScreenWindow> Windows { get; }

    /// <summary>사람만 누르는 창을 뺀 모든 창의 단추. 막힌 창의 단추도 들어 있다(누를 때 <see cref="ScreenWindow.IsBlocked"/> 를 본다).</summary>
    public IReadOnlyList<ScreenButton> Buttons { get; }

    /// <summary>맨 위 대화상자. 있으면 이 창의 단추만 누를 수 있다.</summary>
    public ScreenWindow? TopModal { get; }

    /// <summary>창을 말하지 않았을 때: 맨 위 대화상자 → 앞 창 → 주 창 → 첫 창.</summary>
    public ScreenWindow? Default => TopModal ?? Windows.FirstOrDefault(w => w.IsActive) ?? Windows.FirstOrDefault(w => w.IsMain) ?? (Windows.Count > 0 ? Windows[0] : null);

    /// <summary>지금 화면을 훑는다.</summary>
    /// <param name="ignore">없는 셈 치는 창(확인 창이 자기를 닫기 전에 다시 볼 때).</param>
    public static ScreenSnapshot Scan(ScreenWindows source, Window? ignore = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        var main = source.Main;
        var visible = source.Visible().Where(w => !ReferenceEquals(w, ignore)).ToList();

        // 맨 위 대화상자: 보이는 대화상자를 소유하지 않은 대화상자. 둘 이상이면 나중에 열린 것.
        var top = visible.LastOrDefault(w => w.IsDialog && !w.OwnedWindows.Any(o => o.IsVisible && o.IsDialog && !ReferenceEquals(o, ignore)));
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var windows = new List<ScreenWindow>(visible.Count);
        for (var i = 0; i < visible.Count; i++)
        {
            var window = visible[i];
            var isMain = ReferenceEquals(window, main);
            var title = FirstText(window.Title, AutomationProperties.GetName(window));
            var label = title is not null && UiLiterals.IsKnown(title) && used.Add(title)
                ? title
                : isMain ? AssistantButtonText.L(AssistantButtonText.MainWindow) : AssistantButtonText.F(AssistantButtonText.WindowN, i + 1);
            used.Add(label);
            windows.Add(new ScreenWindow(window, label, isMain, window.IsActive, window.IsDialog, top is not null && !ReferenceEquals(window, top), IsUserOnly(window)));
        }

        var buttons = new List<ScreenButton>();
        foreach (var window in windows.Where(w => !w.IsUserOnly))
        {
            foreach (var (button, userOnly) in ButtonsIn(window.Window))
            {
                if (button.IsEffectivelyVisible && button.IsEffectivelyEnabled && NameOf(button) is { } name)
                {
                    buttons.Add(new ScreenButton(button, name, window, (button.Command as RegistryCommand)?.CommandId, userOnly));
                }
            }
        }

        return new ScreenSnapshot(windows, buttons, top is null ? null : windows.First(w => ReferenceEquals(w.Window, top)));
    }

    /// <summary>창 이름(공백·대소문자 무시, 전체가 같음)으로 찾는다.</summary>
    public ScreenWindow? FindWindow(string label)
    {
        var wanted = UiLiterals.Normalize(label);
        return Windows.FirstOrDefault(w => string.Equals(w.Label, wanted, StringComparison.OrdinalIgnoreCase));
    }

    public ScreenWindow? Find(Window window) => Windows.FirstOrDefault(w => ReferenceEquals(w.Window, window));

    public ScreenButton? Find(Button control) => Buttons.FirstOrDefault(b => ReferenceEquals(b.Control, control));

    public IEnumerable<ScreenButton> In(ScreenWindow window) => Buttons.Where(b => ReferenceEquals(b.Window, window));

    /// <summary>이름(공백·대소문자 무시, 전체가 같음)이 같은 단추.</summary>
    public static bool Matches(ScreenButton button, string name) =>
        string.Equals(button.Name, UiLiterals.Normalize(name), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 단추 이름: 비어 있지 않은 첫 출처(자동화 이름 → 글 내용 또는 판 안의 첫 글 → 풍선 도움말 글) 하나만 본다.
    /// 그 글이 UI 글이 아니면 이름이 없는 것으로 본다 — 다음 출처로 넘어가면 데이터 이름의 단추가 흔한 도움말 글로 목록에 오른다.
    /// 이름이 없고 내장 메뉴 명령에 묶인 단추(아이콘과 풍선 도움말만 있는 도구 막대 단추)는 그 명령의 제목(<see cref="CommandTitle"/>)을 쓴다.
    /// </summary>
    internal static string? NameOf(Button button)
    {
        var content = button.Content switch
        {
            string text => text,
            Control control => FirstTextBlock(control),
            _ => null,
        };
        var name = FirstText(AutomationProperties.GetName(button), content, ToolTip.GetTip(button) as string);
        return name is not null && UiLiterals.IsKnown(name) ? name : CommandTitle(button);
    }

    /// <summary>
    /// 내장 메뉴 명령에 묶인 단추의 이름: 앱의 명령 제목 표(<see cref="StringCatalog"/> 의 <c>Cmd.&lt;id&gt;</c>, 지금 화면 언어)에 있는 제목. 끝의 「…」 는 뗀다.
    /// 단추의 글·도움말이나 제목을 바꾸는 길(<see cref="ShellText.TitleOverride"/>·확장 리소스)은 보지 않는다 — 데이터가 섞일 수 있다.
    /// 표에 없는 id(실행 중에 사용자가 제목을 지어 등록한 명령)와 인자를 넘기는 단추(인자가 데이터일 수 있다)는 이름이 없다.
    /// </summary>
    private static string? CommandTitle(Button button)
    {
        if (button.Command is not RegistryCommand command || button.CommandParameter is not null
            || StringCatalog.Get(LiteralTranslator.Language, "Cmd." + command.CommandId) is not { } title)
        {
            return null;
        }

        var name = UiLiterals.Normalize(title);
        foreach (var ellipsis in Ellipses)
        {
            if (name.EndsWith(ellipsis, StringComparison.Ordinal))
            {
                name = name[..^ellipsis.Length].TrimEnd();
                break;
            }
        }

        return name.Length > 0 ? name : null;
    }

    /// <summary>메뉴 제목 끝의 「더 묻는다」 표시.</summary>
    private static readonly string[] Ellipses = ["…", "..."];

    /// <summary>비어 있지 않은 첫 글을 정리해 돌려준다. 모두 비었으면 null.</summary>
    private static string? FirstText(params string?[] texts)
    {
        foreach (var text in texts)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                return UiLiterals.Normalize(text);
            }
        }

        return null;
    }

    private static string? FirstTextBlock(Control control) =>
        control.GetSelfAndVisualDescendants().OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t))
        ?? control.GetSelfAndLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));

    /// <summary>
    /// 창 안의 단추와 사람 몫 표시 여부. 숨김 표시가 있는 곳과 AI 대화 패널(카드의 「실행」·「허용」)은 들어가지 않는다.
    /// 사람 몫 표시(<see cref="AssistantButtons.UserOnlyProperty"/>)는 단 컨트롤 아래 단추 모두에 물려준다.
    /// </summary>
    private static List<(Button Button, bool UserOnly)> ButtonsIn(Window window)
    {
        var found = new List<(Button, bool)>();
        var stack = new Stack<(Visual Visual, bool UserOnly)>();
        stack.Push((window, false));
        while (stack.Count > 0)
        {
            var (visual, userOnly) = stack.Pop();
            if (visual is Control control)
            {
                if (AssistantButtons.GetHidden(control) || control is AiChatView)
                {
                    continue;
                }

                userOnly |= AssistantButtons.GetUserOnly(control);
            }

            if (visual is Button button)
            {
                found.Add((button, userOnly));
            }

            // 화면 차례대로 보이게 거꾸로 넣는다.
            var children = visual.GetVisualChildren().ToList();
            for (var i = children.Count - 1; i >= 0; i--)
            {
                stack.Push((children[i], userOnly));
            }
        }

        return found;
    }

    /// <summary>
    /// 사람만 누르는 창: 뿌리에 숨김 표시가 있거나, 비밀번호 칸이 있거나(표시를 잊은 비밀번호 창도 막는다), 이 창을 띄운 창(주인 창 사슬)에 숨김 표시가 있다 —
    /// 접속 관리자·설정 같은 창이 띄운 예/아니오 확인은 그 창의 일부다.
    /// </summary>
    private static bool IsUserOnly(Window window) =>
        AssistantButtons.GetHidden(window)
        || window.GetVisualDescendants().OfType<TextBox>().Any(box => box.PasswordChar != default)
        || window.GetLogicalDescendants().OfType<TextBox>().Any(box => box.PasswordChar != default)
        || HasHiddenOwner(window);

    private static bool HasHiddenOwner(Window window)
    {
        for (var owner = window.Owner as Window; owner is not null; owner = owner.Owner as Window)
        {
            if (AssistantButtons.GetHidden(owner))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// 앱이 정한 UI 글: 문구 표(<c>literals-en.json</c>)의 한국어 글과 그 영어 값. 단추·창 이름은 이 안에 있을 때만 모델로 나간다.
/// 명령 제목은 이 집합에 넣지 않는다 — 사용자가 이름을 짓는 동적 명령(이름 붙인 배치·외부 도구)의 제목이 데이터다.
/// 명령에 묶인 단추는 따로 그 명령 id 로 앱의 제목 표만 찾는다(<see cref="ScreenSnapshot.NameOf"/>, 설계 2026-12-18 후속 1).
/// </summary>
internal static class UiLiterals
{
    private static readonly Lazy<FrozenSet<string>> Known = new(() =>
        LiteralTranslator.Table.Keys.Concat(LiteralTranslator.Table.Values).Select(Normalize).Where(t => t.Length > 0).ToFrozenSet(StringComparer.Ordinal));

    public static bool IsKnown(string text) => Known.Value.Contains(Normalize(text));

    /// <summary>앞뒤 공백을 빼고 사이 공백(줄바꿈 포함)을 하나로.</summary>
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sb = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text.Trim())
        {
            if (char.IsWhiteSpace(c))
            {
                space = true;
                continue;
            }

            if (space)
            {
                sb.Append(' ');
                space = false;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }
}
