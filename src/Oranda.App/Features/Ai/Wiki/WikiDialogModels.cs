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
        _entries = request.Entries ?? [];
        _editingId = request.EditingId;

        _selectedSkill = SkillChoices.FirstOrDefault(c => c.IsSelectable && string.Equals(c.Skill.Name, request.SkillName, StringComparison.Ordinal))
            ?? SkillChoices.FirstOrDefault(c => c.IsSelectable);
        _selectedIndex = (request.Mode == WikiMode.Index ? scan.FindIndex(request.IndexPath) : null) ?? IndexChoices.FirstOrDefault();
        _mode = request.Mode switch
        {
            WikiMode.Skill when CanUseSkill => WikiMode.Skill,
            WikiMode.Index when CanUseIndex => WikiMode.Index,
            _ => CanUseSkill ? WikiMode.Skill : WikiMode.Index,
        };

        // 고치는 위키의 이름은 그대로 둔다(방식을 바꿔도 따라 바뀌지 않는다). 새로 붙이면 기본 이름이 고른 줄을 따른다.
        _nameEdited = request.Name is not null;
        _name = request.Name ?? SuggestedName;
    }

    private readonly IReadOnlyList<AiWikiEntry> _entries;
    private readonly Guid? _editingId;
    private bool _nameEdited;
    private bool _followingName;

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

    /// <summary>지금 고른 것(이름 포함). 고를 수 없는 상태(Codex 스킬·빈 줄)이거나 이름이 비었거나 겹치면 null.</summary>
    public WikiMethodChoice? Choice => Selection is { } selection && !HasNameError ? selection with { Name = WikiNames.Clean(Name) } : null;

    /// <summary>고른 방식(이름 없이). 고를 수 없는 상태면 null.</summary>
    private WikiMethodChoice? Selection => Mode switch
    {
        WikiMode.Skill when CanUseSkill && SelectedSkill is { IsSelectable: true } skill => new WikiMethodChoice(WikiMode.Skill, skill.Skill, null),
        WikiMode.Index when CanUseIndex && SelectedIndex is { } index && IndexChoices.Contains(index) => new WikiMethodChoice(WikiMode.Index, null, index),
        _ => null,
    };

    /// <summary>
    /// 새로 붙일 때 고른 줄과 같은 위키(같은 폴더·방식·스킬·index 파일)가 이미 있으면 그 항목(붙이면 그 항목을 고친다). 고치는 중이거나 없으면 null.
    /// </summary>
    private AiWikiEntry? Matching => _editingId is null && Selection is { } selection
        ? _entries.FirstOrDefault(e => WikiNames.SameMethod(e, Folder, selection.Mode, selection.Skill?.Name, selection.Skill?.Agent ?? WikiAgentKind.ClaudeCode, selection.IndexPath))
        : null;

    /// <summary>이름 겹침 검사에서 뺄 위키: 고치는 위키, 새로 붙일 때는 고칠 같은 위키.</summary>
    private Guid? OwnId => _editingId ?? Matching?.Id;

    /// <summary>
    /// 고른 줄의 기본 이름: 같은 위키가 이미 있으면 그 이름, 아니면 「폴더 · 스킬」·「폴더 · m47 index」(<see cref="WikiNames.Default"/>, 겹치면 뒤에 번호).
    /// </summary>
    public string SuggestedName
    {
        get
        {
            if (Matching is { } match)
            {
                return match.Name;
            }

            var selection = Selection;
            var name = WikiNames.Default(Folder, Mode, selection?.Skill?.Name, selection?.IndexPath);
            return WikiNames.Unique(name, _entries, _editingId);
        }
    }

    /// <summary>「이름」 칸. 사용자가 고치기 전까지는 고른 줄의 기본 이름(<see cref="SuggestedName"/>)을 따른다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameError), nameof(HasNameError))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    private string _name;

    /// <summary>이름이 쓸 수 없는 까닭(비었음·너무 김·겹침). 쓸 수 있으면 빈 글.</summary>
    public string NameError => WikiNameRules.Error(Name, _entries, OwnId);

    public bool HasNameError => NameError.Length > 0;

    partial void OnNameChanged(string value)
    {
        if (!_followingName)
        {
            _nameEdited = true;
        }
    }

    partial void OnModeChanged(WikiMode value) => FollowSelection();

    partial void OnSelectedSkillChanged(WikiSkillChoice? value) => FollowSelection();

    partial void OnSelectedIndexChanged(string? value) => FollowSelection();

    // 고른 줄이 바뀌었다: 고치지 않은 이름은 새 기본 이름으로, 겹침 검사(뺄 위키가 바뀔 수 있다)는 다시.
    private void FollowSelection()
    {
        if (!_nameEdited)
        {
            _followingName = true;
            try
            {
                Name = SuggestedName;
            }
            finally
            {
                _followingName = false;
            }
        }

        OnPropertyChanged(nameof(NameError));
        OnPropertyChanged(nameof(HasNameError));
        NextCommand.NotifyCanExecuteChanged();
    }

    private bool CanNext() => Choice is not null;

    [RelayCommand(CanExecute = nameof(CanNext))]
    private void Next() => CloseRequested?.Invoke(this, Choice);

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, null);
}

