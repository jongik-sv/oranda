using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.ViewModels;
using Oranda.Core.Connection;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Transfer.Copy;

namespace Oranda.App.Features.DataCopy;

public sealed partial class RuleEditorViewModel
{
    // 대상을 고르기 전에 표를 추가해 원본 표 소유자로 임시로 채운 대상 소유자. 대상을 고르면 그 사용자로 바꾼다.
    private string? _provisionalTargetOwner;

    partial void OnTargetChanged(ConnectionOption? value)
    {
        if (_provisionalTargetOwner is { } provisional && value is { Profile.User: { Length: > 0 } user })
        {
            if (string.Equals(TargetOwner, provisional, StringComparison.Ordinal))
            {
                TargetOwner = user.ToUpperInvariant();
            }

            _provisionalTargetOwner = null;
        }

        foreach (var rule in Rules)
        {
            rule.SessionUser = TargetSessionUser;
            rule.CreateBlocked = false; // 다른 대상이면 점검에서 알게 된 「이미 있음·만들 수 없음」은 더 맞지 않는다
            rule.TargetExists = false;
        }

        OnPropertyChanged(nameof(TargetSessionUser));
    }

    /// <summary>
    /// 작업의 기본 대상 계정. 표 이름만 적어 더한 표(기본 원본 계정의 표)의 대상 계정 기본값이다.
    /// 바꾸면 옛 기본과 같던 규칙만 따라 바뀐다(<see cref="RebaseRules"/>).
    /// </summary>
    [ObservableProperty]
    private string _targetOwner = string.Empty;

    // 작업을 올리는 동안에는 기본 계정이 바뀌어도 규칙을 따라 바꾸지 않는다(규칙은 저장된 계정 그대로).
    private bool _loading;

    // 사전에서 풀린 계정 이름을 기본 계정 칸에 넣는 중(정리하지 않는다).
    private bool _dictionaryName;

    private void SetDictionaryOwner(Action set)
    {
        _dictionaryName = true;
        try
        {
            set();
        }
        finally
        {
            _dictionaryName = false;
        }
    }

    // 사용자가 적은 기본 계정은 사전 이름으로 정리한다(앞뒤 공백·대문자, 큰따옴표로 감싼 이름만 그대로). 저장된 작업·사전에서 풀린 이름은 그대로 둔다.
    partial void OnSourceOwnerChanged(string value)
    {
        if (!_loading && !_dictionaryName && CopyOwners.NormalizeOwner(value) is var normalized && !string.Equals(normalized, value, StringComparison.Ordinal))
        {
            SetDictionaryOwner(() => SourceOwner = normalized); // 정리한 값은 다시 정리하지 않는다("qa" → qa → QA 가 되지 않게)
            return;
        }

        RebaseRules();
    }

    partial void OnTargetOwnerChanged(string value)
    {
        if (!_loading && !_dictionaryName && CopyOwners.NormalizeOwner(value) is var normalized && !string.Equals(normalized, value, StringComparison.Ordinal))
        {
            SetDictionaryOwner(() => TargetOwner = normalized);
            return;
        }

        RebaseRules();
    }

    /// <summary>
    /// 기본 계정을 바꿀 때 규칙 계정을 맞추는 단 한 곳. 규칙마다 「기본을 따름」 표시(<see cref="TableRuleViewModel.FollowsDefaultSource"/>·
    /// <see cref="TableRuleViewModel.FollowsDefaultTarget"/>)를 보고 따르는 규칙만 바꾼다. 옛 값과 같은지로 고르지 않으므로
    /// 기본 계정을 A→B→A 로 바꾸면 처음과 같아진다(원래 B 에 쓰던 규칙이 A 로 끌려가지 않는다).
    /// 다른 계정 규칙(시노님으로 더한 APP2.ORDERS 등)·사용자가 대상 계정을 고른 규칙은 그대로다.
    /// </summary>
    private void RebaseRules()
    {
        if (_loading)
        {
            return;
        }

        foreach (var rule in Rules)
        {
            var source = rule.FollowsDefaultSource ? SourceOwner : rule.SourceOwner;
            rule.Rebase(source, DefaultTargetFor(rule.FollowsDefaultSource, source));
        }
    }

