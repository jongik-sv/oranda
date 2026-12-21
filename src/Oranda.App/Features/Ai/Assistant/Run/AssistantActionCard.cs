using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Oranda.App.Features.Ai.Assistant.Run;

/// <summary>카드의 단추를 누른 결과: 보일 알림과 단추를 끌지(끝났는지).</summary>
/// <param name="Status">카드에 보일 한 줄(화면 언어).</param>
/// <param name="Finished">끝났다(단추가 꺼진다). 거짓이면 까닭을 고친 뒤 다시 누를 수 있다.</param>
internal sealed record AssistantActionResult(string Status, bool Finished);

/// <summary>
/// AI 가 부탁한 실행·저장의 카드(사용자 결정 2026-12-21): 제목 · 대상 탭 · 문장 미리 보기 · 안내 · 「그만두기」·「실행」(또는 「저장…」).
/// 사람이 눌러야 한다. 누를 때마다 처리자가 탭·결과·접속을 다시 보고, 할 수 없으면 까닭만 보이고 단추를 남긴다. 모양은 <c>AiChatView.axaml</c> 의 DataTemplate.
/// </summary>
public sealed partial class AssistantActionCard : ObservableObject, IAssistantRequestCard
{
    private readonly Func<CancellationToken, Task<AssistantActionResult>> _act;
    private readonly string _dismissed;

    /// <param name="title">무엇을 하는지(「SQL 실행」·「Excel 로 저장」).</param>
    /// <param name="target">대상 탭 이름(사람 화면에만 보인다).</param>
    /// <param name="detail">실행할 문장 앞부분 등. 없으면 null.</param>
    /// <param name="note">누르면 무엇이 되는지 한 문장.</param>
    /// <param name="actionLabel">단추 글(「실행」·「저장…」).</param>
    /// <param name="act">누를 때 할 일.</param>
    /// <param name="dismissed">「그만두기」 뒤의 알림. 없으면 「그만두었습니다. 실행하지 않았습니다.」.</param>
    internal AssistantActionCard(string title, string target, string? detail, string note, string actionLabel, Func<CancellationToken, Task<AssistantActionResult>> act, string? dismissed = null)
    {
        _dismissed = dismissed ?? AssistantRunText.L(AssistantRunText.RunDismissed);
        Title = title ?? throw new ArgumentNullException(nameof(title));
        TargetText = AssistantRunText.F(AssistantRunText.Target, target);
        Detail = detail;
        Note = note ?? throw new ArgumentNullException(nameof(note));
        ActionLabel = actionLabel ?? throw new ArgumentNullException(nameof(actionLabel));
        DismissLabel = AssistantRunText.L(AssistantRunText.Dismiss);
        _act = act ?? throw new ArgumentNullException(nameof(act));
    }

    /// <summary>무엇을 부탁받은 카드인지. 같은 부탁이 되풀이되면 카드를 또 남기지 않는다.</summary>
    public object? Request { get; init; }

    public bool IsWaiting => !IsFinished;

    public string Title { get; }

    /// <summary>「대상: AI·TB 컬럼 목록」.</summary>
    public string TargetText { get; }

    public string? Detail { get; }

    public bool HasDetail => !string.IsNullOrEmpty(Detail);

    public string Note { get; }

    public string ActionLabel { get; }

    public string DismissLabel { get; }

    /// <summary>단추를 누른 뒤의 알림. 없으면 빈 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _status = string.Empty;

    public bool HasStatus => Status.Length > 0;

    /// <summary>했거나 그만두었다. 단추가 꺼진다.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ActCommand), nameof(DismissCommand))]
    private bool _isFinished;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ActCommand), nameof(DismissCommand))]
    private bool _isRunning;

    /// <summary>문제 보고서의 한 줄: 제목과 마지막 알림(대상 탭 이름·문장은 넣지 않는다).</summary>
    internal string ReportLine => Title + (HasStatus ? " · " + Status : string.Empty);

    private bool CanAct() => !IsFinished && !IsRunning;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task ActAsync(CancellationToken ct)
    {
        if (!CanAct())
        {
            return;
        }

        IsRunning = true;
        try
        {
            var result = await _act(ct).ConfigureAwait(true);
            Status = result.Status;
            IsFinished = result.Finished;
        }
        catch (OperationCanceledException)
        {
            Status = AssistantRunText.L(AssistantRunText.Canceled);
        }
#pragma warning disable CA1031 // 카드 단추의 어떤 실패도 대화 창을 무너뜨리지 않는다: 실패로 알리고 다시 누를 수 있게 둔다(원문은 기록에만).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            System.Diagnostics.Trace.TraceWarning("AI 실행 카드 실패: {0}: {1}", ex.GetType().Name, ex.Message);
            Status = AssistantRunText.L(AssistantRunText.Failed);
        }
        finally
        {
            IsRunning = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Dismiss()
    {
        if (!CanAct())
        {
            return;
        }

        Status = _dismissed;
        IsFinished = true;
    }
}
