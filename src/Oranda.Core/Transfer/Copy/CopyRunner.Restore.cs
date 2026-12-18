using Oranda.Core.Execution;
using Oranda.Core.Sessions;
using Oranda.Core.Text;

namespace Oranda.Core.Transfer.Copy;

/// <summary>
/// 복사 실행기의 되살리기(xc-ddl): 다시 만든 표에 받아 둔 트리거·권한·참조 FK·작업 안 FK 를 되붙이고, 적재 뒤 키·딸린 객체(SQ2)를 만들고,
/// 휴지통·되살리지 못한 DDL 을 알린다. 지우고 만드는 쪽은 <c>CopyRunner.Create.cs</c> 에 있다.
/// </summary>
public partial class CopyRunner
{
    /// <summary>
    /// 대상 트랜잭션을 끝낸 뒤에만 부른다(DDL, 묵시 커밋). 중지·실패 뒤에도 부른다. 객체마다 자기 토큰을 쓰고 예외를 가둔다.
    /// 다시 만든 표: IDENTITY 다음 값 맞추기 → 트리거 → 권한 → (모든 표 뒤) 참조 FK. 지우지 못한 표: 떼어 낸 참조 FK 만 되붙인다.
    /// 되살리지 못한 것은 원문을 표 메시지·알림에 남기고 결과를 실패로 둔다.
    /// </summary>
    private async Task RestoreAsync(RunState run)
    {
        // 새 표의 PK·UK·인덱스(PF4a): FK(작업 안·참조·작업 밖 부모)가 이 키를 참조하므로 다른 되살리기보다 먼저.
        foreach (var t in run.Tables.Values.Where(t => t.Created && !t.Purged && t.AfterLoadDdl.Count > 0))
        {
            await CreateKeysAfterLoadAsync(run, t);
        }

        await AdjustCreatedSequencesAsync(run);
        var tables = run.Tables.Values.Where(t => t.Created && !t.Purged && t.Preserved is not null).ToList();
        foreach (var t in tables)
        {
            var kept = t.Preserved!;
            run.Progress(t.Name, 0, null, PhaseRestore);

            // IDENTITY 는 새로 만들면 1부터 시작한다: 복사한 최대값 뒤로 옮긴다(앱이 ID 없이 넣을 때 ORA-00001 이 나지 않게).
            var plan = run.Report.Order.FirstOrDefault(p => string.Equals(run.Key(p), t.Name, StringComparison.Ordinal));
            // 교차 복사는 대상에 만든 구조(CrossTableMap)로 본다: IDENTITY 를 일반 열로 만든 열은 맞출 다음 값이 없다.
            var identityColumns = plan is null ? [] : CrossTableMap.MapTable(_sourceDbms, _targetDbms, plan.Source, _sourceCodec).Target.Columns.Where(c => c.IsIdentity).ToList();
            foreach (var c in identityColumns)
            {
                var text = _dialect.RestartIdentity(t.Owner, t.TableName, c.Name);
                var r = await TryRestoreAsync(run, text, LongCleanupTimeout);
                if (r is not { Status: ExecutionStatus.Succeeded })
                {
                    var message = $"IDENTITY 열 {c.Name} 의 다음 값을 맞추지 못했습니다({DescribeRestore(r)}). 직접 실행하세요: {text}";
                    t.Degrade(message);
                    run.Notices.Add($"{t.Name}: {message}");
                }
            }

            await RestoreTriggersAsync(run, t, kept);

            foreach (var text in kept.Grants)
            {
                var r = await TryRestoreAsync(run, text, CleanupTimeout);
                if (r is not { Status: ExecutionStatus.Succeeded })
                {
                    RestoreFailed(run, t, $"권한을 되살리지 못했습니다({DescribeRestore(r)}). 직접 실행하세요: {text}");
                }
            }
        }

        // 새 표에 딸린 객체(SQ2): 함수 기반 인덱스 → 원본 트리거 → 원본 권한 → 작업 밖 부모 FK. 못 만든 것은 알림만(표는 부분 실패).
        foreach (var t in tables.Where(t => !t.CreatedNew || t.LoadCompleted))
        {
            if (PlanOf(run, t) is { Companions.IsEmpty: false } companionPlan)
            {
                await CreateCompanionsAsync(run, t, companionPlan.Companions);
            }
        }

        // 작업 안 FK(원본 카탈로그 기준): 적재가 끝난 뒤 붙인다. 부모 없는 행이면 NOVALIDATE 로 켜고 행 수를 알린다(T9 의 FK 다시 켜기와 같다).
        foreach (var t in tables)
        {
            foreach (var (parent, text, name) in t.JobForeignKeys)
            {
                if (run.ByTarget(t.Owner, parent) is { Purged: true } or { CreateRequested: true, Created: false })
                {
                    var message = $"부모 테이블 {parent} 를 이번에 만들지 못했거나 적재를 끝내지 못해 지웠으므로 FK 를 만들지 않았습니다. 다시 실행하세요.";
                    t.Degrade(message);
                    run.Notices.Add($"{t.Name}: {message}");
                    continue;
                }

                if (run.ByTarget(t.Owner, parent) is { Dropped: true, Created: false })
                {
                    var message = $"부모 테이블 {parent} 를 다시 만들지 못해 FK 를 만들지 않았습니다. 부모를 되돌린 뒤 직접 실행하세요: {text}";
                    t.Degrade(message);
                    run.Notices.Add($"{t.Name}: {message}");
                    continue;
                }

                await AttachJobForeignKeyAsync(run, t, text, name);
            }
        }

        // 참조 FK 는 모든 표의 트리거·권한 뒤에(다른 계정 자식 표의 FK 는 REFERENCES 권한이 먼저 돌아와야 한다).
        // 다시 만든 표 = 받아 둔 참조 FK 전부, 지우지 못한 표 = 떼어 낸 것만. 자식이 다시 만들기로 지워진 FK 는 원본 FK 로 이미 만들었다.
        foreach (var t in run.Tables.Values.Where(t => t.Preserved is not null && (t.Created || (!t.Dropped && t.DetachedReferencing.Count > 0))))
        {
            var kept = t.Preserved!;
            var indexes = t.Created ? Enumerable.Range(0, Math.Min(kept.ReferencingForeignKeys.Count, kept.ReferencingConstraints.Count)) : t.DetachedReferencing;
            foreach (var i in indexes)
            {
                var fk = kept.ReferencingConstraints[i];
                if (run.ByTarget(fk.Owner, fk.Table) is { Dropped: true })
                {
                    continue;
                }

                await ReattachAsync(run, t, fk, kept.ReferencingForeignKeys[i]);
            }
        }
    }

