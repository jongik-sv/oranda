using System.Globalization;
using Oranda.Core.Execution;

namespace Oranda.Core.Transfer.Copy;

/// <summary>
/// 복사 실행기의 표 만들기 쪽(xc-ddl): 테이블 다시 만들기·없으면 만들기·만든 표 정리. 되살리기와 새 표에 딸린 객체(SQ2)는 <c>CopyRunner.Restore.cs</c>,
/// 표보다 먼저 만드는 시퀀스(SQ1)는 <c>CopyRunner.CreateSequences.cs</c>, 적재 루프(<c>LoadAllAsync</c>·<c>FlushAsync</c>)는 <c>CopyRunner.Load.cs</c> 에 있다.
/// </summary>
public partial class CopyRunner
{
    // ---- 1a. 테이블 다시 만들기(설계 6.2.3, 개발 대상만) ----

    /// <summary>
    /// 준비(ct 사용, 하나라도 실패하면 아무것도 지우지 않고 멈춤): 표마다 보존 DDL 받기, CREATE 문장(FK 없이), 원본 카탈로그로 작업 안 FK 문장,
    /// 휴지통 목록 → 보존 DDL·지울 표 목록을 실행 기록(디스크)에 쓰기 → 이 세션의 휴지통 켜기.
    /// 실행(첫 파괴적 문장 뒤에는 ct 로 끊지 않음): 자식 → 부모 순서로 표마다 참조 FK 떼어 내기 → DROP(CASCADE 없이) →
    /// 부모 → 자식 CREATE. 작업 안 FK 는 적재 뒤 <see cref="RestoreAsync"/> 가 붙인다(자기 참조·서로 참조 표에서 자식 행이 부모 행보다 먼저 와도 실패하지 않게).
    /// 트리거·권한·참조 FK 되살리기는 대상 트랜잭션을 끝낸 뒤 <see cref="RestoreAsync"/> 가 한다(DDL 이 적재분을 확정하지 않게).
    /// </summary>
    private async Task RecreateTablesAsync(RunState run, CancellationToken ct)
    {
        var plans = run.Report.Order.Where(p => p.Rule.Action == TargetAction.Recreate).ToList();
        if (plans.Count == 0)
        {
            return;
        }

        var step = _recreate; // 대상 쪽 받아 두기·휴지통. 원본 FK 는 원본 벌(_sourceRecreate)이 읽는다.
        var noForeignKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var plan in plans)
        {
            var table = run.Table(plan);
            table.Recreate = true;
            run.Progress(table.Name, 0, null, PhaseRecreate);
            // 표마다 그 표의 대상 계정에 다시 만든다. 작업 안 FK 는 원본 계정·대상 계정이 모두 같은 다시 만들기 표끼리만 붙인다(사전 점검과 같은 판정).
            var owner = plan.Target.Table.Owner;
            var sourceOwner = plan.Source.Table.Owner;
            var planned = BuiltPlans(run).Where(p => CopyOwners.SameOwner(p.Target.Table.Owner, owner)
                                                      && CopyOwners.SameOwner(p.Source.Table.Owner, sourceOwner))
                .Select(p => p.Rule.Table).ToHashSet(StringComparer.Ordinal);
            try
            {
                table.Preserved = await step.CaptureAsync(run.Target, owner, plan.Rule.Table, ct);
                // 작업 안 FK 는 CreateTableDdl 대신 원본 카탈로그로 만든다(ON DELETE·DEFERRABLE·UK 참조를 원본대로, 조정 결정 16).
                // 서버가 지은 제약 이름(Oracle SYS_C…, Tibero <소유자>_CON<숫자>)은 명시하지 않고 대상 서버가 새로 짓게 둔다.
                // 서버가 지은 이름인지는 원본 이름을 보는 판정이라 원본 방언이 한다.
                var built = BuildCreate(plan, owner, noForeignKeys);
                table.CreateDdl = built.Statements;
                table.AfterLoadDdl = built.AfterLoad;
                table.JobForeignKeys = JobForeignKeys(run, plan, await _sourceRecreate.SourceForeignKeysAsync(run.Source, sourceOwner, plan.Rule.Table, planned, owner, ct), built, out var fkNote);
                if (CrossNote(built) is { } crossNote)
                {
                    table.Note(crossNote);
                }

                if (fkNote is not null)
                {
                    table.Note(fkNote);
                }

                table.BinBefore = await step.RecycleBinAsync(run.Target, plan.Rule.Table, ct);
                run.Log($"지우기 전에 받아 둠: 트리거 {table.Preserved.Triggers.Count.ToString(CultureInfo.InvariantCulture)}개 · 권한 {table.Preserved.Grants.Count.ToString(CultureInfo.InvariantCulture)}개"
                        + $" · 참조 FK {table.Preserved.ReferencingForeignKeys.Count.ToString(CultureInfo.InvariantCulture)}개 · 작업 안 FK {table.JobForeignKeys.Count.ToString(CultureInfo.InvariantCulture)}개");
            }
            catch (Exception ex) when (!ct.IsCancellationRequested
                                       && (CopyErrors.IsServer(_errors, ex) || ex is InvalidOperationException or BulkDeniedException or ArgumentException))
            {
                table.Fail("지우기 전에 트리거·권한·참조 FK 를 받아 두거나 CREATE 문장을 만들지 못했습니다: " + SafeError(ex.Message));
                run.Abort($"{table.Name}: 다시 만들 준비를 하지 못해 아무 테이블도 지우지 않고 멈췄습니다.");
                return;
            }
        }

