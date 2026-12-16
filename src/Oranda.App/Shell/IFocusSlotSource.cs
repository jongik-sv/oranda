namespace Oranda.App.Shell;

/// <summary>
/// 포커스 자리의 이름도 아는 문맥 키. 키만 물어서는 알 수 없는 「지금 어느 화면인가」 를 명령 처리기가 묻는다(F1).
/// 키를 감싸 다르게 답하는 쪽은 자리도 같은 화면으로 답한다.
/// </summary>
internal interface IFocusSlotSource
{
    string? FocusSlot { get; }
}