/// <summary>위키 이름 검사(설계 결정 16): 앞뒤 공백을 자르고, 비지 않고, <see cref="WikiNames.MaxLength"/> 자 이하, 다른 위키와 대소문자 없이 겹치지 않는다.</summary>
public static class WikiNameRules
{
    /// <summary>쓸 수 없는 까닭(화면 언어로). 쓸 수 있으면 빈 글. <paramref name="ownId"/> 는 겹침 검사에서 뺄 위키.</summary>
    public static string Error(string? name, IEnumerable<AiWikiEntry> entries, Guid? ownId, int? maxLength = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (WikiNames.Clean(name) is not { } clean)
        {
            return WikiText.L(WikiText.NameEmpty);
        }

        var max = maxLength ?? WikiNames.MaxLength;
        if (clean.Length > max)
        {
            return WikiText.F(WikiText.NameTooLong, max);
        }

        return WikiNames.IsTaken(clean, entries, ownId) ? WikiText.L(WikiText.NameTaken) : string.Empty;
    }
}

/// <summary>위키 이름 바꾸기 창 모델(칩 메뉴의 「이름 바꾸기…」). 검사는 방식 고르기 창의 「이름」 과 같다.</summary>
public sealed partial class WikiNameDialogViewModel : ObservableObject
{
    private readonly WikiRenameRequest _request;

    public WikiNameDialogViewModel(WikiRenameRequest request)
    {
        _request = request ?? throw new ArgumentNullException(nameof(request));
        _name = request.Name;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameError), nameof(HasNameError))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private string _name;

    /// <summary>이름이 쓸 수 없는 까닭. 쓸 수 있으면 빈 글.</summary>
    public string NameError => WikiNameRules.Error(Name, _request.Entries, _request.Id, _request.MaxLength);

    /// <summary>창 제목.</summary>
    public string Title => _request.Title ?? WikiText.L(WikiText.RenameTitle);

    /// <summary>이름 칸의 길이 제한.</summary>
    public int MaxLength => _request.MaxLength ?? 60;

    public bool HasNameError => NameError.Length > 0;

    /// <summary>창이 닫을 때 쓰는 결과(새 이름, 취소면 null).</summary>
    public event EventHandler<string?>? CloseRequested;

    private bool CanConfirm() => !HasNameError;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => CloseRequested?.Invoke(this, WikiNames.Clean(Name));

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

/// <summary>위키 시간 제한 창의 미리 정한 값 단추 하나(「10분」).</summary>
/// <param name="Minutes">분.</param>
/// <param name="Label">단추 글.</param>
/// <param name="Pick">누르면 입력 칸에 이 값을 넣는다.</param>
public sealed record WikiTimeoutPreset(int Minutes, string Label, IRelayCommand Pick);

/// <summary>
/// 위키 시간 제한 창 모델(칩 메뉴의 「시간 제한: N분…」, 사용자 제보 2026-12-11: 「180초 어디에 설정된거야?」).
/// 3·5·10·20·30분 단추는 입력 칸에 값을 넣고, 입력 칸은 분(1~30, 정수)이다. 확인하면 초로 돌려준다.
/// 지금 값이 분으로 나누어떨어지지 않으면(설정 파일에서 고친 90초 등) 올려 1~30분 안으로 보인다.
/// </summary>
public sealed partial class WikiTimeoutDialogViewModel : ObservableObject
{
    /// <summary>미리 정한 값(분).</summary>
    public static readonly IReadOnlyList<int> PresetMinutes = [3, 5, 10, 20, 30];

    /// <summary>입력 칸의 하한(분).</summary>
    public const int MinMinutes = 1;

    /// <summary>입력 칸의 상한(분) = 설정 상한 1800초.</summary>
    public const int MaxMinutes = AiWikiSettings.MaxTimeoutSeconds / 60;

    public WikiTimeoutDialogViewModel(int currentSeconds)
    {
        CurrentSeconds = currentSeconds;
        _minutes = Math.Clamp((currentSeconds + 59) / 60, MinMinutes, MaxMinutes);
        Presets = [.. PresetMinutes.Select(m => new WikiTimeoutPreset(m, WikiText.Timeout(m * 60), new RelayCommand(() => Minutes = m)))];
    }

    /// <summary>창을 열 때의 제한(초).</summary>
    public int CurrentSeconds { get; }

    /// <summary>미리 정한 값 단추들.</summary>
    public IReadOnlyList<WikiTimeoutPreset> Presets { get; }

    /// <summary>창 위의 안내 한 줄.</summary>
    public string Hint { get; } = WikiText.L(WikiText.TimeoutHint);

    /// <summary>입력 칸의 분. 비우면 null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Seconds), nameof(Error), nameof(HasError))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private decimal? _minutes;

    /// <summary>입력한 값(초). 정수가 아니거나 1~30분 밖이면 null.</summary>
    public int? Seconds => Minutes is { } m && m == decimal.Truncate(m) && m >= MinMinutes && m <= MaxMinutes ? (int)m * 60 : null;

    /// <summary>입력이 쓸 수 없는 까닭. 쓸 수 있으면 빈 글.</summary>
    public string Error => Seconds is null ? WikiText.L(WikiText.TimeoutRange) : string.Empty;

    public bool HasError => Error.Length > 0;

    /// <summary>창이 닫을 때 쓰는 결과(초, 취소면 null).</summary>
    public event EventHandler<int?>? CloseRequested;

    private bool CanConfirm() => Seconds is not null;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => CloseRequested?.Invoke(this, Seconds);

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, null);
}