    /// <summary>
    /// 받아 둔 트리거를 되살린다. 만들어졌지만 컴파일 오류로 INVALID 이면 끈다(켜진 채 두면 이 표의 DML 이 막힌다).
    /// 컴파일 오류를 오류로 알려 주는 DBMS(Oracle ORA-24344)는 그 오류로, 오류 없이 받는 DBMS(Tibero)는 만든 뒤 상태를 조회해 알아챈다
    /// (<see cref="ICopyDialect.TriggerStatusSql"/>).
    /// </summary>
    /// <param name="companion">새 표에 딸려 만드는 원본 트리거(SQ2)인가: 그때는 만들지 못해도 실패가 아니라 알림(부분 실패)이다.</param>
    private async Task RestoreTriggersAsync(RunState run, TableState t, PreservedDdl kept, bool companion = false)
    {
        for (var i = 0; i < kept.Triggers.Count; i++)
        {
            var text = kept.Triggers[i];
            var r = await TryRestoreAsync(run, text, CleanupTimeout);
            if (r is { Status: ExecutionStatus.Succeeded })
            {
                // 같은 트리거의 다음 문장이 있으면 그것은 원래 꺼져 있던 트리거의 DISABLE 이다(상태를 볼 필요 없음).
                // 앞 문장과 같은 트리거면 이 문장이 DISABLE 자체다.
                var obj = i < kept.TriggerObjects.Count ? kept.TriggerObjects[i] : null;
                var isCreate = obj is not null && (i == 0 || kept.TriggerObjects[i - 1] != obj);
                var followedByDisable = obj is not null && i + 1 < kept.TriggerObjects.Count && kept.TriggerObjects[i + 1] == obj;
                if (isCreate && !followedByDisable && _dialect.TriggerStatusSql is { } statusSql)
                {
                    await DisableIfInvalidAsync(run, t, obj!, statusSql, kept, companion);
                }

                continue;
            }

            if (r?.Error?.Kind == DbErrorKind.CompiledWithErrors && i < kept.TriggerObjects.Count)
            {
                await DisableInvalidTriggerAsync(run, t, kept.TriggerObjects[i], kept, companion);
                continue;
            }

            Problem(run, t, companion
                ? $"원본 트리거를 만들지 못했습니다({DescribeRestore(r)}). 직접 실행하세요: {text}"
                : $"트리거를 되살리지 못했습니다({DescribeRestore(r)}). 직접 실행하세요: {text}", companion);
        }
    }

