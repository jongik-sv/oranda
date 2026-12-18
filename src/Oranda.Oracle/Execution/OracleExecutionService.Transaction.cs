using Oracle.ManagedDataAccess.Client;
using Oranda.Core.Execution;
using Oranda.Core.Sessions;
using Oranda.Oracle.Sessions;
using EndScope = Oranda.Oracle.Sessions.OracleSession.EndScope;

namespace Oranda.Oracle.Execution;

/// <summary>
/// 실행 엔진의 트랜잭션 추적: <c>DBMS_TRANSACTION.LOCAL_TRANSACTION_ID</c> 로 미커밋 상태 갱신, 실패·취소한 문장 뒤의 트랜잭션 끝(7.3).
/// </summary>
internal sealed partial class OracleExecutionService
{
    /// <summary>DBMS_TRANSACTION.LOCAL_TRANSACTION_ID 로 미커밋 상태를 갱신한다. 읽기 전용 프로필은 늘 false.</summary>
    internal static async Task<bool> TrackTransactionAsync(OracleSession session, SqlStatement stmt, StatementKind kind, CancellationToken ct) =>
        (await TrackTransactionIdAsync(session, stmt, kind, ct)).Pending;

    /// <summary><see cref="TrackTransactionAsync"/> 와 같고, 읽은 트랜잭션 id(<c>usn.slot.sqn</c>, 없으면 null)도 돌려준다(원장 묶음, 설계 7.1).</summary>
    internal static async Task<(bool Pending, string? TransactionId)> TrackTransactionIdAsync(OracleSession session, SqlStatement stmt,
                                                                                          StatementKind kind, CancellationToken ct)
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

        await using var cmd = session.Connection.CreateCommand();
        cmd.CommandText = "SELECT DBMS_TRANSACTION.LOCAL_TRANSACTION_ID FROM dual";
        var id = OracleValues.ToText(await cmd.ExecuteScalarAsync(ct));
        var pending = id is not null;
        session.SetPending(pending);
        return (pending, id);
    }

    /// <summary>
    /// 실패·취소한 문장 뒤의 트랜잭션 끝(실패한 DDL 앞 암시적 커밋 등, 7.3). 드라이버로 보내지 않았거나 이미 따진 문장은 건너뛴다.
    /// 드라이버에서 끝난 뒤의 실패(OUT 값 읽기 등)는 성공한 문장으로 따진다(COMMIT·ROLLBACK TO·SAVEPOINT 가 제 종류대로 남게).
    /// 끝 알림 범위가 없는 문장(DML 등)이 끊기면 세션이 이미 끊김 끝을 알렸으므로 다시 알리지 않는다.
    /// </summary>
    private static async Task EndAfterFailureAsync(OracleSession session, SqlStatement stmt, bool due, bool executed, bool pendingBefore,
                                                   bool pendingAfter, EndScope? scope)
    {
        if (!due || (scope is null && session.State is SessionState.Broken or SessionState.Closed))
        {
            return;
        }

        await AfterStatementAsync(session, stmt, succeeded: executed, pendingBefore, pendingAfter);
        scope?.Reported();
    }

    internal static async Task<bool> SafeTrackAfterFailureAsync(OracleSession session, SqlStatement stmt, StatementKind kind)
    {
        if (session.State is SessionState.Broken or SessionState.Closed)
        {
            return false;
        }

        try
        {
            return await TrackTransactionAsync(session, stmt, kind == StatementKind.Query ? StatementKind.Dml : kind, CancellationToken.None);
        }
        catch (OracleException ex)
        {
            session.ReportFailure(ex);
            return session.HasPendingTransaction;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            return session.HasPendingTransaction; // 연결이 닫혔다: 마지막으로 안 상태
        }
    }
}
