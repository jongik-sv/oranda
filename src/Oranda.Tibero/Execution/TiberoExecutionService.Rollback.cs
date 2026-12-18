using Oranda.Core.Execution;
using Oranda.Core.Rollback;
using Oranda.Core.Rollback.Capture;
using Oranda.Core.Sessions;
using Oranda.Tibero.Rollback;
using Oranda.Tibero.Sessions;

namespace Oranda.Tibero.Execution;

/// <summary>
/// 실행 엔진의 되돌리기 지점 연결(설계 6.1·7.3·13.5): 캡처할 문장 고르기, 캡처 시작·마무리, 실패 뒤 마무리, 엔진이 더한 바인드 가리기.
/// </summary>
internal sealed partial class TiberoExecutionService
{
    /// <summary>정책 관문에서 받은 답까지 모은 되돌리기 준비(명령 잠금 안으로 넘긴다).</summary>
    internal sealed record RollbackPlan(RollbackRequest Request, ConfirmExtras Extras, ConfirmAnswer Answer);

    /// <summary>
    /// 되돌리기 엔진에 넘길 문장인가(설계 7.1·7.5, 판단은 Core <see cref="RollbackFlow"/>): 기록 방식이 <see cref="ChangeRecording.None"/> 이 아니고
    /// (읽기 전용 프로필·에이전트·데이터 복사는 None) 원장에 기록하는 쓰기 문장(DML·PL/SQL·분류 불확실). SQL*Plus 명령은 처리기로 간다.
    /// </summary>
    internal static bool ShouldCapture(ISession s, SqlStatement stmt, ExecutionOptions options) =>
        stmt.Kind != StatementKind.SqlPlus
        && RollbackFlow.IsRecordedWrite(stmt)
        && RollbackFlow.RecordingFor(s, options) != ChangeRecording.None;

    /// <summary>엔진 요청. 모양은 만든 쪽이 준 <see cref="SqlStatement.Dml"/>(그리드 편집), 없으면 분석기. 분석기 실패는 「모양 없음」.</summary>
    private RollbackRequest NewRollbackRequest(ISession s, SqlStatement stmt, IReadOnlyDictionary<string, BindValue> binds, ExecutionOptions options)
    {
        DmlShape? shape;
        try
        {
            shape = stmt.Dml ?? _analyzer.Analyze(stmt.Text);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            shape = null; // 분석기는 던지지 않는 계약이다. 그래도 던지면 원복 대상 밖으로 보고 실행은 막지 않는다.
        }

        return new RollbackRequest(s, stmt, binds, options) { Shape = shape };
    }

    /// <summary>
    /// 명령 잠금 안 시작 단계. 사용자 취소는 전파한다(사용자 문장을 보내지 않는다). 그 밖의 엔진 실패는 원복 없이 사용자 문장을 그대로 보낸다(null).
    /// </summary>
    private async Task<IStatementCapture?> BeginCaptureAsync(TiberoRollbackChannel channel, RollbackPlan plan, CancellationToken ct)
    {
        try
        {
            return await _capture.BeginAsync(plan.Request, plan.Extras, plan.Answer, channel, Dialect, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // 엔진 안 제한 시간: 사용자 취소가 아니므로 원복 없이 사용자 문장을 보낸다(엔진 실패와 같다)
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !TiberoErrorClassifier.IsDriverException(ex))
        {
            return null;
        }
    }

    private static readonly IReadOnlySet<string> EmptyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>캡처가 덧붙인 바인드 이름(<c>ORANDA_RID</c> 등): 보낸 바인드에는 있고 사용자 바인드에는 없는 것.</summary>
    internal static IReadOnlySet<string> AddedBindNames(IReadOnlyDictionary<string, BindValue> user, IReadOnlyDictionary<string, BindValue> sent)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in sent.Keys)
        {
            if (!user.ContainsKey(name))
            {
                names.Add(name);
            }
        }

        return names.Count == 0 ? EmptyNames : names;
    }

    /// <summary>결과에 싣는 OUT 값: 캡처가 덧붙인 내부 바인드는 뺀다(사용자에게는 사용자 문장의 OUT 값만, 설계 6.1). 엔진에는 다 넘긴다.</summary>
    internal static IReadOnlyDictionary<string, object?> WithoutAdded(Dictionary<string, object?> values, IReadOnlySet<string> added)
    {
        if (added.Count == 0)
        {
            return values;
        }

        var result = new Dictionary<string, object?>(values, StringComparer.OrdinalIgnoreCase);
        foreach (var name in added)
        {
            result.Remove(name);
        }

        return result;
    }

    /// <summary>사용자 문장 성공 뒤 마무리. 엔진은 던지지 않는 계약이고, 취소·실패가 와도 이미 성공한 사용자 문장 결과를 바꾸지 않는다.</summary>
    private static async Task<RollbackStatementSummary?> CompleteCaptureAsync(IStatementCapture capture, long? rows, IReadOnlyDictionary<string, object?> outValues,
                                                                             string? transactionId, CancellationToken ct)
    {
        try
        {
            return await capture.CompleteAsync(rows, outValues, transactionId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new RollbackStatementSummary(RollbackScriptState.Incomplete, NotCreatedReason.Failed, 0)
            {
                Warning = "원복 스크립트를 마무리하지 못했습니다: " + ex.Message,
            };
        }
    }

    /// <summary>
    /// 실패·취소 뒤. 사용자 문장이 끝나기 전이면 <see cref="IStatementCapture.AbandonAsync"/>(내부 저장점으로 되돌려 잠금을 푼다).
    /// 사용자 문장은 이미 끝났고 그 뒤 단계(OUT 값 읽기·트랜잭션 추적)가 실패했으면 되돌리지 않고 마무리한다 — 저장점으로 되돌리면 성공한 사용자 문장이 지워진다.
    /// 끊긴 세션은 보낼 수 없으므로 엔진에 실패만 알린다(엔진은 통로 오류를 삼킨다).
    /// </summary>
    private static async Task<RollbackStatementSummary?> FinishCaptureAfterFailureAsync(TiberoSession session, IStatementCapture? capture, bool executed,
                                                                                        long? rows, IReadOnlyDictionary<string, object?>? outValues,
                                                                                        string? transactionId, DbError? error)
    {
        if (capture is null)
        {
            return null;
        }

        if (executed)
        {
            return await CompleteCaptureAsync(capture, rows, outValues ?? new Dictionary<string, object?>(), transactionId, CancellationToken.None)
                .ConfigureAwait(false);
        }

        try
        {
            return await capture.AbandonAsync(error, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new RollbackStatementSummary(RollbackScriptState.NotCreated, NotCreatedReason.Failed, 0)
            {
                Warning = session.State is SessionState.Broken or SessionState.Closed
                    ? null
                    : "원복 스크립트용 잠금을 풀지 못했습니다: " + ex.Message,
            };
        }
    }
}