    /// <summary>되살린 트리거의 상태를 조회해 INVALID 이면 끈다. 상태를 알 수 없으면 알리고 결과를 실패로 둔다(막힌 DML 을 못 알아챌 수 있다).</summary>
    private async Task DisableIfInvalidAsync(RunState run, TableState t, DisabledObject obj, string statusSql, PreservedDdl kept, bool companion = false)
    {
        string? status;
        try
        {
            using var step = new CancellationTokenSource(CleanupTimeout);
            var value = await ScalarAsync(run, run.Target, CopyCommonStatements.Query(statusSql), new Dictionary<string, BindValue>
            {
                ["OWN"] = new(BindDataType.Varchar2, obj.Owner),
                ["NAME"] = new(BindDataType.Varchar2, obj.Name),
            }, step.Token);
            status = _codec.ToText(value);
        }
        catch (Exception ex) when (IsCleanupFailure(ex))
        {
            status = null;
        }

        if (status is null)
        {
            Problem(run, t, $"트리거 {obj.Owner}.{obj.Name} 을 {(companion ? "만들었지만" : "되살렸지만")} 컴파일 상태를 확인하지 못했습니다. 컴파일 오류로 INVALID 이면 이 테이블의 DML 이 막힐 수 있으니 상태를 확인하세요.", companion);
            return;
        }

        if (string.Equals(status.Trim(), "INVALID", StringComparison.OrdinalIgnoreCase))
        {
            await DisableInvalidTriggerAsync(run, t, obj, kept, companion);
        }
    }

    private async Task DisableInvalidTriggerAsync(RunState run, TableState t, DisabledObject obj, PreservedDdl kept, bool companion = false)
    {
        // 만들어졌지만 INVALID 다. 켜진 채 두면 이 표의 DML 이 모두 막히므로(Oracle ORA-04098) 끈다. 트리거는 지우지 않고 남긴다(결정 78).
        var off = await TryRestoreAsync(run, _dialect.DisableTrigger(obj.Owner, obj.Name).Text, CleanupTimeout);
        var compile = ErrorNameNote(_dialect.TriggerCompileErrorName);
        if (!companion && off is { Status: ExecutionStatus.Succeeded } && kept.InvalidTriggers.Contains(obj))
        {
            // 지우기 전부터 INVALID 였다(TR1 위험 1): 다시 만들기가 만든 문제가 아니고 데이터 복사도 끝났으니 결과를 실패로 두지 않고 알린다.
            var before = $"트리거 {obj.Owner}.{obj.Name} 은 다시 만들기 전부터 컴파일 오류{compile}로 INVALID 였습니다. 그대로 다시 만들고 꺼 두었습니다"
                         + "(켜 두면 이 테이블의 DML 이 막힙니다). 고친 뒤 켜세요.";
            t.Note(before);
            run.Notices.Add($"{t.Name}: {before}");
            return;
        }

        var why = companion ? "원본에서 옮겨 만들었지만 대상에서 컴파일되지 않아" : "다시 만든 열 구조와 맞지 않아";
        Problem(run, t, off is { Status: ExecutionStatus.Succeeded }
            ? $"트리거 {obj.Owner}.{obj.Name} 은 {why} 컴파일 오류{compile}로 INVALID 입니다. 꺼 두었으니 고친 뒤 켜세요."
            : $"트리거 {obj.Owner}.{obj.Name} 은 컴파일 오류{compile}로 INVALID 이고 끄지도 못했습니다. 이 테이블의 DML 이 막힐 수 있으니 직접 고치거나 지우세요.", companion);
    }