        // 앱이 DROP 뒤에 죽어도 참조 FK 정의가 남게, 첫 파괴적 문장 전에 디스크에 쓴다(Review Focus 3 과 같은 원리).
        // 다른 기록 호출과 달리 예외를 가두고 넘어가지 않는다: 쓰지 못했으면 지우지 않는다.
        try
        {
            await RecordPreservedAsync(run, plans, ct);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            run.Abort("실행 기록에 보존 DDL 을 쓰지 못해 아무 테이블도 지우지 않고 멈췄습니다: " + SafeError(ex.Message));
            return;
        }

        // DB 기본이 휴지통 꺼짐이면 PURGE 없이도 영구 삭제된다: 이 세션에서 켠다(묵시 커밋 없음).
        var bin = await ExecuteLoggedAsync(run, run.Target, _dialect.RecycleBinOn(), NoBinds, ct);
        if (bin.Status != ExecutionStatus.Succeeded)
        {
            foreach (var plan in plans)
            {
                run.Table(plan).Fail("휴지통을 켜지 못해 테이블을 지우지 않았습니다: " + Describe(bin));
            }

            run.Abort("휴지통을 켜지 못해 아무 테이블도 지우지 않고 멈췄습니다.");
            return;
        }

        ct.ThrowIfCancellationRequested();

        // 지운 자식 표가 휴지통에서 FK 를 쥔 채 남는 DBMS(Tibero, TR1 위험 3): 함께 다시 만드는 자식의 FK 까지 모든 참조 FK 를 첫 DROP 전에 뗀다.
        // 자식 FK 는 휴지통에 기대지 않고 적재 뒤 원본 정의(작업 안 FK)로 부모 다음에 붙는다. 떼다 실패하면 아무 표도 지우지 않는다(떼어 낸 FK 는 끝에 되붙인다).
        var detachFirst = _dialect.DetachChildForeignKeysBeforeDrop;
        var detached = true;
        if (detachFirst)
        {
            for (var i = plans.Count - 1; i >= 0 && detached; i--)
            {
                var table = run.Table(plans[i]);
                run.Progress(table.Name, 0, null, PhaseRecreate);
                detached = await DetachReferencingAsync(run, table);
            }
        }

        for (var i = plans.Count - 1; i >= 0 && detached; i--)
        {
            var table = run.Table(plans[i]);
            run.Progress(table.Name, 0, null, PhaseRecreate);
            if ((!detachFirst && !await DetachReferencingAsync(run, table)) || !await DropAsync(run, step, table))
            {
                break;
            }
        }

