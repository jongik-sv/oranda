using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Localization;
using Oranda.App.ViewModels;
using Oranda.Core.Execution;
using Oranda.Core.Transfer.Copy;

namespace Oranda.App.Features.DataCopy;

/// <summary>점검 항목 아래에 보이는 선택지 한 개(트리거 끄기 등).</summary>
public sealed partial class CheckChoiceViewModel(CheckChoice choice, string? table, bool isVisible, bool isChosen) : ViewModelBase
{
    [ObservableProperty]
    private bool _isChosen = isChosen;

    public CheckChoice Choice { get; } = choice;

    public string? Table { get; } = table;

    /// <summary>끌 권한이 없으면 선택지를 보이지 않는다(설계 7장: 알림만 남긴다).</summary>
    public bool IsVisible { get; } = isVisible;

    /// <summary>이 선택지가 달린 점검 항목.</summary>
    public CheckItemViewModel? Owner { get; internal set; }

    /// <summary>선택하면 작업(규칙)을 바꾸고 점검을 다시 하는 선택지인지. 나머지는 실행 결정만 바꾼다.</summary>
    public bool ChangesJob => Choice is CheckChoice.SkipColumn or CheckChoice.SwitchToMerge;

    public string Label => Choice switch
    {
        CheckChoice.DisableTriggers => "복사하는 동안 트리거를 끄고 끝나면 다시 켜기",
        CheckChoice.DisableForeignKeys => "복사하는 동안 이 FK 를 끄고 끝나면 다시 켜기",
        CheckChoice.SkipColumn => "이 열 건너뛰기",
        CheckChoice.ProceedSequenceGap => "시간이 걸려도 시퀀스를 보정하며 진행",
        _ => "대상 처리를 PK 기준 MERGE 로 바꾸기",
    };
}

/// <summary>
/// 시퀀스 연결 한 건: 표의 숫자 키 열과 시퀀스를 짝지은 규칙. 켜면 작업의 <see cref="CopyJob.Sequences"/> 에 들어가
/// 복사가 끝난 뒤 시퀀스 값을 원본의 최대값에 맞춘다. 후보(아직 연결 전)와 이미 작업에 있는 규칙을 같은 모양으로 보인다.
/// </summary>
public sealed partial class SequenceLinkViewModel(SequenceRule rule, bool isLinked) : ViewModelBase
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    private bool _isLinked = isLinked;

    public SequenceRule Rule { get; } = rule;

    public string Text => $"{Rule.Table}.{Rule.Column} ← {Rule.Sequence}";

    /// <summary>연결된 규칙은 「연결됨」, 후보는 빈 글자.</summary>
    public string StateText => IsLinked ? "연결됨" : string.Empty;
}

/// <summary>처리 대안 하나(콤보 상자 한 줄). 글은 처리 종류마다 고정이라 영어 화면은 문구 표가 바꾼다.</summary>
public sealed class FixOptionViewModel(CopyPrecheckFix fix)
{
    public CopyPrecheckFix Fix { get; } = fix;

    public string Title => DataCopyText.L(Fix.Title);

    /// <summary>실행 때 보낼 문장(「대상에 열 추가」). 없으면 빈 글자.</summary>
    public string PreviewText => Fix.Preview ?? string.Empty;

    public override string ToString() => Title;
}

/// <summary>
/// 그 자리에서 고칠 수 있는 점검 항목 한 줄(PC1, 결정 D-066): 체크(<see cref="IsSelected"/>)하고 「선택한 것 처리」를 누르면 고른 처리(<see cref="Chosen"/>)를 적용한다.
/// 대안이 둘 이상이면(대상에 없는 열: 그 열 빼고 복사 / 대상에 열 추가) 콤보 상자로 하나를 고른다.
/// </summary>
public sealed partial class FixRowViewModel : ViewModelBase
{
    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewText), nameof(HasPreview))]
    private FixOptionViewModel _chosen;

    public FixRowViewModel(CheckItemViewModel owner, IReadOnlyList<CopyPrecheckFix> fixes)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(fixes);
        if (fixes.Count == 0)
        {
            throw new ArgumentException("처리가 없다.", nameof(fixes));
        }

        Owner = owner;
        Options = [.. fixes.Select(f => new FixOptionViewModel(f))];
        _chosen = Options[0];
    }

    /// <summary>이 처리가 달린 점검 항목.</summary>
    public CheckItemViewModel Owner { get; }

    public IReadOnlyList<FixOptionViewModel> Options { get; }

    public bool HasAlternatives => Options.Count > 1;

    public bool HasSingle => Options.Count == 1;

    /// <summary>대안이 하나일 때 그 글(콤보 상자 대신 보인다).</summary>
    public string SingleTitle => Options[0].Title;

    /// <summary>줄 머리: 테이블(열) · 항목 이름.</summary>
    public string HeaderText
    {
        get
        {
            var where = Owner.Item.Column is { } column && Owner.TableText.Length > 0 ? Owner.TableText + "." + column : Owner.TableText;
            return where.Length > 0 ? where + " · " + DataCopyText.L(Owner.CodeText) : DataCopyText.L(Owner.CodeText);
        }
    }

    /// <summary>고른 처리의 실행 문장(없으면 빈 글자).</summary>
    public string PreviewText => Chosen.PreviewText;

    public bool HasPreview => PreviewText.Length > 0;
}

/// <summary>SQL 미리 보기 한 줄. 정책이 확인을 요구하는 문장은 「복사 실행」으로 미리 확인한 것으로 본다.</summary>
public sealed class PreviewRowViewModel(PreviewStatement statement)
{
    public PreviewStatement Statement { get; } = statement;

    public string Sql => Statement.Sql;

    public bool IsTarget => Statement.Side == PreviewSide.Target;

    public bool IsConfirm => Statement.Policy == PolicyDecisionKind.Confirm;

    public bool IsDenied => Statement.Policy == PolicyDecisionKind.Deny;

    public string SideText => IsTarget ? "대상" : "원본";
}
