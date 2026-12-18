using System.Globalization;
using Oranda.Core.Execution;
using Oranda.Core.Text;

namespace Oranda.Core.Transfer.Copy;

/// <summary>
/// 복사 실행기의 표보다 먼저 만드는 시퀀스(SQ1, 조정 결정 76): 만들기·적재 뒤 다음 값 맞추기·쓰이지 않은 시퀀스 지우기.
/// </summary>
public partial class CopyRunner
{
    // ---- 1c. 표보다 먼저 만드는 시퀀스(SQ1, 조정 결정 76) ----

    /// <summary>이번 실행이 만들려 한 시퀀스 하나의 상태. 여러 표가 같은 시퀀스를 쓰면 한 번만 만들고 쓰는 표를 모은다.</summary>
    private sealed class CreatedSequence(CopySequencePlan plan)
    {
        public CopySequencePlan Plan { get; } = plan;

        /// <summary>이번 실행이 만들었다(맞추기·지우기 대상).</summary>
        public bool Created { get; set; }

        /// <summary>만들지 못한 까닭(null = 실패 아님).</summary>
        public string? Error { get; set; }

        /// <summary>이 시퀀스를 쓰는 표와 그 표의 맞추기 기준 열.</summary>
        public List<(TableState Table, IReadOnlyList<string> KeyColumns)> Users { get; } = [];

        /// <summary>
        /// 이미 있던(이번에 만들지 않은) 표가 쓴다(SQ3 시퀀스 보정 연결): 그 표는 지우지 않으므로 적재가 실패해도 시퀀스를 지우지 않는다(<see cref="DropUnusedSequencesAsync"/>).
        /// </summary>
        public bool Keep { get; set; }
    }

    /// <summary>
    /// 시퀀스 보정 연결이 쓰는데 대상에 없는 시퀀스(<see cref="CopyTablePlan.RuleSequences"/>, SQ3 결정 84)를 표 만들기 뒤·적재 전에 만든다(DDL — 대상 쓰기 트랜잭션을 열기 전이다).
    /// 이미 이 실행이 만든(또는 만들려 한) 시퀀스는 다시 보내지 않는다. 만들지 못한 표(CREATE 실패)의 시퀀스는 만들지 않는다.
    /// 만들지 못하면 알림에 직접 만들 문장을 남긴다(표 결과는 그대로, 적재 뒤 보정은 「볼 수 없음」으로 건너뛴다). 적재 뒤 보정은 지금과 같다(<see cref="AdvanceSequencesAsync"/>).
    /// </summary>
    private async Task CreateRuleSequencesAsync(RunState run)
    {
        foreach (var plan in run.Report.Order.Where(p => p.RuleSequences.Count > 0))
        {
            var table = run.Table(plan);
            if (table.CreateRequested && !table.Created)
            {
                continue;
            }

            foreach (var sequence in plan.RuleSequences)
            {
                if (!run.Sequences.TryGetValue((sequence.Owner, sequence.Name), out var state))
                {
                    state = new CreatedSequence(sequence);
                    run.Sequences[(sequence.Owner, sequence.Name)] = state;
                    run.Progress(table.Name, 0, null, PhaseSequence);
                    var r = await TryRestoreAsync(run, sequence.CreateDdl, CleanupTimeout);
                    if (r is { Status: ExecutionStatus.Succeeded })
                    {
                        state.Created = true;
                        table.Note($"시퀀스 {sequence.Owner}.{sequence.Name} 이(가) 대상에 없어 만들었습니다(START WITH {sequence.Spec.StartWith}).");
                    }
                    else
                    {
                        state.Error = DescribeRestore(r);
                        run.Notices.Add($"{table.Name}: 시퀀스 {sequence.Owner}.{sequence.Name} 을(를) 만들지 못해({state.Error}) 보정하지 않습니다. 직접 만드세요: {sequence.CreateDdl}");
                    }
                }

                state.Users.Add((table, sequence.KeyColumns));
                state.Keep |= !table.Created;
            }
        }
    }

