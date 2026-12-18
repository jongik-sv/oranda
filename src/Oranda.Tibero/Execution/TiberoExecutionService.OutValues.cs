using System.Data.Common;
using Oranda.Core.Execution;
using Oranda.Tibero.Results;
using Oranda.Tibero.Sessions;

namespace Oranda.Tibero.Execution;

/// <summary>
/// 실행 엔진의 OUT 값 읽기(REF CURSOR 는 결과 집합으로 감싼다)와 취소 때 열린 커서 닫기.
/// </summary>
internal sealed partial class TiberoExecutionService
{
    /// <summary>
    /// OUT 값(R1b <see cref="TiberoValues.ReadOut"/>). REF CURSOR 리더는 결과 집합으로 감싸 <b>만드는 즉시</b> <paramref name="orphans"/> 에 올린다 —
    /// 뒤 OUT 값 읽기가 실패해도 앞 커서가 새지 않는다(잠금을 쥔 채라 여기서 결과 집합을 닫지 않는다: Dispose 가 잠금을 다시 잡는다).
    /// 감싸기 전 실패면 맨 리더는 잠금 아래에서 바로 닫는다. <see cref="TiberoResultSets.ReadOutValues"/> 와 같은 일을 하되 정리 순서를 지킨다.
    /// </summary>
    private static Dictionary<string, object?> ReadOutValues(TiberoSession session, IReadOnlyList<TiberoOutBind> outs, int pageSize, int lobFetchSize,
                                                             List<IAsyncDisposable> orphans)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (outs.Count == 0)
        {
            return values;
        }

        var driver = session.Driver ?? throw new InvalidOperationException("세션에 Tibero 드라이버 어댑터가 없어 OUT 값을 읽을 수 없습니다.");
        foreach (var o in outs)
        {
            var value = TiberoValues.ReadOut(driver, o.Parameter, o.Bind);
            if (value is DbDataReader cursor)
            {
                TiberoResultSet wrapped;
                try
                {
                    wrapped = TiberoResultSets.Create(session, null, cursor, pageSize, lobFetchSize);
                }
                catch
                {
                    cursor.Dispose();
                    throw;
                }

                orphans.Add(wrapped);
                value = wrapped;
            }

            values[o.Name] = value;
        }

        return values;
    }

    /// <summary>취소로 OUT 값을 못 읽은 채 끝날 때, 서버가 연 REF CURSOR 리더만 꺼내 닫는다(잠금 아래, 맨 리더라 안전). 실패는 삼킨다.</summary>
    private static async Task CloseCursorOutsAsync(TiberoSession session, IReadOnlyList<TiberoOutBind> outs)
    {
        if (session.Driver is not { } driver)
        {
            return;
        }

        foreach (var o in outs.Where(o => o.Bind.Type == BindDataType.RefCursor))
        {
            try
            {
                if (TiberoValues.ReadOut(driver, o.Parameter, o.Bind) is DbDataReader cursor)
                {
                    await SafeDisposeAsync(cursor).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException or InvalidCastException
                                           || TiberoErrorClassifier.IsDriverException(ex))
            {
                // 닫지 못한 커서는 명령 Dispose 가 정리한다(드라이버). 취소 결과를 덮지 않는다.
            }
        }
    }
}
