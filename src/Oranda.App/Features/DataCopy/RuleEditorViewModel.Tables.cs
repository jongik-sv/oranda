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
    /// <summary>스키마 브라우저 「데이터 복사에 추가」 또는 창의 표 추가. 이미 있는 표면 그 규칙을 선택만 한다.</summary>
    public Task<TableRuleViewModel> AddTableAsync(DbObjectRef table, ISession? sourceSession, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(table);
        return AddTableAsync(new CopyTableName(table.Owner, table.Name), sourceSession, ct);
    }

    /// <summary>
    /// 원본에서 풀린 계정·표(<see cref="CopyTableInput.ResolveAsync"/>)를 규칙으로 더한다. 같은 원본 계정·표의 규칙이 있으면(규칙 키가 같으면) 그 규칙을 선택만 한다.
    /// 대상 계정은 결정 B-1: 원본 계정이 기본 원본 계정이면 기본 대상 계정, 아니면 원본 계정 이름 그대로.
    /// </summary>
    public async Task<TableRuleViewModel> AddTableAsync(CopyTableName table, ISession? sourceSession, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (Rules.FirstOrDefault(r => CopyOwners.SameOwner(EffectiveSource(r), table.Owner)
                                      && string.Equals(r.Table, table.Table, StringComparison.Ordinal)) is { } existing)
        {
            SelectedRule = existing;
            return existing;
        }

        if (string.IsNullOrWhiteSpace(SourceOwner))
        {
            SetDictionaryOwner(() => SourceOwner = table.Owner); // 사전에서 풀린 이름: 정리하지 않는다
        }

        // 대상 소유자는 대상 접속의 사용자(스키마)로 시작한다. 대상을 아직 고르지 않았으면(스키마 브라우저에서 새 작업으로 추가) 원본 표 소유자로
        // 임시로 채워 두고, 나중에 대상을 고르면 그 사용자로 바꾼다(그 사이 사용자가 고친 값은 그대로 둔다).
        if (string.IsNullOrWhiteSpace(TargetOwner))
        {
            if (Target is { Profile.User: { Length: > 0 } user })
            {
                TargetOwner = user.ToUpperInvariant();
            }
            else
            {
                SetDictionaryOwner(() => TargetOwner = table.Owner);
                _provisionalTargetOwner = table.Owner;
            }
        }

        // 기본 원본 계정의 표면 원본·대상 모두 기본을 따른다. 다른 계정의 표는 원본은 그대로, 대상은 원본 계정 이름(기본 대상)을 따른다.
        var followsSource = CopyOwners.SameOwner(table.Owner, SourceOwner);
        var target = DefaultTargetFor(followsSource, table.Owner);
        var rule = new TableRuleViewModel(new TableRule(table.Table, RuleKind.All, TargetAction.DeleteAllInsert) { WrittenAs = table.WrittenAs }, table.Owner, target)
        {
            SessionUser = TargetSessionUser,
            FollowsDefaultSource = followsSource,
            FollowsDefaultTarget = true,
            DefaultTarget = target,
        };
        Rules.Add(rule);
        SelectedRule = rule;
        await LoadColumnsAsync(rule, new DbObjectRef(table.Owner, table.Table, "TABLE"), sourceSession, ct).ConfigureAwait(true);

        // 전체 기본값으로 채운다(규칙·대상 처리·없으면 만들기). 자동 규칙은 기간이 정해진 작업에 업무 날짜 열이 있는 테이블이면 기간, 아니면 모든 행.
        ApplyDefaultsTo(rule);
        return rule;
    }

    /// <summary>원본 세션이 열려 있으면 표 열 정보와 부모 표 정보를 읽어 규칙에 넣는다. 못 읽으면 알림만 남기고 규칙은 유지한다.</summary>
    public async Task LoadColumnsAsync(TableRuleViewModel rule, DbObjectRef table, ISession? sourceSession, CancellationToken ct)
    {
        if (sourceSession is null)
        {
            return;
        }

        if (_services.Metadata is not { } metadata)
        {
            Notice = DataCopyText.MetadataMissing;
            return;
        }

        try
        {
            var info = await metadata.GetTableAsync(sourceSession, table, ct).ConfigureAwait(true);
            // 부모 표는 계정.표로 담는다(다른 계정의 같은 이름 표가 섞이지 않게).
            var parents = new Dictionary<string, TableInfo>(StringComparer.Ordinal);
            foreach (var fk in info.Constraints.Where(c => c.Kind == ConstraintKind.ForeignKey && c.ReferencedTable is not null))
            {
                var parentRef = fk.ReferencedTable!;
                var key = parentRef.Owner + "." + parentRef.Name;
                if (!parents.ContainsKey(key))
                {
                    parents[key] = await metadata.GetTableAsync(sourceSession, parentRef, ct).ConfigureAwait(true);
                }
            }

            rule.SetSource(info, parents);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Notice = $"테이블 {table.Name} 의 열 정보를 읽지 못했습니다: {e.Message}";
        }
    }

    /// <summary>규칙을 지운다. 그 규칙에 이은 시퀀스 연결도 함께 지운다(저장할 때, <see cref="BuildJob"/>).</summary>
    public void RemoveRule(TableRuleViewModel rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        RemoveRules([rule]);
    }

    /// <summary>
    /// 규칙 여럿을 한 번에 지운다(<see cref="RemoveRule"/> 과 같은 처리: 저장할 때 시퀀스 연결도 함께 지우고, 저장 안 한 변경은 <see cref="BuildJob"/> 으로 가려진다).
    /// 선택한 규칙이 지워지면 지운 것 중 가장 위 행 자리의 다음 규칙(없으면 마지막 규칙)을 고른다. 목록에 없는 규칙은 건너뛴다.
    /// </summary>
    /// <returns>지운 규칙 수.</returns>
    public int RemoveRules(IEnumerable<TableRuleViewModel> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var picked = rules.Distinct().Select(r => (Rule: r, Index: Rules.IndexOf(r))).Where(p => p.Index >= 0).ToList();
        if (picked.Count == 0)
        {
            return 0;
        }

        var firstIndex = picked.Min(p => p.Index);
        var selectedGone = picked.Any(p => ReferenceEquals(p.Rule, SelectedRule));
        foreach (var (rule, _) in picked)
        {
            if (Rules.Remove(rule) && rule.Origin is { } origin)
            {
                _removedOrigins.Add(origin);
            }
        }

        if (selectedGone)
        {
            SelectedRule = Rules.Count == 0 ? null : Rules[Math.Min(firstIndex, Rules.Count - 1)];
        }

        return picked.Count;
    }
}