    /// <summary>
    /// 표를 만들기(CREATE TABLE) 바로 전에 그 표의 계획 시퀀스(<see cref="CopyTablePlan.CreateSequences"/>)를 만든다. 이미 이 실행이 만든(또는 만들지 못한) 시퀀스는 다시 보내지 않는다.
    /// 만들지 못하면 그 시퀀스를 쓰는 열의 DEFAULT 를 빼고 CREATE 문장을 다시 만든다(사전 점검의 SequenceDefaultDropped 와 같은 처리, 결과 = 부분 실패).
    /// </summary>
    private async Task CreateSequencesAsync(RunState run, CopyTablePlan plan, TableState table, string owner)
    {
        if (plan.CreateSequences.Count == 0)
        {
            return;
        }

        var dropDefaults = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sequence in plan.CreateSequences)
        {
            if (!run.Sequences.TryGetValue((sequence.Owner, sequence.Name), out var state))
            {
                state = new CreatedSequence(sequence);
                run.Sequences[(sequence.Owner, sequence.Name)] = state;
                var r = await TryRestoreAsync(run, sequence.CreateDdl, CleanupTimeout);
                if (r is { Status: ExecutionStatus.Succeeded })
                {
                    state.Created = true;
                    table.Note($"시퀀스 {sequence.Owner}.{sequence.Name} 을(를) 원본 속성으로 만들었습니다(START WITH {sequence.Spec.StartWith}).");
                }
                else
                {
                    state.Error = DescribeRestore(r);
                }
            }

            state.Users.Add((table, sequence.KeyColumns));
            if (state.Error is null)
            {
                continue;
            }

            string message;
            if (sequence.DefaultColumns.Count > 0)
            {
                dropDefaults.UnionWith(sequence.DefaultColumns);
                message = $"시퀀스 {sequence.Owner}.{sequence.Name} 을(를) 만들지 못해({state.Error}) 열 {string.Join(", ", sequence.DefaultColumns)} 의 기본값을 빼고 테이블을 만들었습니다. 시퀀스를 만든 뒤 기본값을 다시 거세요: {sequence.CreateDdl}";
            }
            else
            {
                message = $"트리거가 쓰는 시퀀스 {sequence.Owner}.{sequence.Name} 을(를) 만들지 못했습니다({state.Error}). 직접 만드세요: {sequence.CreateDdl}";
            }

            table.Degrade(message);
            run.Notices.Add($"{table.Name}: {message}");
        }

