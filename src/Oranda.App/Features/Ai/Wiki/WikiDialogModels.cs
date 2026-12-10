using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.Core.Ai.Wiki;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>스킬 고르기 창의 한 줄. Codex 스킬은 보이되 고를 수 없다(설계 §7, 2단계).</summary>
public sealed record WikiSkillChoice(WikiSkill Skill)
{
    public string Name => "/" + Skill.Name;

    public string Description => Skill.Description;

    public bool HasDescription => Skill.Description.Length > 0;

    public bool IsSelectable => Skill.Agent == WikiAgentKind.ClaudeCode;

    /// <summary>고를 수 없는 까닭(Codex). 고를 수 있으면 빈 글.</summary>
    public string Note => IsSelectable ? string.Empty : WikiText.L(WikiText.CodexLater);
}

/// <summary>스킬 고르기 창 모델. 살핀 순서(SQL 쪽 스킬이 앞)를 그대로 보이고, 고를 수 있는 첫 줄을 미리 고른다.</summary>
public sealed partial class WikiSkillDialogViewModel : ObservableObject
{
    public WikiSkillDialogViewModel(WikiFolderScan scan)
    {
        ArgumentNullException.ThrowIfNull(scan);
        Folder = scan.Folder;
        Choices = [.. scan.Skills.Select(s => new WikiSkillChoice(s))];
        _selected = Choices.FirstOrDefault(c => c.IsSelectable);
    }

    public string Folder { get; }

    public ObservableCollection<WikiSkillChoice> Choices { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ChooseCommand))]
    private WikiSkillChoice? _selected;

    /// <summary>창이 닫을 때 쓰는 결과(고른 스킬, 취소면 null).</summary>
    public event EventHandler<WikiSkill?>? CloseRequested;

    private bool CanChoose() => Selected is { IsSelectable: true };

    [RelayCommand(CanExecute = nameof(CanChoose))]
    private void Choose() => CloseRequested?.Invoke(this, Selected?.Skill);

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, null);
}

/// <summary>위키 확인 창 모델: 폴더 · 방식 · 켤 도구 · (다시 묻는 까닭) · 외부 전송 안내.</summary>
public sealed partial class WikiConsentViewModel(WikiConsentRequest request)
{
    public WikiConsentRequest Request { get; } = request ?? throw new ArgumentNullException(nameof(request));

    public string Folder => Request.Folder;

    public string ModeText => WikiText.Mode(Request.Mode, Request.SkillName);

    public string ToolsText => string.Join(" · ", Request.Tools);

    public string Reason => Request.Reason ?? string.Empty;

    public bool HasReason => !string.IsNullOrEmpty(Request.Reason);

    /// <summary>창이 닫을 때 쓰는 결과(true = 붙이기).</summary>
    public event EventHandler<bool>? CloseRequested;

    [RelayCommand]
    private void Confirm() => CloseRequested?.Invoke(this, true);

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, false);
}