    /// <summary>기본 대상 계정 칸이 비었으면 기본 원본 계정(저장할 때와 같다).</summary>
    private string EffectiveDefaultTarget => string.IsNullOrWhiteSpace(TargetOwner) ? SourceOwner : TargetOwner;

    // 규칙의 기본 대상(결정 B-1): 원본이 기본 원본 계정을 따르면 작업 기본 대상 계정, 아니면 원본 계정 이름 그대로.
    private string DefaultTargetFor(bool followsSource, string source) => followsSource ? EffectiveDefaultTarget : source;

    /// <summary>규칙의 기본 대상 계정(대상 칸이 비면 쓰는 계정, 「기본 대상」 고르기).</summary>
    public string DefaultTargetFor(TableRuleViewModel rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return DefaultTargetFor(rule.FollowsDefaultSource, rule.SourceOwner);
    }

    /// <summary>
    /// 상세 칸 「대상 계정」 콤보에서 사용자가 고르거나 적은 값. 적은 이름은 사전 이름으로 정리한다(<see cref="CopyOwners.NormalizeOwner"/>).
    /// 목록의 「기본 대상」 항목(<see cref="TargetOwnerOption.IsDefault"/>)을 고르거나 칸을 비우면 다시 기본을 따르고, 그 밖에는 따름을 푼다.
    /// </summary>
    public static void ChooseTargetOwner(TableRuleViewModel rule, string? text, TargetOwnerOption? chosen = null)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (chosen is { } option && string.Equals(option.Owner, text?.Trim(), StringComparison.Ordinal))
        {
            rule.SetFollowedTarget(option.Owner, option.IsDefault);
            return;
        }

        var owner = CopyOwners.NormalizeOwner(text);
        if (string.Equals(owner, rule.TargetOwner, StringComparison.Ordinal))
        {
            return;
        }

        rule.TargetOwner = owner;
    }

    /// <summary>대상 접속 계정(대문자). 대상을 고르지 않았으면 빈 글자.</summary>
    public string TargetSessionUser => Target?.Profile.User is { Length: > 0 } user ? user.ToUpperInvariant() : string.Empty;

    /// <summary>
    /// 상세 칸 「대상 계정」 콤보의 고를 거리: 원본과 같음, 기본 대상, 접속 계정(같은 계정은 한 줄로 합친다). 다른 계정은 직접 적는다.
    /// </summary>
    public IReadOnlyList<TargetOwnerOption> TargetOwnerOptions(TableRuleViewModel rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var options = new List<(string Owner, List<string> Hints)>();
        void Add(string owner, string hint)
        {
            if (string.IsNullOrWhiteSpace(owner))
            {
                return;
            }

            if (options.FirstOrDefault(o => CopyOwners.SameOwner(o.Owner, owner)) is { Owner: not null } found)
            {
                found.Hints.Add(hint);
                return;
            }

            options.Add((owner, [hint]));
        }

        Add(rule.SourceOwner, "원본과 같음");
        Add(EffectiveDefaultTarget, "기본 대상");
        Add(TargetSessionUser, "접속 계정");
        var ruleDefault = DefaultTargetFor(rule);
        return [.. options.Select(o => new TargetOwnerOption(o.Owner, string.Join(" · ", o.Hints.Select(DataCopyText.L)))
        {
            IsDefault = string.Equals(o.Owner, ruleDefault, StringComparison.Ordinal),
        })];
    }

    /// <summary>규칙의 원본 계정(비었으면 기본 원본 계정).</summary>
    public string EffectiveSource(TableRuleViewModel rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return rule.SourceOwner.Length > 0 ? rule.SourceOwner : SourceOwner;
    }
}
