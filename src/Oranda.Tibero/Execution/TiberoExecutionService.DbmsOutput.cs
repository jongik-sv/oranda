using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Tibero.Results;
using Oranda.Tibero.Sessions;

namespace Oranda.Tibero.Execution;

/// <summary>
/// 실행 엔진의 DBMS_OUTPUT 수거.
/// </summary>
internal sealed partial class TiberoExecutionService
{
    /// <summary>
    /// 서버의 DBMS_OUTPUT 버퍼를 거두고 <see cref="DbmsOutputReceived"/> 를 낸다(명령 잠금을 쥔 채 부른다). 거두기는 결과를 깨지 않는다:
    /// 오류는 삼키고(끊김이면 세션에 알린다) 그때까지 거둔 줄만 돌려준다. 묶음 하나는 취소하지 않는다(GET_LINES 로 비운 줄을 잃지 않게) —
    /// <paramref name="ct"/> 는 묶음 <b>사이</b>에서만 본다: 출력이 아주 많을 때 취소하면 거둔 데까지 내고 나머지는 버퍼에 남는다.
    /// </summary>
    private async Task<IReadOnlyList<string>> SafeCollectAsync(TiberoSession session, SessionRuntime runtime, CancellationToken ct = default)
    {
        if (!DbmsOutputEnabled || !runtime.Prepared)
        {
            return [];
        }

        var lines = new List<string>();
        try
        {
            await CollectBatchesAsync(session, lines, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (TiberoErrorClassifier.IsDriverException(ex))
        {
            session.ReportFailure(ex);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException or FormatException or InvalidCastException
                                       or NullReferenceException)
        {
            // 거두기 실패(바인드·값 읽기)는 문장 결과에 영향이 없다. 거둔 데까지만 낸다.
            // NullReferenceException = 드라이버 안 CLOB 읽기(로케이터가 빈 경우, win144 #20 실측) — 드라이버 예외 형식이 아니라 따로 받는다.
        }

        if (lines.Count > 0)
        {
            _events.Publish(new DbmsOutputReceived(session.Id, lines));
        }

        return lines;
    }

    /// <summary>한 번에 <see cref="TiberoDbmsOutput.Batch"/> 줄씩, 돌려받은 줄 수가 그보다 적을 때까지 거둔다. 묶음마다 새 명령(OUT 값이 남지 않게).</summary>
    private static async Task CollectBatchesAsync(TiberoSession session, List<string> lines, CancellationToken ct)
    {
        var driver = session.Driver ?? throw new InvalidOperationException("세션에 Tibero 드라이버 어댑터가 없어 DBMS_OUTPUT 을 거둘 수 없습니다.");
        var maxBind = new BindValue(BindDataType.Number, (decimal)TiberoDbmsOutput.Batch);
        var countBind = new BindValue(BindDataType.Number, null, BindDirection.Out);
        var packedBind = new BindValue(BindDataType.Clob, null, BindDirection.Out);

        while (true)
        {
            var cmd = session.CreateCommand(TiberoDbmsOutput.CollectBlock);
            int count;
            await using (cmd.ConfigureAwait(false))
            {
                cmd.Parameters.Add(TiberoBindBuilder.Create(driver, cmd, "max", maxBind));
                var pCount = TiberoBindBuilder.Create(driver, cmd, "n", countBind);
                cmd.Parameters.Add(pCount);
                var pPacked = TiberoBindBuilder.Create(driver, cmd, "r", packedBind);
                cmd.Parameters.Add(pPacked);

                await cmd.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);

                // 묶음 글자를 먼저 읽는다: GET_LINES 가 이미 버퍼를 비웠으니 줄 수 읽기가 실패해도 이 묶음의 줄은 남긴다.
                var batch = TiberoDbmsOutput.Decode(TiberoValues.ReadOut(driver, pPacked, packedBind) as string);
                lines.AddRange(batch);

                // 줄 수를 못 읽으면(NULL·알 수 없는 값) 풀어낸 줄 수로 판단한다 — 0 으로 보면 꽉 찬 묶음 뒤에서 멈춰 나머지가 다음 문장으로 간다.
                count = ToCount(TiberoValues.ReadOut(driver, pCount, countBind)) ?? batch.Count;
            }

            if (count < TiberoDbmsOutput.Batch || ct.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>OUT 로 받은 줄 수(NUMBER → decimal 또는 글자, 결정40). NULL·알 수 없는 값은 null.</summary>
    private static int? ToCount(object? value) => value switch
    {
        decimal d => (int)d,
        int i => i,
        long l => (int)l,
        string s when decimal.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) => (int)d,
        _ => null,
    };
}
