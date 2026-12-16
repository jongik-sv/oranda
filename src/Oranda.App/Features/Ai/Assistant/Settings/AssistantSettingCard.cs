using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Oranda.App.Features.Ai.Assistant.Settings;

/// <summary>설정 카드의 상태.</summary>
public enum SettingCardState
{
    /// <summary>저장하는 중(단추 없음).</summary>
    Working,

    /// <summary>아직 바꾸지 않았다: 「바꾸기」·「그만두기」.</summary>
    Confirm,

    /// <summary>바꿨다: 「되돌리기」.</summary>
    Applied,

    /// <summary>되돌렸다.</summary>
    Undone,

    /// <summary>바꾸지 않고 끝났다.</summary>
    Dismissed,
}

/// <summary>
/// 대화 창의 설정 카드(설계 2026-12-16 ai-menu-help §3.3): 항목 · 지금 값 → 새 값 · 언제 적용되나 · 지워지는 기록 경고 · 단추 · 누른 뒤 알림.
/// 단추는 누를 때 설정 창·읽기 전용·지금 값을 다시 본다. 「되돌리기」는 지금 값이 AI 가 넣은 값일 때만 된다.
/// 글은 읽을 때의 화면 언어로 만든다. UI 스레드에서만 쓴다. 모양은 <c>AiChatView.axaml</c> 의 DataTemplate.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "단추 글은 바인딩이 읽는 인스턴스 속성이다.")]
public sealed partial class AssistantSettingCard : ObservableObject, IAssistantRequestCard
{
    private readonly AssistantSettingWriter _writer;
    private readonly SettingEntry _entry;
    private readonly object? _new;
    private object? _old;
    private (string Key, string? Detail)? _status;

    /// <param name="writer">설정을 쓰는 길.</param>
    /// <param name="entry">바꿀 항목.</param>
    /// <param name="oldValue">카드를 만들 때의 값.</param>
    /// <param name="newValue">넣을 값(검증을 지난 값).</param>
    internal AssistantSettingCard(AssistantSettingWriter writer, SettingEntry entry, object? oldValue, object? newValue)
    {
        _writer = writer;
        _entry = entry;
        _old = oldValue;
        _new = newValue;
        State = entry.Grade == SettingGrade.Confirm ? SettingCardState.Confirm : SettingCardState.Working;
    }

    public SettingCardState State { get; private set; }

    /// <summary>묻는 항목과 새 값. 바로 바꾸는 항목은 묻지 않으므로 null.</summary>
    public object? Request => _entry.Grade == SettingGrade.Confirm ? (_entry.Key, _new) : null;

    public bool IsWaiting => State == SettingCardState.Confirm;

    public string Title => SettingText.Get(State switch
    {
        SettingCardState.Confirm => "Ai.setting.card.confirm",
        SettingCardState.Applied => "Ai.setting.card.applied",
        SettingCardState.Undone => "Ai.setting.card.undone",
        SettingCardState.Dismissed => "Ai.setting.card.dismissed",
        _ => "Ai.setting.card.working",
    });

    /// <summary>「탭 · 항목」.</summary>
    public string Item => SettingText.Item(_entry);

    /// <summary>「전 값 → 새 값」. 되돌렸으면 되돌린 쪽으로.</summary>
    public string Change
    {
        get
        {
            var (from, to) = State == SettingCardState.Undone ? (_new, _old) : (_old, _new);
            return SettingText.Value(_entry, from) + " → " + SettingText.Value(_entry, to);
        }
    }

    /// <summary>언제 쓰이는지(바꾸기 전·바꾼 뒤·되돌린 뒤). 저장하면 바로 쓰이는 항목은 빈 글.</summary>
    public string Applies => State is SettingCardState.Confirm or SettingCardState.Applied or SettingCardState.Undone ? SettingText.Applies(_entry) : string.Empty;

    public bool HasApplies => Applies.Length > 0;