        if (dropDefaults.Count > 0)
        {
            var built = BuildCreate(plan with { Source = PrecheckRules.WithoutDefaults(plan.Source, dropDefaults) }, owner, new HashSet<string>(StringComparer.Ordinal));
            table.CreateDdl = built.Statements;
            table.AfterLoadDdl = built.AfterLoad;
        }
    }

    /// <summary>
    /// 적재 뒤(대상 트랜잭션을 끝낸 뒤, 트리거보다 먼저) 이번에 만든 시퀀스를 쓰는 표의 키 최댓값을 보고, 첫 NEXTVAL(START WITH)이 그 이하면 그 위로 맞춘다.
    /// 갓 만든 시퀀스는 아직 쓰이지 않았다(적재는 값을 넣고, 트리거는 이 뒤에 만든다): NEXTVAL 한 번 → 차이만큼 INCREMENT BY 를 바꿔 NEXTVAL 한 번 → 원래 증가값.
    /// DROP 없이 ALTER 만 쓴다(11g·12c 이상·Tibero 공통, 위험 명령 확인이 필요 없다). 실패하면 알림에 직접 실행할 문장을 남긴다.
    /// </summary>
    private async Task AdjustCreatedSequencesAsync(RunState run)
    {
        foreach (var state in run.Sequences.Values.Where(s => s.Created))
        {
            var plan = state.Plan;
            var users = state.Users.Where(u => u.Table is { Created: true, Purged: false, LoadCompleted: true } && u.Table.Loaded > 0 && u.KeyColumns.Count > 0).ToList();
            if (users.Count == 0)
            {
                continue;
            }

            decimal? max = null;
            string? maxAt = null;
            try
            {
                using var step = new CancellationTokenSource(LongCleanupTimeout);
                foreach (var (t, columns) in users)
                {
                    foreach (var column in columns)
                    {
                        var query = CopyCommonStatements.Query($"SELECT MAX({SqlIdentifier.QuoteAlways(column)}) FROM {CopyCommonStatements.Qualified(t.Owner, t.TableName)}");
                        run.LogStatement(run.Target, query.Text);
                        if (_codec.NumberText(await ScalarAsync(run, run.Target, query, NoBinds, step.Token)) is { } text
                            && CopySequenceDdl.TryNumber(text, out var value) && (max is null || value > max))
                        {
                            max = value;
                            maxAt = $"{t.TableName}.{column} = {text}";
                        }
                    }
                }
            }
            catch (Exception ex) when (IsCleanupFailure(ex))
            {
                run.Notices.Add($"시퀀스 {plan.Owner}.{plan.Name}: 적재한 키 최댓값을 읽지 못해 맞추지 않았습니다({SafeError(ex.Message)}). 새 행의 키가 겹칠 수 있습니다.");
                continue;
            }

            if (max is not { } top || CopySequenceDdl.Adjustment(plan.Spec, top) is not { } adjust)
            {
                continue; // 비었거나 이미 키 최댓값 위에서 시작한다
            }

            var restore = CopySequenceDdl.AlterIncrement(plan.Owner, plan.Name, CopySequenceDdl.TryNumber(plan.Spec.Increment, out var inc) ? inc : 1);
            var ok = await NextValueAsync(run, plan);
            if (ok && adjust.Gap > 0)
            {
                var widen = await TryRestoreAsync(run, CopySequenceDdl.AlterIncrement(plan.Owner, plan.Name, adjust.Gap), CleanupTimeout);
                var widened = widen is { Status: ExecutionStatus.Succeeded };
                ok = widened && await NextValueAsync(run, plan);
                if (widened)
                {
                    var back = await TryRestoreAsync(run, restore, CleanupTimeout);
                    if (back is not { Status: ExecutionStatus.Succeeded })
                    {
                        run.Notices.Add($"시퀀스 {plan.Owner}.{plan.Name}: 맞추는 중 증가값을 되돌리지 못했습니다({DescribeRestore(back)}). 직접 실행하세요: {restore}");
                        continue;
                    }
                }
            }

            var number = adjust.Next.ToString(CultureInfo.InvariantCulture);
            if (!ok)
            {
                run.Notices.Add($"시퀀스 {plan.Owner}.{plan.Name}: 적재한 키 최댓값({maxAt}) 뒤로 맞추지 못했습니다. 다음 값이 {number} 이상이 되게 직접 맞추세요. 새 행의 키가 겹칠 수 있습니다.");
                continue;
            }

            run.Notices.Add(CopySequenceDdl.Exceeds(plan.Spec, adjust.Next)
                ? $"시퀀스 {plan.Owner}.{plan.Name}: 적재한 키 최댓값({maxAt}) 뒤로 맞췄지만 다음 값 {number} 이(가) 원본 MAXVALUE 를 넘어 NEXTVAL 이 실패합니다. 시퀀스 한도를 늘리세요."
                : $"시퀀스 {plan.Owner}.{plan.Name}: 적재한 키 최댓값({maxAt}) 뒤로 맞췄습니다(다음 값 {number}).");
        }
    }

    /// <summary>시퀀스 NEXTVAL 하나를 소비한다(<see cref="ICopyDialect.NextValues"/>, 개수 1). 실패하면 false.</summary>
    private async Task<bool> NextValueAsync(RunState run, CopySequencePlan plan)
    {
        try
        {
            using var step = new CancellationTokenSource(CleanupTimeout);
            var next = _dialect.NextValues(plan.Owner, plan.Name);
            run.LogStatement(run.Target, next.Text);
            return _codec.NumberText(await ScalarAsync(run, run.Target, next, CountBind(1), step.Token)) is not null;
        }
        catch (Exception ex) when (IsCleanupFailure(ex))
        {
            run.Log($"시퀀스 {plan.Owner}.{plan.Name} 의 NEXTVAL 을 읽지 못했습니다: {SafeError(ex.Message)}", CopyLogKind.Warning);
            return false;
        }
    }

    /// <summary>
    /// 이번 실행이 만든 시퀀스 가운데, 쓰는 표를 하나도 남기지 못한 것(모두 만들지 못했거나 적재를 끝내지 못해 지움)을 지운다(대상 트랜잭션을 끝낸 뒤, DDL).
    /// 지우는 문장은 위험 명령이라 사전 점검 미리 보기에 같은 글이 있다. 지우지 못하면 알림에 직접 지울 문장을 남긴다.
    /// </summary>
    private async Task DropUnusedSequencesAsync(RunState run)
    {
        foreach (var state in run.Sequences.Values.Where(s => s.Created && !s.Keep && s.Users.All(u => u.Table.Purged || !u.Table.Created)).Reverse().ToList())
        {
            var drop = CopyCommonStatements.DropCreatedSequence(state.Plan.Owner, state.Plan.Name);
            ExecutionResult? r = null;
            try
            {
                r = await CleanupStatementAsync(run, drop, CleanupTimeout);
            }
            catch (Exception ex) when (IsCleanupFailure(ex))
            {
                run.Log("만든 시퀀스를 지우지 못했습니다: " + SafeError(ex.Message), CopyLogKind.Warning);
            }

            var tables = string.Join(", ", state.Users.Select(u => u.Table.Name).Distinct(StringComparer.Ordinal));
            if (r is { Status: ExecutionStatus.Succeeded })
            {
                state.Created = false;
                run.Notices.Add($"시퀀스 {state.Plan.Owner}.{state.Plan.Name}: 쓰는 테이블({tables})을 남기지 못해 이번에 만든 시퀀스를 지웠습니다.");
            }
            else
            {
                run.Notices.Add($"시퀀스 {state.Plan.Owner}.{state.Plan.Name}: 쓰는 테이블({tables})을 남기지 못했고 이번에 만든 시퀀스를 지우지 못했습니다. 직접 지우세요: {drop.Text}");
            }
        }
    }
}
