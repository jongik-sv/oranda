using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.Ai.Assistant.Commands;

namespace Oranda.App.Features.Ai.Assistant.Buttons;

/// <summary>
/// AI 가 누르려는 단추의 확인 카드(설계 2026-12-18 wiki-app-tools-and-buttons C): 단추 이름 · 창 이름 · 「취소」·「누르기」. 사람이 「누르기」 를 눌러야 누른다.
/// 누를 때 단추가 아직 있는지·켜졌는지·막히지 않았는지 다시 보고(<see cref="ButtonPresser.PressConfirmed"/>), 아니면 까닭만 보이고 단추를 남긴다.
/// 메뉴 명령에 묶인 확인 등급 단추는 이 카드 대신 명령 카드(<see cref="AssistantCommandCard"/>)를 쓴다. 모양은 <c>AiChatView.axaml</c> 의 DataTemplate.
/// </summary>
public sealed partial class AssistantButtonCard : ObservableObject, IAssistantRequestCard
{
    private readonly Func<AssistantRunResult> _press;

    /// <param name="button">단추 이름(UI 글).</param>
    /// <param name="window">창 이름(UI 글이거나 「주 창」·「창 n」).</param>
    /// <param name="press">다시 보고 누른다.</param>
    internal AssistantButtonCard(string button, string window, Func<AssistantRunResult> press)
    {
        ArgumentNullException.ThrowIfNull(button);
        ArgumentNullException.ThrowIfNull(window);
        Title = AssistantButtonText.F(AssistantButtonText.ButtonTitle, button);
        WindowText = AssistantButtonText.F(AssistantButtonText.InWindow, window);
        _press = press ?? throw new ArgumentNullException(nameof(press));
    }

    /// <summary>무엇을 부탁받은 카드인지(창·단추). 같은 부탁이 되풀이되면 카드를 또 남기지 않는다.</summary>
    public object? Request { get; init; }

    public bool IsWaiting => !IsFinished;

    /// <summary>「「확인」 단추」.</summary>
    public string Title { get; }

    /// <summary>「창: 주 창」.</summary>
    public string WindowText { get; }

    /// <summary>단추를 누른 뒤의 알림. 없으면 빈 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _status = string.Empty;

    public bool HasStatus => Status.Length > 0;

    /// <summary>눌렀거나 그만두었다. 단추가 꺼진다.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PressCommand), nameof(DismissCommand))]
    private bool _isFinished;

    /// <summary>문제 보고서의 한 줄: 단추 이름과 마지막 알림(까닭은 넣지 않는다).</summary>
    internal string ReportLine => Title + (HasStatus ? " · " + (IsFinished ? Status : AssistantButtonText.F(AssistantButtonText.NotPressed, string.Empty).TrimEnd()) : string.Empty);

    private bool CanAct() => !IsFinished;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Press()
    {
        if (!CanAct())
        {
            return;
        }

        var result = _press();
        Status = result.Status switch
        {
            AssistantRunStatus.Done => AssistantButtonText.L(AssistantButtonText.Pressed),
            AssistantRunStatus.NotUsable => AssistantButtonText.F(AssistantButtonText.NotPressed, result.Reason),
            _ => AssistantButtonText.L(AssistantButtonText.Failed),
        };
        IsFinished = result.Status != AssistantRunStatus.NotUsable; // 까닭을 고친 뒤 다시 누를 수 있다
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Dismiss()
    {
        if (!CanAct())
        {
            return;
        }

        Status = AssistantButtonText.L(AssistantButtonText.Dismissed);
        IsFinished = true;
    }
}