    /// <summary>되살리기 문제 하나: 대상 쪽 되살리기면 실패(<see cref="RestoreFailed"/>), 새 표에 딸린 객체(SQ2)면 부분 실패 알림.</summary>
    private static void Problem(RunState run, TableState t, string message, bool companion)
    {
        if (!companion)
        {
            RestoreFailed(run, t, message);
            return;
        }

        t.Degrade(message);
        run.Notices.Add($"{t.Name}: {message}");
    }

    /// <summary>
    /// 새로 만든 표에 적재 뒤 PK·UK → 인덱스를 만든다(PF4a). PK·UK 를 만들지 못하면(적재한 행의 키가 겹침 등) 키 없는 표가 남으므로 결과를 실패로 두고 문장을 남긴다.
    /// 인덱스는 지금까지의 「적용하지 못한 문장」과 같이 알림만 남긴다.
    /// </summary>
    private async Task CreateKeysAfterLoadAsync(RunState run, TableState t)
    {
        run.Progress(t.Name, 0, null, PhaseRestore);
        foreach (var text in t.AfterLoadDdl)
        {
            if (!CreateTableDdl.IsKeyStatement(text))
            {
                await ApplyOrNoteAsync(run, t, text, "적재 뒤 인덱스를 만들지 못했습니다");
                continue;
            }

            var r = await TryRestoreAsync(run, text, LongCleanupTimeout);
            if (r is not { Status: ExecutionStatus.Succeeded })
            {
                RestoreFailed(run, t, $"적재 뒤 PK·UK 를 만들지 못했습니다({DescribeRestore(r)}). 키가 겹치는 행을 고친 뒤 직접 실행하세요: {text}");
            }
        }
    }

    /// <summary>실행 상태의 표에 해당하는 점검 계획(규칙 키로 찾는다). 없으면 null.</summary>
    private static CopyTablePlan? PlanOf(RunState run, TableState t)
        => run.Report.Order.FirstOrDefault(p => string.Equals(run.Key(p), t.Name, StringComparison.Ordinal));

    /// <summary>
    /// 새로 만든 표에 딸린 객체를 적재 뒤에 만든다(SQ2, 조정 결정 78): 함수 기반 인덱스 → 원본 트리거(적재 중 실행되지 않게 적재 뒤, 컴파일 오류면 남기고 끈다)
    /// → 원본 권한 → 작업 밖 부모 FK(부모 없는 행 등으로 실패하면 NOVALIDATE 로 바꾸지 않고 뺀다). 만들지 못한 것은 표 메시지·알림에 문장을 남기고 계속한다.
    /// </summary>
    private async Task CreateCompanionsAsync(RunState run, TableState t, CompanionDdl companions)
    {
        run.Progress(t.Name, 0, null, PhaseRestore);
        foreach (var text in companions.FunctionIndexes)
        {
            await ApplyOrNoteAsync(run, t, text, "함수 기반 인덱스를 만들지 못해 뺐습니다");
        }

        if (companions.Triggers.Count > 0)
        {
            await RestoreTriggersAsync(run, t, new PreservedDdl(companions.Triggers, [], []) { TriggerObjects = companions.TriggerObjects }, companion: true);
        }

        foreach (var text in companions.Grants)
        {
            await ApplyOrNoteAsync(run, t, text, "원본 권한을 붙이지 못했습니다(받는 사용자·롤이 대상에 없을 수 있습니다)");
        }

        foreach (var (_, text, _) in companions.OuterForeignKeys)
        {
            await ApplyOrNoteAsync(run, t, text, "작업 밖 부모 테이블을 참조하는 원본 FK 를 붙이지 못해 뺐습니다");
        }
    }

