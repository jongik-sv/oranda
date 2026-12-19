using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Localization;
using Oranda.App.ViewModels;
using Oranda.Core.Execution;
using Oranda.Core.Transfer.Copy;

namespace Oranda.App.Features.DataCopy;

// PrecheckViewModel 의 일부: 실행 결정(트리거·FK 끄기, 시퀀스 보정, 미리 확인한 문장) 만들기와 작업에 선택지 반영.
public sealed partial class PrecheckViewModel
{
    /// <summary>
    /// 실행 결정 처리(트리거·자식 FK 끄기, 시퀀스 보정 진행)를 그 항목의 선택지로 고른다. 고른 선택지는 다시 점검해도 남는다(<see cref="KeepChoices"/>).
    /// 고른 선택지 수를 돌려준다(보이지 않는 선택지 — 끌 권한이 없음 — 는 고르지 않는다).
    /// </summary>
    public int ChooseDecisions(IEnumerable<CopyPrecheckFix> fixes)
    {
        ArgumentNullException.ThrowIfNull(fixes);
        var count = 0;
        foreach (var fix in fixes)
        {
            if (fix.Decision is not { } decision)
            {
                continue;
            }

            foreach (var choice in Items.Where(i => i.Item.Fixes.Any(f => f.Id == fix.Id))
                         .SelectMany(i => i.Choices).Where(c => c.Choice == decision && c.IsVisible))
            {
                choice.IsChosen = true;
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// 실행 결정을 만든다. 미리 확인한 문장은 정책이 확인을 요구하는 것 가운데 다시 입력이 필요 없거나 입력을 마친 것뿐이다.
    /// 정책이 거부한 문장은 어떤 경우에도 넣지 않는다.
    /// </summary>
    public CopyDecisions BuildDecisions()
    {
        var disableTriggers = new HashSet<string>(StringComparer.Ordinal);
        var disableForeignKeys = new HashSet<ForeignKeyRef>(); // (계정, 이름): 다른 계정의 같은 이름 FK 는 끄지 않는다
        var plans = Report is { } report && _job is { } job ? PlansByKey(job, report) : [];
        var proceedGap = false;
        foreach (var item in Items)
        {
            foreach (var choice in item.Choices.Where(c => c.IsVisible && c.IsChosen))
            {
                switch (choice.Choice)
                {
                    case CheckChoice.DisableTriggers when choice.Table is { } table:
                        disableTriggers.Add(table);
                        break;
                    case CheckChoice.DisableForeignKeys when choice.Table is { } fkTable && plans.TryGetValue(fkTable, out var plan):
                        foreach (var fk in plan.DisablableForeignKeys)
                        {
                            disableForeignKeys.Add(ForeignKeyRef.Of(fk));
                        }

                        break;
                    case CheckChoice.ProceedSequenceGap:
                        proceedGap = true;
                        break;
                    default:
                        break;
                }
            }
        }

        var confirmed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in Preview.Where(p => p.IsConfirm))
        {
            if (row.Statement.RetypeText is null || IsRetypeMatch())
            {
                confirmed.Add(row.Sql);
            }
        }

        return new CopyDecisions(disableTriggers, disableForeignKeys, confirmed, proceedGap);
    }

    // 점검 계획을 규칙 키로 찾는다(같은 이름 표가 두 계정에 있어도 섞이지 않게).
    private static Dictionary<string, CopyTablePlan> PlansByKey(CopyJob job, PrecheckReport report)
    {
        var plans = new Dictionary<string, CopyTablePlan>(StringComparer.Ordinal);
        foreach (var plan in report.Order)
        {
            plans.TryAdd(CopyOwners.Key(job, plan.Rule), plan);
        }

        return plans;
    }

    /// <summary>규칙 키 → 화면에 보일 <c>계정.표</c>. 작업에 그 규칙이 없으면 키 그대로, 작업 전체 항목(null)이면 빈 글자.</summary>
    public static string TableText(CopyJob job, string? key)
    {
        ArgumentNullException.ThrowIfNull(job);
        return key is null ? string.Empty : CopyOwners.Find(job, key) is { } rule ? CopyOwners.SourceName(job, rule) : key;
    }

    /// <summary>
    /// 작업 규칙을 바꾸는 선택지를 적용한다. 바뀐 작업을 돌려주고, 호출한 쪽이 점검을 다시 한다. 처리(<see cref="CopyPrecheckFixes.Apply"/>)와 같은 규칙으로 바꾼다
    /// (MERGE 로 바꾸면 대상 처리를 따로 바꾼 항목으로 표시해 전체 기본값을 바꿔도 되돌아가지 않는다).
    /// </summary>
    public static CopyJob? ApplyJobChoice(CopyJob job, CheckItemViewModel item, CheckChoice choice)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(item);
        CopyFixKind? kind = choice switch
        {
            CheckChoice.SkipColumn when item.Item.Column is not null => CopyFixKind.SkipColumn,
            CheckChoice.SwitchToMerge => CopyFixKind.SwitchToMerge,
            _ => null,
        };
        return kind is { } k
            ? CopyPrecheckFixes.Apply(job, [new CopyPrecheckFix(item.Code + ":" + choice, CopyPrecheckFixes.TitleOf(k), item.Table, k) { Column = item.Item.Column }])
            : job;
    }

    /// <summary>
    /// 시퀀스 연결을 켜거나 끈 작업을 만든다. 같은 표·열의 규칙은 하나뿐이라 켤 때 먼저 지우고 넣는다.
    /// 바뀐 것이 없으면 null(호출한 쪽이 점검을 다시 하지 않는다).
    /// </summary>
    public static CopyJob? ApplySequenceLink(CopyJob job, SequenceRule rule, bool linked)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(rule);
        var rest = job.Sequences.Where(s => !(s.Table == rule.Table && s.Column == rule.Column)).ToList();
        if (linked)
        {
            rest.Add(rule);
        }

        return rest.SequenceEqual(job.Sequences) ? null : job with { Sequences = rest };
    }
}
