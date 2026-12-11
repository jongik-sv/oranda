using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.Core.Ai.Wiki;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>방식 고르기 창 ① 줄의 스킬 하나. Codex 스킬은 보이되 고를 수 없다(설계 §7, 2단계).</summary>
public sealed record WikiSkillChoice(WikiSkill Skill)
{
    public string Name => "/" + Skill.Name;

    public string Description => Skill.Description;

    public bool HasDescription => Skill.Description.Length > 0;

    public bool IsSelectable => Skill.Agent == WikiAgentKind.ClaudeCode;

    /// <summary>고를 수 없는 까닭(Codex). 고를 수 있으면 빈 글.</summary>
    public string Note => IsSelectable ? string.Empty : WikiText.L(WikiText.CodexLater);
}

/// <summary>
/// 방식 고르기 창 모델(사용자 결정 2026-12-11: 붙일 때마다 방식을 묻는다). 두 줄 중 하나를 고른다:
/// ① 스킬(살핀 순서 그대로, SQL 쪽 스킬이 앞; Codex 스킬은 보이되 고를 수 없다) · ② index.md(찾은 index.md, 맨 위의 것이 앞).
/// 쓸 수 없는 줄은 꺼지고 까닭(스킬 없음 · index.md 없음)을 보인다. 기본은 Claude Code 스킬이 있으면 ①, 없으면 ②.
/// </summary>
public sealed partial class WikiMethodDialogViewModel : ObservableObject
{
    public WikiMethodDialogViewModel(WikiMethodRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var scan = request.Scan;
        Folder = scan.Folder;
        Reason = request.Reason ?? string.Empty;
        SkillChoices = [.. scan.Skills.Select(s => new WikiSkillChoice(s))];
        IndexChoices = [.. scan.IndexFiles];
        CanUseSkill = SkillChoices.Any(c => c.IsSelectable);
        CanUseIndex = IndexChoices.Count > 0;

        _selectedSkill = SkillChoices.FirstOrDefault(c => c.IsSelectable && string.Equals(c.Skill.Name, request.SkillName, StringComparison.Ordinal))
            ?? SkillChoices.FirstOrDefault(c => c.IsSelectable);
        _selectedIndex = (request.Mode == WikiMode.Index ? scan.FindIndex(request.IndexPath) : null) ?? IndexChoices.FirstOrDefault();
        _mode = request.Mode switch
        {
            WikiMode.Skill when CanUseSkill => WikiMode.Skill,
            WikiMode.Index when CanUseIndex => WikiMode.Index,
            _ => CanUseSkill ? WikiMode.Skill : WikiMode.Index,
        };
    }

    public string Folder { get; }

    /// <summary>다시 고르는 까닭(없으면 빈 글).</summary>
    public string Reason { get; }

    public bool HasReason => Reason.Length > 0;

    /// <summary>① 줄의 스킬 목록(Codex 스킬도 보인다).</summary>
    public ObservableCollection<WikiSkillChoice> SkillChoices { get; }

    /// <summary>② 줄의 index.md 목록(위키 폴더 기준 상대 경로).</summary>
    public ObservableCollection<string> IndexChoices { get; }

    /// <summary>고를 수 있는(Claude Code) 스킬이 있다.</summary>
    public bool CanUseSkill { get; }

    /// <summary>index.md 가 하나라도 있다.</summary>
    public bool CanUseIndex { get; }

    /// <summary>① 줄 아래 한 줄: 켤 도구, 쓸 수 없으면 까닭(Codex 스킬만 있으면 「Codex 는 다음 단계」).</summary>
    public string SkillNote => WikiText.L(CanUseSkill ? WikiText.SkillToolsNote : SkillChoices.Count > 0 ? WikiText.CodexLater : WikiText.NoSkill);

    /// <summary>② 줄 아래 한 줄: 켤 도구, 쓸 수 없으면 까닭.</summary>
    public string IndexNote => WikiText.L(CanUseIndex ? WikiText.IndexToolsNote : WikiText.NoIndex);

    /// <summary>스킬 목록이 비지 않았다(Codex 스킬만 있어도 보인다).</summary>
    public bool HasSkillChoices => SkillChoices.Count > 0;

    public bool HasIndexChoices => IndexChoices.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSkillSelected), nameof(IsIndexSelected))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    private WikiMode _mode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedSkillDescription), nameof(HasSelectedSkillDescription))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    private WikiSkillChoice? _selectedSkill;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    private string? _selectedIndex;

    /// <summary>① 단추. 다른 단추를 누르면 그룹이 false 를 넣는데, 그것은 무시한다(방식은 켜진 쪽이 정한다).</summary>
    public bool IsSkillSelected
    {
        get => Mode == WikiMode.Skill;
        set
        {
            if (value && CanUseSkill)
            {
                Mode = WikiMode.Skill;
            }
        }
    }

    /// <summary>② 단추.</summary>
    public bool IsIndexSelected
    {
        get => Mode == WikiMode.Index;
        set
        {
            if (value && CanUseIndex)
            {
                Mode = WikiMode.Index;
            }
        }
    }

    public string SelectedSkillDescription => SelectedSkill?.Description ?? string.Empty;

    public bool HasSelectedSkillDescription => SelectedSkillDescription.Length > 0;

    /// <summary>창이 닫을 때 쓰는 결과(고른 방식, 취소면 null).</summary>
    public event EventHandler<WikiMethodChoice?>? CloseRequested;

    /// <summary>지금 고른 것. 고를 수 없는 상태(Codex 스킬·빈 줄)면 null.</summary>
    public WikiMethodChoice? Choice => Mode switch
    {
        WikiMode.Skill when CanUseSkill && SelectedSkill is { IsSelectable: true } skill => new WikiMethodChoice(WikiMode.Skill, skill.Skill, null),
        WikiMode.Index when CanUseIndex && SelectedIndex is { } index && IndexChoices.Contains(index) => new WikiMethodChoice(WikiMode.Index, null, index),
        _ => null,
    };

    private bool CanNext() => Choice is not null;

    [RelayCommand(CanExecute = nameof(CanNext))]
    private void Next() => CloseRequested?.Invoke(this, Choice);

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, null);
}

/// <summary>위키 확인 창 모델: 폴더 · 방식 · 켤 도구 · (다시 묻는 까닭) · 외부 전송 안내.</summary>
public sealed partial class WikiConsentViewModel(WikiConsentRequest request)
{
    public WikiConsentRequest Request { get; } = request ?? throw new ArgumentNullException(nameof(request));

    public string Folder => Request.Folder;

    public string ModeText => WikiText.Mode(Request.Mode, Request.SkillName, Request.IndexPath);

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
