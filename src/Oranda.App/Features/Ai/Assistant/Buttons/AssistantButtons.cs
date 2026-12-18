using Avalonia;
using Avalonia.Controls;

namespace Oranda.App.Features.Ai.Assistant.Buttons;

/// <summary>
/// 앱 안 대화의 단추 도구(<c>list_buttons</c>·<c>press_button</c>, 설계 2026-12-18 wiki-app-tools-and-buttons C)가 보지 않는 곳의 표시.
/// <c>AssistantButtons.Hidden="True"</c> 를 단 컨트롤(창이면 창 전체) 아래의 단추는 목록에도 없고 AI 가 누를 수도 없다.
/// 허가·동의를 받는 곳(외부 명령 확인 띠, AI 에 보내기 확인 창, 외부 에이전트 허가, 비밀번호·접속 정보·API 키를 받는 창, 설정 창)과 단추 확인 창 자신에 단다.
/// </summary>
public sealed class AssistantButtons
{
    /// <summary>이 컨트롤 아래의 단추를 AI 가 보지도 누르지도 못한다. 물려받지 않는다 — 찾는 쪽이 뿌리에서 아래로 걷다 여기서 멈춘다.</summary>
    public static readonly AttachedProperty<bool> HiddenProperty =
        AvaloniaProperty.RegisterAttached<AssistantButtons, Control, bool>("Hidden");

    /// <summary>
    /// 이 단추(판에 달면 그 아래 단추 모두)는 사람만 누른다: 파일·위키·설정 파일·DB 에 바로 쓰는 단추(설계 2026-12-18 후속 3).
    /// <see cref="HiddenProperty"/> 와 달리 목록에는 있어(모델이 사용자에게 어디 있는지 말할 수 있게) 사람 몫 표시가 붙고, <c>press_button</c> 은 거절한다.
    /// </summary>
    public static readonly AttachedProperty<bool> UserOnlyProperty =
        AvaloniaProperty.RegisterAttached<AssistantButtons, Control, bool>("UserOnly");

    private AssistantButtons()
    {
    }

    public static bool GetHidden(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        return control.GetValue(HiddenProperty);
    }

    public static void SetHidden(Control control, bool value)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetValue(HiddenProperty, value);
    }

    public static bool GetUserOnly(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        return control.GetValue(UserOnlyProperty);
    }

    public static void SetUserOnly(Control control, bool value)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetValue(UserOnlyProperty, value);
    }
}
