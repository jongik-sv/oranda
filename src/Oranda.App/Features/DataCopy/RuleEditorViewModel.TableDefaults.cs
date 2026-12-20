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
    // ---- 전체 기본값(규칙·대상 처리·없으면 만들기): 테이블을 더할 때 채우고, 바꾸면 따로 바꾸지 않은 테이블에만 반영한다 ----

    /// <summary>전체 기본값 「규칙」 선택지(자동 = 기간이 있고 기간 열이 있는 테이블은 기간, 아니면 모든 행).</summary>
    public IReadOnlyList<ChoiceItem<DefaultKindChoice>> DefaultKindOptions { get; } =
    [
        new(DefaultKindChoice.Auto, "자동"),
        new(DefaultKindChoice.All, "모든 행"),
        new(DefaultKindChoice.Period, "기간"),
        new(DefaultKindChoice.Exclude, "제외"),
    ];

    /// <summary>전체 기본값 「대상 처리」 선택지(자동 = 규칙 종류별 기본값). 다시 만들기는 테이블마다 정한다.</summary>
    public IReadOnlyList<ChoiceItem<DefaultActionChoice>> DefaultActionOptions { get; } =
    [
        new(DefaultActionChoice.Auto, "자동"),
        new(DefaultActionChoice.DeleteAllInsert, "비우고 넣기"),
        new(DefaultActionChoice.DeleteRangeInsert, "같은 범위 지우고 넣기"),
        new(DefaultActionChoice.AppendOnly, "추가만"),
        new(DefaultActionChoice.MergeByPk, "PK 기준 MERGE"),
    ];

    [ObservableProperty]
    private DefaultKindChoice _defaultKind = DefaultKindChoice.Auto;

    [ObservableProperty]
    private DefaultActionChoice _defaultAction = DefaultActionChoice.Auto;

    /// <summary>전체 기본값 「대상에 테이블이 없으면 만들기」. 모든 환경에서 켠 채 시작한다. 이미 있는 테이블·만들 수 없는 테이블에는 켜지 않는다.</summary>
    [ObservableProperty]
    private bool _defaultCreateIfMissing = true;

    /// <summary>
    /// 전체 기본값 「외부 도구로 적재」(조정 결정 88). 테이블이 따로 고르지 않으면 따른다(규칙에 값을 넣지 않고 실행 때 정한다).
    /// 대상 DBMS 의 적재 도구(SQL*Loader·tbLoader)가 설정에 있어야 하고, 못 쓰는 테이블은 사전 점검이 기본 방식으로 바꾸고 알린다.
    /// </summary>
    [ObservableProperty]
    private bool _defaultExternalLoad;

    private bool _applyingTableDefaults;

    private static readonly TableDefaults InitialTableDefaults = new(null, null, true);

    // 불러온 작업에 전체 기본값이 없었다(옛 파일).
    private bool _legacyTableDefaults;

    partial void OnDefaultKindChanged(DefaultKindChoice value) => ApplyDefaultsToFollowers();

    partial void OnDefaultActionChanged(DefaultActionChoice value) => ApplyDefaultsToFollowers();

    partial void OnDefaultCreateIfMissingChanged(bool value) => ApplyDefaultsToFollowers();

    /// <summary>저장할 전체 기본값.</summary>
    public TableDefaults CurrentTableDefaults => new(
        DefaultKind switch
        {
            DefaultKindChoice.All => RuleKind.All,
            DefaultKindChoice.Period => RuleKind.Period,
            DefaultKindChoice.Exclude => RuleKind.Exclude,
            _ => null,
        },
        DefaultAction switch
        {
            DefaultActionChoice.DeleteAllInsert => TargetAction.DeleteAllInsert,
            DefaultActionChoice.DeleteRangeInsert => TargetAction.DeleteRangeInsert,
            DefaultActionChoice.AppendOnly => TargetAction.AppendOnly,
            DefaultActionChoice.MergeByPk => TargetAction.MergeByPk,
            _ => null,
        },
        DefaultCreateIfMissing)
    {
        Load = DefaultExternalLoad ? LoadMethod.ExternalTool : LoadMethod.Standard,
    };

    private void SetTableDefaults(TableDefaults defaults)
    {
        _applyingTableDefaults = true; // 불러오기: 규칙에 되돌려 적용하지 않는다(저장된 값 그대로)
        try
        {
            DefaultKind = defaults.Kind switch
            {
                RuleKind.All => DefaultKindChoice.All,
                RuleKind.Period => DefaultKindChoice.Period,
                RuleKind.Exclude => DefaultKindChoice.Exclude,
                _ => DefaultKindChoice.Auto,
            };
            DefaultAction = defaults.Action switch
            {
                TargetAction.DeleteAllInsert => DefaultActionChoice.DeleteAllInsert,
                TargetAction.DeleteRangeInsert => DefaultActionChoice.DeleteRangeInsert,
                TargetAction.AppendOnly => DefaultActionChoice.AppendOnly,
                TargetAction.MergeByPk => DefaultActionChoice.MergeByPk,
                _ => DefaultActionChoice.Auto,
            };
            DefaultCreateIfMissing = defaults.CreateIfMissing;
            DefaultExternalLoad = defaults.Load == LoadMethod.ExternalTool;
        }
        finally
        {
            _applyingTableDefaults = false;
        }
    }

    private void ApplyDefaultsToFollowers()
    {
        if (_applyingTableDefaults)
        {
            return;
        }

        foreach (var rule in Rules)
        {
            ApplyDefaultsTo(rule);
        }
    }

    /// <summary>이 테이블에 전체 기본값을 적용한다(따로 바꾼 항목은 건드리지 않는다).</summary>
    private void ApplyDefaultsTo(TableRuleViewModel rule)
    {
        var d = CurrentTableDefaults;
        var kind = d.Kind switch
        {
            null => PeriodChoice.Kind != PeriodKind.None && rule.PeriodColumnOptions.Count > 0 ? RuleKind.Period : RuleKind.All,
            RuleKind.Period => rule.PeriodColumnOptions.Count > 0 ? RuleKind.Period : RuleKind.All, // 기간 열이 없는 테이블은 모든 행
            var k => k,
        };
        rule.ApplyDefaults(kind, d.Action, d.CreateIfMissing);
    }

    /// <summary>「전체 값으로」: 이 테이블의 따로 바꾼 항목을 모두 풀고 전체 기본값으로 되돌린다.</summary>
    public void ResetRuleToDefaults(TableRuleViewModel rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        rule.ClearOverrides();
        ApplyDefaultsTo(rule);
    }

    /// <summary>
    /// 사전 점검 결과로 테이블마다 「대상에 이미 있음」·「만들 수 없음」을 적어 둔다. 이미 정한 값은 바꾸지 않고(점검 결과가 흔들리지 않게),
    /// 다음에 전체 값을 적용할 때부터 그 테이블의 「없으면 만들기」를 켜지 않는다.
    /// </summary>
    public void ApplyPrecheckHints(CopyJob job, PrecheckReport report)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(report);
        foreach (var rule in job.Tables.Where(t => t.Kind != RuleKind.Exclude))
        {
            var key = CopyOwners.Key(job, rule);
            var codes = report.Items.Where(i => string.Equals(i.Table, key, StringComparison.Ordinal)).Select(i => i.Code).ToHashSet(StringComparer.Ordinal);
            if (Rules.FirstOrDefault(r => ReferenceEquals(r.LastBuilt, rule)) is not { } vm)
            {
                continue;
            }

            vm.CreateBlocked = codes.Contains(CopyCheckCodes.CreateBlocked) || codes.Contains(CopyCheckCodes.CreateNoPrivilege);
            vm.TargetExists = !vm.CreateBlocked && !codes.Contains("TargetMissing") && !codes.Contains(CopyCheckCodes.CreateTable);
        }
    }
}
