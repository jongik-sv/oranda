using System.Globalization;
using Oranda.App.Features.Ai.Assistant.Commands;

namespace Oranda.App.Features.Ai.Assistant.Buttons;

/// <summary>
/// 단추 도구의 화면 글(창 이름·확인 카드·확인 창). 바인딩·코드로 보이므로 <see cref="Localization.LiteralTranslator"/> 가 바꾸지 않는다:
/// 영어 화면이면 만들 때 문구 표(literals-en.json)의 영어를 쓴다(<see cref="AssistantCommandText.L"/>).
/// </summary>
public static class AssistantButtonText
{
    /// <summary>제목이 UI 글이 아닌(접속 이름이 든) 주 창의 이름.</summary>
    public const string MainWindow = "주 창";

    /// <summary>제목이 UI 글이 아닌 다른 창의 이름. {0} = 주 창을 1 로 센 차례.</summary>
    public const string WindowN = "창 {0}";

    /// <summary>카드 제목. {0} = 단추 이름.</summary>
    public const string ButtonTitle = "「{0}」 단추";

    /// <summary>카드·확인 창의 창 줄. {0} = 창 이름.</summary>
    public const string InWindow = "창: {0}";

    /// <summary>카드 모양(<c>AiChatView.axaml</c>)에 바로 적은 글.</summary>
    public const string CardAsk = "AI 가 이 단추를 누르려 합니다. 「누르기」 를 눌러야 눌립니다.";
    public const string Press = "누르기";
    public const string PressTip = "사람이 누른 것과 같이 이 단추를 누릅니다";
    public const string Cancel = "취소";
    public const string CancelTip = "이 단추를 누르지 않습니다";

    /// <summary>대화 패널이 대화상자에 막혀 있을 때 그 대화상자 위에 뜨는 확인 창.</summary>
    public const string ConfirmTitle = "AI 단추 누르기";

    /// <summary>{0} = 단추 이름.</summary>
    public const string ConfirmAsk = "AI 가 「{0}」 단추를 누르려 합니다.";

    public const string Pressed = "눌렀습니다.";
    public const string NotPressed = "누르지 않았습니다. {0}";
    public const string Failed = "누르다 오류가 났습니다. 화면을 확인하세요.";
    public const string Dismissed = "그만두었습니다. 누르지 않았습니다.";

    /// <summary>확인한 뒤 단추가 없어졌다(창이 바뀌었거나, 꺼졌거나, 숨겨졌다).</summary>
    public const string Gone = "그 단추가 사라졌거나 꺼졌습니다. 필요하면 AI 에게 다시 부탁하세요.";
    public const string WindowClosed = "그 단추의 창이 닫혔습니다. 필요하면 AI 에게 다시 부탁하세요.";
    public const string Blocked = "그 창 위에 다른 창이 열려 있습니다. 그 창을 먼저 닫은 뒤 누르세요.";
    public const string UserOnlyNow = "이 단추가 실행하는 명령은 이제 사람만 실행할 수 있습니다.";

    /// <summary>시험이 영어 표를 확인하는 글 전부.</summary>
    public static IReadOnlyList<string> All { get; } =
        [MainWindow, WindowN, ButtonTitle, InWindow, CardAsk, Press, PressTip, Cancel, CancelTip, ConfirmTitle, ConfirmAsk, Pressed, NotPressed, Failed, Dismissed,
        Gone, WindowClosed, Blocked, UserOnlyNow];

    /// <summary>영어 화면이면 표의 영어로, 아니면 그대로.</summary>
    public static string L(string korean) => AssistantCommandText.L(korean);

    /// <summary>틀(<c>{0}</c>)을 언어에 맞게 고른 뒤 값을 채운다.</summary>
    public static string F(string template, params object?[] args) => string.Format(CultureInfo.CurrentCulture, L(template), args);
}
