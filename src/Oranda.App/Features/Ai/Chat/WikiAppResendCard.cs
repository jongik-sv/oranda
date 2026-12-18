using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>
/// 위키가 SQL 없이 답했을 때 남기는 카드(사용자 결정 2026-12-18): 「앱 명령으로 다시 보내기」 를 누르면 같은 글을 앱에 대한 부탁(앱 도구를 연 일반 대화)으로 다시 보낸다.
/// 위키를 켠 대화는 글을 낱말로 갈라 위키·앱으로 보내는데(<see cref="Assistant.AppRequestRoute"/>), 규칙이 놓친 말(「세션 모니터링 열어줘」 등)의 대비책이다.
/// 한 번만 보낸다. 모양은 <c>AiChatView.axaml</c> 의 DataTemplate.
/// </summary>
public sealed partial class WikiAppResendCard : ObservableObject
{
    private readonly Func<bool?> _resend;

    /// <param name="resend">같은 글을 앱 요청으로 다시 보낸다. 보냈으면 true, 다른 답을 기다리는 중이면 false, 대화가 바뀌었으면 null.</param>
    public WikiAppResendCard(Func<bool?> resend) => _resend = resend ?? throw new ArgumentNullException(nameof(resend));

    /// <summary>카드 머리 한 줄.</summary>
    public string Title { get; } = WikiChatText.L(WikiChatText.AppResendTitle);

    /// <summary>단추 글.</summary>
    public string ButtonText { get; } = WikiChatText.L(WikiChatText.AppResendButton);

    /// <summary>이미 다시 보냈다(단추를 끈다).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResendCommand))]
    private bool _sent;

    /// <summary>단추를 누른 뒤의 알림. 없으면 빈 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _status = string.Empty;

    public bool HasStatus => Status.Length > 0;

    private bool CanResend() => !Sent;

    [RelayCommand(CanExecute = nameof(CanResend))]
    private void Resend()
    {
        switch (_resend())
        {
            case true:
                Sent = true;
                Status = string.Empty;
                break;
            case false:
                Status = WikiChatText.L(WikiChatText.AppResendBusy);
                break;
            case null:
                Sent = true; // 대화가 바뀌었다: 다시 눌러도 보낼 수 없다
                Status = WikiChatText.L(WikiChatText.AppResendStale);
                break;
        }
    }
}