    /// <summary>값을 낮추면 지워지는 기록의 알림: 바꾸기 전에는 경고, 바꾼 뒤에는 「되돌리기」가 기록까지 되돌리지는 않는다는 말.</summary>
    public string Warning
    {
        get
        {
            var lowers = SettingText.LowerWarning(_entry, _old, _new);
            return State switch
            {
                SettingCardState.Confirm => lowers,
                SettingCardState.Applied when lowers.Length > 0 => SettingText.Get("Ai.setting.card.recordsStayDeleted"),
                SettingCardState.Applied when SettingText.LowerWarning(_entry, _new, _old) is { Length: > 0 } back => SettingText.Get("Ai.setting.card.undoLowers") + " " + back,
                SettingCardState.Undone when lowers.Length > 0 => SettingText.Get("Ai.setting.card.recordsNotRestored"),
                _ => string.Empty,
            };
        }
    }

    public bool HasWarning => Warning.Length > 0;

    /// <summary>단추를 누른 뒤의 알림(바꾸지 못한 까닭 등). 없으면 빈 글.</summary>
    public string Status => _status is not { } status ? string.Empty
        : status.Detail is { } detail ? SettingText.Get(status.Key) + " (" + detail + ")"
        : SettingText.Get(status.Key);

    public bool HasStatus => Status.Length > 0;

    public bool CanDecide => State == SettingCardState.Confirm;

    public bool CanUndo => State == SettingCardState.Applied;

    public bool HasButtons => CanDecide || CanUndo;

    // 단추 글은 문구 표(literals-en.json)에 맡기지 않는다: 그 표의 「바꾸기」는 찾아 바꾸기(Replace)다.
    public string ApplyLabel => SettingText.Get("Ai.setting.card.apply");

    public string CancelLabel => SettingText.Get("Ai.setting.card.cancel");

    public string UndoLabel => SettingText.Get("Ai.setting.card.undo");

    /// <summary>문제 보고서에 남기는 한 줄: 결과와 항목만. 값은 넣지 않는다.</summary>
    public string ReportLine => Title + " · " + Item;

    /// <summary>새 값으로 바꾼다. 바꿨으면 null. 바꾸지 못하면 까닭을 카드에 보이고 「바꾸기」를 남긴다(다시 누를 수 있게).</summary>
    internal async Task<SettingRefusal?> ChangeAsync()
    {
        Show(SettingCardState.Working);
        var refusal = await _writer.WriteAsync(_entry, _old, _new, undo: false).ConfigureAwait(true);
        if (refusal is null)
        {
            Show(SettingCardState.Applied);
            return null;
        }

        if (refusal.Moved)
        {
            var current = _writer.Current(_entry);
            if (Equals(current, _new))
            {
                Show(SettingCardState.Dismissed, ("Ai.setting.card.already", null));
                return refusal;
            }

            _old = current; // 사람이 본 값과 다르다: 지금 값(과 그에 맞는 경고)을 보이고 다시 묻는다
        }

        Show(SettingCardState.Confirm, (refusal.ReasonKey, refusal.Detail));
        return refusal;
    }

    [RelayCommand(CanExecute = nameof(CanDecide))]
    private async Task ApplyAsync() => await ChangeAsync().ConfigureAwait(true);

    [RelayCommand(CanExecute = nameof(CanDecide))]
    private void Cancel() => Show(SettingCardState.Dismissed);

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private async Task UndoAsync()
    {
        Show(SettingCardState.Working);
        var refusal = await _writer.WriteAsync(_entry, _new, _old, undo: true).ConfigureAwait(true);
        if (refusal is null)
        {
            Show(SettingCardState.Undone);
            return;
        }

        Show(SettingCardState.Applied, (refusal.ReasonKey, refusal.Detail));
    }

    /// <summary>화면 언어가 바뀌었다: 글을 모두 다시 읽게 한다(글은 상태와 화면 언어에서만 나온다).</summary>
    internal void RereadTexts() => OnPropertyChanged(string.Empty);

    private void Show(SettingCardState state, (string Key, string? Detail)? status = null)
    {
        State = state;
        _status = status;
        RereadTexts();
        ApplyCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
    }
}