        foreach (var plan in plans.Where(p => run.Table(p).Dropped))
        {
            var table = run.Table(plan);
            run.Progress(table.Name, 0, null, PhaseRecreate);
            await CreateSequencesAsync(run, plan, table, plan.Target.Table.Owner);
            var statements = table.CreateDdl;
            var create = await CleanupStatementAsync(run, CopyCommonStatements.RecreateDdl(statements[0]), CleanupTimeout);
            if (create.Status != ExecutionStatus.Succeeded)
            {
                table.Fail("지운 테이블을 다시 만들지 못했습니다: " + Describe(create));
                await FlashbackDroppedAsync(run, table);
                continue;
            }

            table.Created = true;
            foreach (var text in statements.Skip(1))
            {
                await ApplyOrNoteAsync(run, table, text, "다시 만든 테이블에 적용하지 못한 문장이 있습니다");
            }
        }
    }

    /// <summary>
    /// 다시 만들기에서 지운 뒤 CREATE 가 실패한 표를(같은 DBMS·교차 모두: 데이터 보호가 우선, 조정 결정 67) 그 자리에서 휴지통에서 되살린다(<c>FLASHBACK TABLE … TO BEFORE DROP</c>): 옛 표와 데이터가 그대로 돌아온다.
    /// 휴지통에 남지 않았거나(영구 삭제) 되살리기도 실패하면 아무것도 하지 않고, 그때는 <see cref="NoteRecreated"/> 가 직접 되돌리는 안내를 낸다.
    /// </summary>
    private async Task FlashbackDroppedAsync(RunState run, TableState table)
    {
        if (table.BinKnown && table.BinName is null)
        {
            return; // 휴지통에 남지 않았다(영구 삭제)
        }

        var source = table.BinName is { } binName ? CopyCommonStatements.Qualified(table.Owner, binName) : CopyCommonStatements.Qualified(table.Owner, table.TableName);
        var back = await CleanupStatementAsync(run, CopyCommonStatements.RecreateDdl($"FLASHBACK TABLE {source} TO BEFORE DROP"), LongCleanupTimeout);
        if (back.Status == ExecutionStatus.Succeeded)
        {
            table.Flashbacked = true;
        }
        else
        {
            table.Note("옛 테이블을 휴지통에서 되살리지 못했습니다: " + Describe(back));
        }
    }

    /// <summary>
    /// 만들 표의 문장(다시 만들기·없으면 만들기). 교차 복사는 대상 DBMS 로 옮긴 구조로 만든다(<see cref="CrossTableMap"/>).
    /// 사전 점검 미리 보기가 같은 함수를 써서 보여 준 문장이 곧 보내는 문장이다. 서버가 지은 이름 판정은 원본 이름을 보는 것이라 원본 방언이 한다.
    /// </summary>
    private CrossCreate BuildCreate(CopyTablePlan plan, string targetOwner, IReadOnlySet<string> tablesInJob)
    {
        var sourceOwner = plan.Source.Table.Owner;
        // 「없으면 만들기」로 새로 만드는 표는 PK·UK·인덱스를 적재 뒤에 만든다(PF4a, 조정 결정 74): 행마다 인덱스를 고치지 않는다. 적재 뒤 RestoreAsync 가 맨 먼저 보낸다.
        // 「다시 만들기」는 지금처럼 CREATE TABLE 에 키를 둔다: 키 이름이 겹치는 등으로 만들 수 없으면 CREATE 가 실패해 옛 표를 휴지통에서 되살린다(결정 67 — 실패 규칙은 그대로, #166).
        return CrossTableMap.Build(_sourceDbms, _targetDbms, plan.Source, targetOwner, tablesInJob, name => _sourceDialect.IsServerName(name, sourceOwner), _sourceCodec,
                                   keysAfterLoad: plan.CreateMissing);
    }

    /// <summary>
    /// 교차 복사에서 대상에 만들 수 없는 작업 안 FK 는 붙이지 않는다(<see cref="CrossTableMap.FilterForeignKeys"/>, 사전 점검과 같은 판정): 만들지 않는 열을 쓰는 FK(서버가 지은 이름이라 이름이 없는 FK 도),
    /// 함께 만드는 부모의 PK·UK 를 만들지 않아 참조할 키가 없는 FK(ORA-02270). 빼는 FK 마다 <paramref name="note"/> 에 글을 남긴다. 같은 DBMS 는 그대로다.
    /// 문장에서 열을 읽지 못한 FK 는 이름이 만들지 않는 제약과 같을 때만 뺀다.
    /// </summary>
    private IReadOnlyList<(string Parent, string Ddl, string? Name)> JobForeignKeys(RunState run, CopyTablePlan plan, IReadOnlyList<(string Parent, string Ddl, string? Name)> foreignKeys,
                                                                                    CrossCreate built, out string? note)
    {
        var owner = plan.Target.Table.Owner;
        var sourceOwner = plan.Source.Table.Owner;
        var (kept, skipped) = CrossTableMap.FilterForeignKeys(_sourceDbms, _targetDbms, plan.Source, _sourceCodec, foreignKeys,
            parent => BuiltPlans(run).FirstOrDefault(p => CopyOwners.SameOwner(p.Target.Table.Owner, owner)
                                                         && CopyOwners.SameOwner(p.Source.Table.Owner, sourceOwner)
                                                         && string.Equals(p.Rule.Table, parent, StringComparison.Ordinal))?.Source);
        note = skipped.Count == 0 ? null : "대상으로 옮기지 않는 열·키를 쓰는 작업 안 FK 는 만들지 않습니다: " + string.Join(", ", skipped) + ".";
        return built.OmittedConstraints.Count == 0
            ? kept
            : [.. kept.Where(f => f.Name is null || !built.OmittedConstraints.Contains(f.Name))];
    }

    /// <summary>교차 복사로 만든 표가 원본과 달라지는 것(없으면 null).</summary>
    private static string? CrossNote(CrossCreate built)
        => built.Notes.Count == 0 ? null : "원본과 달라지는 것: " + string.Join(" / ", built.Notes) + ".";

    // ---- 1b. 대상에 없는 표 만들기(「없으면 만들기」, 개발 대상만) ----

    /// <summary>이번 실행이 만드는 표의 계획: 다시 만들기 + 없으면 만들기. 작업 안 FK 를 원본대로 붙이는 부모 후보다(사전 점검 <c>BuiltTables</c> 와 같은 판정).</summary>
    private static IEnumerable<CopyTablePlan> BuiltPlans(RunState run)
        => run.Report.Order.Where(p => p.Rule.Action == TargetAction.Recreate || p.CreateMissing);

    /// <summary>
    /// 대상에 표가 없는 규칙(<see cref="CopyTablePlan.CreateMissing"/>)의 표를 부모 → 자식 순서로 만든다. 지울 것도 보존할 것도 없다(새 표).
    /// 표마다 CREATE 문장·작업 안 FK 문장을 준비한 뒤 CREATE 를 보낸다: 준비·CREATE 에 실패한 표는 실패로 두고(적재하지 않는다) 다른 표는 계속한다.
    /// 작업 안 FK·IDENTITY 다음 값은 적재 뒤 <see cref="RestoreAsync"/> 가 맞춘다(다시 만든 표와 같다).
    /// 이름이 이미 쓰이고 있으면(사전 점검 뒤에 생긴 표, 권한이 없어 안 보이던 표) CREATE 가 거부돼 그 표만 실패한다 — 지우지 않는다(<see cref="TableState.Created"/> 가 거짓).
    /// </summary>
    private async Task CreateMissingTablesAsync(RunState run, CancellationToken ct)
    {
        var plans = run.Report.Order.Where(p => p.CreateMissing).ToList();
        foreach (var plan in plans)
        {
            ct.ThrowIfCancellationRequested();
            var table = run.Table(plan);
            table.CreateRequested = true;
            run.Progress(table.Name, 0, null, PhaseCreate);
            var owner = plan.Target.Table.Owner;
            var sourceOwner = plan.Source.Table.Owner;
            var planned = BuiltPlans(run).Where(p => CopyOwners.SameOwner(p.Target.Table.Owner, owner)
                                                      && CopyOwners.SameOwner(p.Source.Table.Owner, sourceOwner))
                .Select(p => p.Rule.Table).ToHashSet(StringComparer.Ordinal);
            CrossCreate built;
            string? fkNote;
            try
            {
                built = BuildCreate(plan, owner, new HashSet<string>(StringComparer.Ordinal));
                table.CreateDdl = built.Statements;
                table.AfterLoadDdl = built.AfterLoad;
                table.JobForeignKeys = JobForeignKeys(run, plan, await _sourceRecreate.SourceForeignKeysAsync(run.Source, sourceOwner, plan.Rule.Table, planned, owner, ct), built, out fkNote);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested
                                       && (CopyErrors.IsServer(_errors, ex) || ex is InvalidOperationException or BulkDeniedException or ArgumentException))
            {
                table.Fail("만들 테이블의 문장을 준비하지 못했습니다: " + SafeError(ex.Message));
                continue;
            }

            await CreateSequencesAsync(run, plan, table, owner);
            var create = await CleanupStatementAsync(run, CopyCommonStatements.RecreateDdl(table.CreateDdl[0]), CleanupTimeout);
            if (create.Status != ExecutionStatus.Succeeded)
            {
                table.Fail("대상에 테이블을 만들지 못했습니다: " + Describe(create));
                continue;
            }

            table.Created = true;
            table.CreatedNew = true;
            table.Preserved = PreservedDdl.Empty; // 새 표: 되살릴 트리거·권한·참조 FK 가 없다
            table.Note("대상에 테이블이 없어 원본 구조로 만들었습니다.");
            if (CrossNote(built) is { } crossNote)
            {
                table.Note(crossNote);
            }

            if (fkNote is not null)
            {
                table.Note(fkNote);
            }

            foreach (var text in table.CreateDdl.Skip(1))
            {
                await ApplyOrNoteAsync(run, table, text, "만든 테이블에 적용하지 못한 문장이 있습니다");
            }
        }
    }

    /// <summary>
    /// 이번 실행이 만든 표(<see cref="TableState.CreatedNew"/>) 가운데 적재를 끝내지 못한 표를 <c>DROP … PURGE</c> 로 지운다(자식 → 부모). 대상 트랜잭션을 끝낸 뒤에만 부른다(DDL, 묵시 커밋).
    /// 지우는 표: 적재를 끝내지 못한 표(실패·중지·앞 표 실패로 시작하지 못함), 「모두 끝난 뒤 커밋」인데 되돌려져 빈 표.
    /// 지우지 못하면 경고로 남기고 원래 실패는 그대로 둔다(알림에 지울 문장을 적는다). 지운 표는 되살리기 대상에서 뺀다(<see cref="TableState.Purged"/>).
    /// </summary>
    private async Task PurgeUnloadedNewTablesAsync(RunState run)
    {
        var rolledBackAll = run.Job.Options.Commit == CommitMode.AtEnd && run.TargetRolledBack;
        var doomed = run.Tables.Values
            .Where(t => t.CreatedNew && (!t.LoadCompleted || rolledBackAll)).Reverse().ToList();
        foreach (var t in doomed)
        {
            run.Progress(t.Name, 0, null, PhaseRestore);
            var drop = _dialect.DropCreatedTable(t.Owner, t.TableName);
            ExecutionResult? r = null;
            try
            {
                r = await CleanupStatementAsync(run, drop, LongCleanupTimeout);
            }
            catch (Exception ex) when (IsCleanupFailure(ex))
            {
                run.Notices.Add($"{t.Name}: 만든 테이블을 지우지 못했습니다: {SafeError(ex.Message)}");
            }

            if (r is { Status: ExecutionStatus.Succeeded })
            {
                t.Purged = true;
                t.Degrade("적재를 끝내지 못해 이번에 만든 테이블을 지웠습니다(DROP … PURGE). 다시 실행하면 다시 만듭니다.");
                run.Notices.Add($"{t.Name}: 적재를 끝내지 못해 이번에 만든 테이블 {t.TargetName} 을(를) 지웠습니다(DROP … PURGE).");
                continue;
            }

            if (r is not null)
            {
                run.Log("만든 테이블을 지우지 못했습니다: " + Describe(r), CopyLogKind.Warning, t.Name);
            }

            var message = $"적재를 끝내지 못했고 이번에 만든 테이블 {t.TargetName} 을(를) 지우지 못했습니다. 직접 지우세요: {drop.Text}";
            t.Degrade(message);
            run.Notices.Add($"{t.Name}: {message}");
        }

        await DropUnusedSequencesAsync(run);
    }

    /// <summary>보존 DDL·지울 표 목록·작업 안 FK 를 실행 기록에 「-- 보존 DDL」 줄로 쓴다(실행한 문장이 아니다, T13 기록 형식).</summary>
    private static async Task RecordPreservedAsync(RunState run, IReadOnlyList<CopyTablePlan> plans, CancellationToken ct)
    {
        if (run.Record is not { } record)
        {
            return;
        }

        await record.RecordStatementAsync(
            $"-- 보존 DDL: 다시 만들 테이블 {string.Join(", ", plans.Select(p => run.Table(p).TargetName))}(옛 테이블은 휴지통으로). 다시 만들기가 끝나지 않았으면 아래 문장을 직접 실행하세요.", ct);
        foreach (var plan in plans)
        {
            var t = run.Table(plan);
            var kept = t.Preserved!;
            foreach (var text in kept.Triggers.Concat(kept.Grants).Concat(kept.ReferencingForeignKeys).Concat(t.JobForeignKeys.Select(f => f.Ddl)))
            {
                await record.RecordStatementAsync($"-- 보존 DDL {t.Name}: {text}", ct);
            }
        }
    }

    /// <summary>
    /// 이 표를 참조하는 받아 둔 FK 를 떼어 낸다(DROP 이 CASCADE 없이 되게). 이미 지운 다시 만들기 자식 표의 FK 는 표와 함께 없어졌다.
    /// 하나라도 못 떼면(자식 표 ALTER 권한 없음 등) 이 표를 지우지 않고 전체를 멈춘다. 떼어 낸 FK 는 끝낼 때 되붙인다.
    /// </summary>
    private async Task<bool> DetachReferencingAsync(RunState run, TableState table)
    {
        var kept = table.Preserved!;
        for (var j = 0; j < kept.ReferencingConstraints.Count; j++)
        {
            var fk = kept.ReferencingConstraints[j];
            if (run.ByTarget(fk.Owner, fk.Table) is { Dropped: true })
            {
                continue;
            }

            var r = await CleanupStatementAsync(run, _dialect.DropConstraint(fk), CleanupTimeout);
            if (r.Status != ExecutionStatus.Succeeded)
            {
                table.Fail($"이 테이블을 참조하는 FK {fk.Owner}.{fk.Name} 을(를) 먼저 떼어 내지 못해 테이블을 지우지 않았습니다: {Describe(r)}");
                run.Abort($"{table.Name}: 참조 FK 를 떼어 내지 못해 복사를 멈췄습니다. 떼어 낸 FK 는 다시 붙입니다.");
                return false;
            }

            table.DetachedReferencing.Add(j);
        }

        return true;
    }

    /// <summary>DROP(CASCADE 없이). 지웠으면 true. 안 보이는 FK(ORA-02449)·실패면 전체를 멈춘다. 결과를 모르면 표가 있는지 다시 본다.</summary>
    private async Task<bool> DropAsync(RunState run, ICopyRecreateStep step, TableState table)
    {
        var owner = table.Owner;
        var drop = await CleanupStatementAsync(run, _dialect.DropTable(owner, table.TableName), LongCleanupTimeout);
        if (drop.Status != ExecutionStatus.Succeeded)
        {
            if (_dialect.IsReferencedByForeignKeys(drop.Error))
            {
                // 이 실행에서 먼저 지운 자식 표가 FK 를 쥔 채 휴지통에 남는 DBMS 는 그 FK 를 원인으로 짚어 준다(「보이지 않는 FK」 라고만 하면 오안내다).
                var children = table.Preserved is { } kept
                    ? kept.ReferencingConstraints.Where(fk => run.ByTarget(fk.Owner, fk.Table) is { Dropped: true })
                        .Select(fk => fk.Owner + "." + fk.Table).Distinct(StringComparer.Ordinal).ToList()
                    : [];
                var recycled = children.Count > 0 ? _dialect.RecycledChildForeignKeyNote(children) : null;
                var name = ErrorNameNote(_dialect.ReferencedByForeignKeysErrorName);
                table.Fail(recycled is null
                    ? $"대상 계정에 보이지 않는 FK(다른 스키마)가 이 테이블을 참조하고 있어 지우지 않았습니다{name}. 그 FK 를 확인하거나 대상 처리를 바꾸세요."
                    : $"이 테이블을 참조하는 FK 가 남아 있어 지우지 않았습니다{name}. {recycled} 아니면 대상 계정에 보이지 않는 FK(다른 스키마)일 수도 있습니다. 그 FK 를 확인하거나 대상 처리를 바꾸세요.");
                run.Abort($"{table.Name}: 참조 FK 때문에 테이블을 지우지 않고 멈췄습니다. 떼어 낸 FK 는 다시 붙입니다.");
                return false;
            }

            if (!await TableGoneAsync(run, owner, table.TableName))
            {
                table.Fail("테이블을 지우지 못했습니다: " + Describe(drop));
                run.Abort($"{table.Name}: 테이블을 지우지 못해 복사를 멈췄습니다. 이미 지운 테이블은 다시 만들고 트리거·권한·FK 를 되살립니다.");
                return false;
            }

            table.Note("DROP 결과를 받지 못했지만 테이블이 없어 지운 것으로 봅니다.");
        }

        // 지운 표는 비었다: 「지운 뒤 적재를 끝내지 못함」 알림이 이 표에도 걸린다(DDL 이라 바로 확정).
        table.Dropped = true;
        table.Deleted = true;
        run.DeletesPersisted = true;

        // 휴지통 전후 비교: 이번 DROP 이 만든 BIN$ 이름. 비면 휴지통에 남지 않았다(영구 삭제).
        try
        {
            using var check = new CancellationTokenSource(CleanupTimeout);
            var after = await step.RecycleBinAsync(run.Target, table.TableName, check.Token);
            table.BinKnown = true;
            table.BinName = after.Except(table.BinBefore, StringComparer.Ordinal).Order(StringComparer.Ordinal).LastOrDefault();
        }
        catch (Exception ex) when (IsCleanupFailure(ex))
        {
            table.BinKnown = false;
        }

        return true;
    }

    /// <summary>다시 만든 표에 문장 하나. 실패하면 원문을 표 메시지·알림에 남기고 계속한다.</summary>
    private async Task ApplyOrNoteAsync(RunState run, TableState table, string text, string what)
    {
        var r = await TryRestoreAsync(run, text, CleanupTimeout);
        if (r is not { Status: ExecutionStatus.Succeeded })
        {
            var message = $"{what}({DescribeRestore(r)}). 직접 실행하세요: {text}";
            table.Degrade(message);
            run.Notices.Add($"{table.Name}: {message}");
        }
    }

    /// <summary>표가 없으면 true. 확인하지 못하면 false(있다고 본다).</summary>
    private async Task<bool> TableGoneAsync(RunState run, string owner, string table)
    {
        try
        {
            using var step = new CancellationTokenSource(CleanupTimeout);
            var n = await ScalarAsync(run, run.Target, CopyCommonStatements.Query(CopyCatalogQueries.Sql(_catalog, run.Target.Server, "copy.table_exists")), new Dictionary<string, BindValue>
            {
                ["OWNER"] = new(BindDataType.Varchar2, owner),
                ["NAME"] = new(BindDataType.Varchar2, table),
            }, step.Token);
            return _codec.IsZero(n);
        }
        catch (Exception ex) when (IsCleanupFailure(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// 시험용: 「테이블 다시 만들기」 준비·떼기·DROP·CREATE(<see cref="RecreateTablesAsync"/>) 뒤 적재 없이 바로 되살리기(<see cref="RestoreAsync"/>)를 실행기 경로 그대로 돌린다.
    /// 부모·자식을 함께 다시 만들 때 FK 를 떼고 붙이는 순서(TR1 위험 3)를 가짜 실행으로 보는 데 쓴다. 표마다 (규칙 키, 지움, 만듦, 휴지통에서 되살림)과 알림을 돌려준다.
    /// </summary>
    internal async Task<(IReadOnlyList<(string Name, bool Dropped, bool Created, bool Flashbacked)> Tables, IReadOnlyList<string> Notices)> RecreateAndRestoreForTestAsync(
        CopySessions sessions, CopyJob job, IReadOnlyList<CopyTablePlan> plans)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(plans);
        var run = new RunState(sessions, job, new PrecheckReport([], plans, [], new Dictionary<string, long>()), new ResolvedPeriod(null, null),
                               new HashSet<string>(StringComparer.Ordinal), null);
        await RecreateTablesAsync(run, CancellationToken.None);
        await RestoreAsync(run);
        NoteRecreated(run, restored: true);
        return ([.. plans.Select(p => run.Table(p)).Select(t => (t.Name, t.Dropped, t.Created, t.Flashbacked))], [.. run.Notices]);
    }
}
