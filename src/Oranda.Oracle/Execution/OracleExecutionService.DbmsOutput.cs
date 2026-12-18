using Oracle.ManagedDataAccess.Client;
using Oranda.Core.Events;
using Oranda.Oracle.Sessions;

namespace Oranda.Oracle.Execution;

/// <summary>
/// 실행 엔진의 DBMS_OUTPUT 수거(<c>DBMS_OUTPUT.GET_LINES</c>).
/// </summary>
internal sealed partial class OracleExecutionService
{
    /// <summary>DBMS_OUTPUT.GET_LINES 로 한 번에 거둔다(최대 1,000줄씩 반복).</summary>
    private async Task<IReadOnlyList<string>> CollectDbmsOutputAsync(OracleSession session, SessionRuntime runtime, CancellationToken ct)
    {
        if (!DbmsOutputEnabled || !runtime.Prepared)
        {
            return [];
        }

        const int batch = 1000;
        var lines = new List<string>();
        await using var cmd = session.Connection.CreateCommand();
        cmd.BindByName = true;
        cmd.CommandText = "BEGIN DBMS_OUTPUT.GET_LINES(:lines, :n); END;";
        var pLines = cmd.Parameters.Add("lines", OracleDbType.Varchar2, System.Data.ParameterDirection.Output);
        pLines.CollectionType = OracleCollectionType.PLSQLAssociativeArray;
        pLines.Size = batch;
        pLines.ArrayBindSize = Enumerable.Repeat(32767, batch).ToArray();
        var pCount = cmd.Parameters.Add("n", OracleDbType.Int32, batch, System.Data.ParameterDirection.InputOutput);

        while (true)
        {
            pCount.Value = batch;
            await cmd.ExecuteNonQueryAsync(ct);
            var count = OracleValues.ToInt(pCount.Value);
            if (count > 0 && pLines.Value is Array arr)
            {
                for (var i = 0; i < count && i < arr.Length; i++)
                {
                    lines.Add(OracleValues.ToText(arr.GetValue(i)) ?? string.Empty);
                }
            }

            if (count < batch)
            {
                break;
            }
        }

        if (lines.Count > 0)
        {
            _events.Publish(new DbmsOutputReceived(session.Id, lines));
        }

        return lines;
    }

    private async Task<IReadOnlyList<string>> SafeCollectAsync(OracleSession session, SessionRuntime runtime)
    {
        try
        {
            return await CollectDbmsOutputAsync(session, runtime, CancellationToken.None);
        }
        catch (OracleException)
        {
            return [];
        }
    }
}