    /// <summary>
    /// 시험·IT 용: 받아 둔 트리거만 <paramref name="target"/> 에서 되살린다(<see cref="RestoreAsync"/> 의 트리거 단계와 같은 코드).
    /// 다른 계정이 없어 복사 전체를 못 돌리는 환경에서 INVALID 트리거 판정과 끄기를 실행기 경로로 보는 데 쓴다. 되살리지 못한 것이 있으면 <c>Failed</c>.
    /// </summary>
    internal async Task<(bool Failed, IReadOnlyList<string> Notices)> RestoreTriggersForTestAsync(ISession target, string owner, string table, PreservedDdl kept)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(kept);
        var job = new CopyJob
        {
            Id = "restore-triggers", Name = "restore-triggers", Source = new ConnectionRef("-", owner), Target = new ConnectionRef("-", owner),
            SourceOwner = owner, TargetOwner = owner, MaskSalt = "AA==",
        };
        var run = new RunState(new CopySessions(target, target), job, new PrecheckReport([], [], [], new Dictionary<string, long>()),
                               new ResolvedPeriod(null, null), new HashSet<string>(StringComparer.Ordinal), null);
        await RestoreTriggersAsync(run, new TableState(owner + "." + table, owner, table), kept);
        return (run.RestoreFailed, [.. run.Notices]);
    }

    /// <summary>
    /// 다시 만든 표의 원본 FK 하나. 실패하면 원문을 표 메시지·알림에 남기고(부분 실패) 계속한다. 부모 없는 행(ORA-02298)이면 NOVALIDATE 로 켠다.
    /// </summary>
    private async Task AttachJobForeignKeyAsync(RunState run, TableState t, string text, string? name)
    {
        run.Progress(t.Name, 0, null, PhaseRestore);
        var r = await TryRestoreAsync(run, text, LongCleanupTimeout);
        if (r is { Status: ExecutionStatus.Succeeded })
        {
            return;
        }

        var loose = _dialect.IsParentKeysNotFound(r?.Error) ? await TryRestoreAsync(run, _dialect.AddForeignKeyWithoutValidation(text), CleanupTimeout) : null;
        if (loose is not { Status: ExecutionStatus.Succeeded })
        {
            var message = $"원본 FK 를 만들지 못했습니다({DescribeRestore(loose ?? r)}). 직접 실행하세요: {text}";
            t.Degrade(message);
            run.Notices.Add($"{t.Name}: {message}");
            return;
        }

        var orphans = "수 모름";
        if (name is not null)
        {
            using var count = new CancellationTokenSource(LongCleanupTimeout);
            orphans = await OrphanCountAsync(run, new DisabledObject(DisabledKind.ForeignKey, t.Owner, t.TableName, name), count.Token);
        }

        run.Notices.Add($"{t.Name}: 원본 FK {name ?? "(서버 이름)"} 는 부모 없는 행 {orphans} 때문에 ENABLE NOVALIDATE 로 만들었습니다.");
    }

    /// <summary>참조 FK 하나를 다시 붙인다. 부모 없는 행(ORA-02298)일 때만 NOVALIDATE 로 켜고 행 수를 알린다(설계 8.2 의 FK 규칙).</summary>
    private async Task ReattachAsync(RunState run, TableState t, DisabledObject fk, string text)
    {
        run.Progress(fk.Table, 0, null, PhaseRestore);
        var r = await TryRestoreAsync(run, text, LongCleanupTimeout);
        if (r is { Status: ExecutionStatus.Succeeded })
        {
            return;
        }

        if (!_dialect.IsParentKeysNotFound(r?.Error))
        {
            RestoreFailed(run, t, $"이 테이블을 참조하던 FK {fk.Owner}.{fk.Name} 을(를) 되살리지 못했습니다({DescribeRestore(r)}). 직접 실행하세요: {text}");
            return;
        }

        var loose = await TryRestoreAsync(run, _dialect.AddForeignKeyWithoutValidation(text), CleanupTimeout);
        if (loose is not { Status: ExecutionStatus.Succeeded })
        {
            RestoreFailed(run, t, $"이 테이블을 참조하던 FK {fk.Owner}.{fk.Name} 을(를) 되살리지 못했습니다({DescribeRestore(loose)}). 직접 실행하세요: {text}");
            return;
        }

        using var count = new CancellationTokenSource(LongCleanupTimeout);
        var orphans = await OrphanCountAsync(run, fk, count.Token);
        run.Notices.Add($"FK {fk.Owner}.{fk.Name}: 부모 없는 행 {orphans} 때문에 ENABLE NOVALIDATE 로 되살렸습니다.");
    }

    /// <summary>되살리기 문장 하나. 예외(시간 초과 포함)는 가두고 null 을 돌려준다.</summary>
    private async Task<ExecutionResult?> TryRestoreAsync(RunState run, string text, TimeSpan timeout)
    {
        try
        {
            return await CleanupStatementAsync(run, CopyCommonStatements.RecreateDdl(text), timeout);
        }
        catch (Exception ex) when (IsCleanupFailure(ex))
        {
            run.Notices.Add("되살리기 문장을 보내지 못했습니다: " + SafeError(ex.Message));
            return null;
        }
    }

    private static string DescribeRestore(ExecutionResult? r) => r is null ? "보내지 못함" : Describe(r);

    /// <summary>되살리지 못함: 결과는 실패, 원문은 표 메시지(실행 기록)와 알림 모두에 남긴다.</summary>
    private static void RestoreFailed(RunState run, TableState table, string message)
    {
        run.RestoreFailed = true;
        table.Degrade(message);
        run.Notices.Add($"{table.Name}: {message}");
    }

    /// <summary>안내 글에 붙이는 서버 오류 이름 괄호(<c>(ORA-02449)</c>). 방언이 번호를 모르면(null) 붙이지 않는다.</summary>
    private static string ErrorNameNote(string? errorName) => errorName is null ? string.Empty : $"({errorName})";

    /// <summary>
    /// 다시 만들기를 한 표의 휴지통 안내와, 되살리지 않은 DDL 원문. 화면 알림과 실행 기록(표 메시지)에 함께 남긴다.
    /// 휴지통 이름(BIN$…)을 알면 그 이름으로 안내한다(같은 원래 이름이 휴지통에 여럿이어도 정확하다).
    /// </summary>
    private void NoteRecreated(RunState run, bool restored)
    {
        foreach (var t in run.Tables.Values.Where(t => t.Dropped))
        {
            var owner = t.Owner;
            var source = t.BinName is { } binName ? CopyCommonStatements.Qualified(owner, binName) : CopyCommonStatements.Qualified(owner, t.TableName);
            if (t.Flashbacked)
            {
                var back = "새 테이블을 만들지 못해 지운 옛 테이블을 휴지통에서 되살렸습니다. 옛 테이블과 데이터는 그대로이고 이 테이블은 복사하지 않았습니다"
                           + _dialect.FlashbackRestoreNote + ".";
                t.Note(back);
                run.Notices.Add($"{t.Name}: {back}");
            }
            else if (t.BinKnown && t.BinName is null)
            {
                const string Lost = "지운 옛 테이블이 휴지통에 남지 않았습니다(영구 삭제: 테이블스페이스가 휴지통을 지원하지 않거나 공간이 부족했습니다).";
                t.Degrade(Lost);
                run.Notices.Add($"{t.Name}: {Lost}");
            }
            else
            {
                var hint = t.Created
                    ? $"지운 옛 테이블은 휴지통에 있습니다. 옛 테이블을 보려면 FLASHBACK TABLE {source} TO BEFORE DROP RENAME TO {SqlIdentifier.QuoteAlways(t.TableName + "_OLD")}"
                      + " 로 다른 이름으로 되살리세요(Flashback 화면에서도 할 수 있습니다)."
                    : $"지운 테이블을 다시 만들지 못해 테이블이 없습니다. FLASHBACK TABLE {source} TO BEFORE DROP 으로 휴지통에서 되돌리세요"
                      + _dialect.FlashbackRestoreNote + ".";
                t.Note(hint);
                run.Notices.Add($"{t.Name}: {hint}");
            }

            if ((!t.Created || !restored) && t.Preserved is { } kept)
            {
                // 이 표의 원본 FK, 그리고 다른 다시 만들기 표가 받아 둔 「이 표가 자식인」 옛 FK 도 넣는다(휴지통에서 되돌려도 다른 표를 참조하는 FK 는 안 돌아온다).
                var asChild = run.Tables.Values.Where(o => o.Preserved is not null && !ReferenceEquals(o, t))
                    .SelectMany(o => o.Preserved!.ReferencingConstraints.Select((fk, i) => (fk, i, o.Preserved!))
                        .Where(x => CopyOwners.SameOwner(x.fk.Owner, owner) && x.fk.Table == t.TableName && x.i < x.Item3.ReferencingForeignKeys.Count)
                        .Select(x => x.Item3.ReferencingForeignKeys[x.i]));
                // 휴지통에서 되살린 옛 표는 트리거·권한이 함께 돌아온다: FK(떼어 낸 참조 FK, 이 표가 자식인 옛 FK)만 남는다.
                // 작업 안 FK 는 새로 만들 표의 원본 FK 라 옛 표에는 해당하지 않는다. Tibero 대상(TR1)은 함께 다시 만드는 자식의 FK 를 DROP 전에 떼었으므로
                // 되살린 옛 자식 표에도 그 FK 가 없다 — asChild 로 같은 문장이 남는다.
                var pending = (t.Flashbacked
                        ? kept.ReferencingForeignKeys.Concat(asChild)
                        : kept.Triggers.Concat(kept.Grants).Concat(kept.ReferencingForeignKeys)
                            .Concat(t.JobForeignKeys.Select(f => f.Ddl))
                            .Concat(t.Created ? [] : asChild))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (pending.Count > 0)
                {
                    var text = (t.Flashbacked
                                   ? "되살린 옛 테이블에 돌아오지 않는 FK(직접 실행하세요): "
                                   : t.Created
                                       ? "되살리지 않은 DDL(직접 실행하세요): "
                                       : "되살리지 않은 DDL(휴지통에서 되돌렸다면 트리거·권한은 이미 있으니 FK 만 직접 실행하세요): ")
                               + string.Join(" ; ", pending);
                    t.Note(text);
                    run.Notices.Add($"{t.Name}: {text}");
                }
            }
        }

        if (restored)
        {
            return;
        }

        // 만든 표에 딸린 객체(SQ2)·적재 뒤 PK·UK·인덱스(PF4a): 적재 뒤 만들기 전에 대상 트랜잭션을 끝내지 못했다.
        foreach (var t in run.Tables.Values.Where(t => t.Created && !t.Purged))
        {
            if (t.AfterLoadDdl.Count > 0)
            {
                var keys = "만들지 않은 PK·UK·인덱스(직접 실행하세요): " + string.Join(" ; ", t.AfterLoadDdl);
                t.Degrade(keys);
                run.Notices.Add($"{t.Name}: {keys}");
            }

            if (PlanOf(run, t) is { Companions.IsEmpty: false } plan)
            {
                var text = "만들지 않은 딸린 객체(직접 실행하세요): " + string.Join(" ; ", plan.Companions.Statements);
                t.Note(text);
                run.Notices.Add($"{t.Name}: {text}");
            }
        }

        // 이번에 만든 표(「없으면 만들기」)의 원본 FK: 적재 뒤 붙이기 전에 대상 트랜잭션을 끝내지 못했다.
        foreach (var t in run.Tables.Values.Where(t => t.CreatedNew && !t.Purged && t.JobForeignKeys.Count > 0))
        {
            var text = "붙이지 않은 원본 FK(직접 실행하세요): " + string.Join(" ; ", t.JobForeignKeys.Select(f => f.Ddl));
            t.Note(text);
            run.Notices.Add($"{t.Name}: {text}");
        }

        // 지우지 못한 표에서 떼어 낸 참조 FK: 되붙이지 못했으면(대상 트랜잭션을 끝내지 못함) 원문을 남긴다.
        foreach (var t in run.Tables.Values.Where(t => !t.Dropped && t.DetachedReferencing.Count > 0 && t.Preserved is not null))
        {
            var text = "떼어 낸 뒤 다시 붙이지 않은 참조 FK(직접 실행하세요): "
                       + string.Join(" ; ", t.DetachedReferencing.Select(i => t.Preserved!.ReferencingForeignKeys[i]));
            t.Note(text);
            run.Notices.Add($"{t.Name}: {text}");
        }
    }
}
