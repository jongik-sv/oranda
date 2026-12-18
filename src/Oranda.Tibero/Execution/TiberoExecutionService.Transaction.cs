using Oranda.Core.Execution;
using Oranda.Core.Rollback.Capture;
using Oranda.Core.Sessions;
using Oranda.Tibero.Rollback;
using Oranda.Tibero.Sessions;

namespace Oranda.Tibero.Execution;

/// <summary>
/// 실행 엔진의 트랜잭션 추적: 트랜잭션을 끝내는 문장 앞뒤 처리, <c>DBMS_TRANSACTION.LOCAL_TRANSACTION_ID</c> 로 미커밋 상태 갱신, 실패 뒤 추적.
/// </summary>
internal sealed partial class TiberoExecutionService
{
    /// <summary>
    /// 커밋으로 끝낼 수 있는 문장(<see cref="RollbackFlow.CanEndTransaction"/>: COMMIT·DDL·PL/SQL·불확실) 앞에서 원장의 열린 묶음을 저장한다(7.4).
    /// 읽기 전용 프로필은 기록이 없어 부르지 않는다. 사용자 취소만 전파하고 원장 실패는 삼킨다(<see cref="TiberoRollbackHooks.BeforeEndAsync"/>).
    /// </summary>
    private static Task BeforeEndAsync(TiberoSession session, SqlStatement stmt, CancellationToken ct) =>
        session.Profile.ReadOnly || !RollbackFlow.CanEndTransaction(stmt) ? Task.CompletedTask : session.Rollback.BeforeEndAsync(session, ct);

    /// <summary>
    /// 보낸 문장 뒤의 트랜잭션 끝(설계 7.3, 판단은 <see cref="RollbackFlow"/>): 사용자 저장점은 원장에 표시하고, 끝이면 세션 훅
    /// (<see cref="TiberoRollbackHooks.EndAsync"/>: 모름이면 판정, 커밋·모름이면 커밋 시점, 원장 끝, 알림)에 넘긴다. 명령 잠금을 쥔 채 부른다.
    /// 끊긴·닫힌 세션은 하지 않고 거짓을 돌려준다 — 끊김 범위(<see cref="TiberoSession.BeginEndScope"/>)나 세션 끊김 처리가 알린다.
    /// </summary>
    /// <returns>판단을 마쳤다(끝을 알렸거나 끝이 아니다)</returns>
    private static async Task<bool> EndTransactionAsync(TiberoSession session, SqlStatement stmt, bool succeeded, bool pendingBefore, bool pendingAfter)
    {
        if (session.Profile.ReadOnly)
        {
            return true;
        }

        if (session.State is SessionState.Broken or SessionState.Closed)
        {
            return false;
        }

        try
        {
            if (RollbackFlow.SavepointMarked(stmt, succeeded, Dialect.SavepointName) is { } savepoint)
            {
                session.Rollback.Ledger.MarkSavepoint(session.Id, savepoint);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 저장점 표시 실패는 문장 결과를 바꾸지 않는다.
        }

        // 열린 묶음 여부는 이 문장의 기록(Complete) 뒤에 읽는다: 미커밋이 없던 세션의 블록 안 COMMIT 도 그 묶음의 끝으로 판정된다(RollbackFlow 6인자 판).
        var hasOpenGroup = session.Rollback.Ledger.Open(session.Id) is not null;
        if (RollbackFlow.EndAfter(session.Id, stmt, succeeded, pendingBefore, pendingAfter, hasOpenGroup) is { } ended)
        {
            await session.Rollback.EndAsync(session, ended.Kind, ended.Source, ended.Savepoint).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary><c>DBMS_TRANSACTION.LOCAL_TRANSACTION_ID</c> 로 미커밋 상태를 갱신한다. 읽기 전용 프로필은 늘 false. 명령 잠금을 쥔 채 부른다.</summary>
    internal static async Task<bool> TrackTransactionAsync(TiberoSession session, SqlStatement stmt, StatementKind kind, CancellationToken ct) =>
        (await TrackTransactionIdAsync(session, stmt, kind, ct).ConfigureAwait(false)).Pending;

    /// <summary><see cref="TrackTransactionAsync"/> + 읽은 트랜잭션 id(<c>usn.slot.sqn</c>, 없거나 읽지 않았으면 null). 되돌리기 원장이 묶음에 남긴다(설계 7.1).</summary>
    internal static async Task<(bool Pending, string? TransactionId)> TrackTransactionIdAsync(TiberoSession session, SqlStatement stmt, StatementKind kind,
                                                                                            CancellationToken ct)
    {
        if (session.Profile.ReadOnly)
        {
            session.SetPending(false);
            return (false, null);
        }

        if (IsPlainQuery(stmt, kind))
        {
            return (session.HasPendingTransaction, null);
        }

        var cmd = session.CreateCommand(TransactionIdSql);
        await using (cmd.ConfigureAwait(false))
        {
            var id = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            // 드라이버 NULL 은 DBNull 이 아니라 IsNull 인 공급자 값일 수 있다(실측 3장) → 어댑터로 판정한다.
            var pending = session.Driver is { } driver ? !driver.IsProviderNull(id) : id is not null and not DBNull;
            session.SetPending(pending);
            var text = pending ? Convert.ToString(session.Driver is { } d ? d.ConvertProviderValue(id).Value : id, System.Globalization.CultureInfo.InvariantCulture) : null;
            return (pending, text);
        }
    }

    internal static async Task<bool> SafeTrackAfterFailureAsync(TiberoSession session, SqlStatement stmt, StatementKind kind)
    {
        if (session.State is SessionState.Broken or SessionState.Closed)
        {
            return false;
        }

        try
        {
            return await TrackTransactionAsync(session, stmt, kind == StatementKind.Query ? StatementKind.Dml : kind, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (TiberoErrorClassifier.IsDriverException(ex))
        {
            session.ReportFailure(ex);
            return session.HasPendingTransaction;
        }
    }
}
