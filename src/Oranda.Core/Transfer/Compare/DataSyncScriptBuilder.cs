using System.Globalization;
using System.Text;
using Oranda.Core.Rollback;
using Oranda.Core.Rollback.Literals;
using Oranda.Core.Text;

namespace Oranda.Core.Transfer.Compare;

/// <summary>
/// 동기화 스크립트 옵션. <see cref="Insert"/> = 원본에만 있는 행, <see cref="Update"/> = 바뀐 행, <see cref="Delete"/> = 대상에만 있는 행.
/// <see cref="UseMerge"/> 면 넣기·고치기를 행마다 MERGE 하나로, 아니면 INSERT·UPDATE(바뀐 열만)로 쓴다.
/// </summary>
public sealed record DataSyncScriptOptions
{
    public const int DefaultStatementLimit = 100_000;

    public bool Insert { get; init; } = true;

    public bool Update { get; init; } = true;

    public bool Delete { get; init; }

    public bool UseMerge { get; init; } = true;

    /// <summary>문장 수 한도. 넘으면 만들지 않는다(편집기가 다루기 어려운 크기).</summary>
    public int StatementLimit { get; init; } = DefaultStatementLimit;

    /// <summary>머리 주석에 적을 원본·대상 이름(예: 접속 이름). null 이면 표 이름만.</summary>
    public string? SourceLabel { get; init; }

    public string? TargetLabel { get; init; }
}

/// <summary>만든 스크립트. <see cref="Statements"/> = 실행 문장 수, <see cref="Skipped"/> = 리터럴로 쓸 수 없어 주석으로 남긴 행 수.</summary>
public sealed record DataSyncScript(string Text, int Statements, int Skipped);

/// <summary>
/// 대상 표를 원본과 같게 만드는 스크립트(idea §2.2). 리터럴은 대상 방언(<see cref="IRollbackDialect.Literal"/>)으로 만들고, 순서는 DELETE → MERGE(또는 UPDATE → INSERT)다.
/// 실행하지 않는다: 부른 쪽이 새 편집기 탭에 열어 사용자가 검토하고 실행한다(운영 접속이면 그때 SAFE-03 확인). COMMIT 은 넣지 않는다.
/// LOB 열은 넣지 않는다(리터럴 한도). 리터럴로 쓸 수 없는 행은 빠뜨리지 않고 <c>-- 건너뜀</c> 주석으로 남긴다.
/// </summary>
public static class DataSyncScriptBuilder
{
    public static DataSyncScript Build(DataComparePlan plan, DataCompareResult result, IRollbackDialect targetDialect, DataSyncScriptOptions options)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(targetDialect);
        ArgumentNullException.ThrowIfNull(options);

        var planned = (options.Insert ? result.OnlyInSource.Count : 0) + (options.Update ? result.Changed.Count : 0) + (options.Delete ? result.OnlyInTarget.Count : 0);
        if (planned > options.StatementLimit)
        {
            throw new DataCompareException(
                $"스크립트 문장이 {planned.ToString("N0", CultureInfo.InvariantCulture)}개로 한도 {options.StatementLimit.ToString("N0", CultureInfo.InvariantCulture)}개를 넘습니다. "
                + "WHERE 조건으로 범위를 나눠 비교하거나, 많은 행은 데이터 복사로 옮기세요.");
        }

        var writer = new Writer(plan, targetDialect);
        var body = new StringBuilder();
        if (options.Delete)
        {
            foreach (var row in result.OnlyInTarget)
            {
                writer.Delete(body, row);
            }
        }

        if (options.UseMerge)
        {
            if (options.Update)
            {
                foreach (var row in result.Changed)
                {
                    writer.Merge(body, row, lobOnlyCheck: true);
                }
            }

            if (options.Insert)
            {
                foreach (var row in result.OnlyInSource)
                {
                    writer.Merge(body, row, lobOnlyCheck: false);
                }
            }
        }
        else
        {
            if (options.Update)
            {
                foreach (var row in result.Changed)
                {
                    writer.Update(body, row);
                }
            }

            if (options.Insert)
            {
                foreach (var row in result.OnlyInSource)
                {
                    writer.Insert(body, row);
                }
            }
        }

        var text = new StringBuilder();
        Header(text, plan, result, options, writer);
        text.Append(body);
        return new DataSyncScript(text.ToString(), writer.Statements, writer.Skipped);
    }

    private static void Header(StringBuilder sb, DataComparePlan plan, DataCompareResult result, DataSyncScriptOptions options, Writer writer)
    {
        var c = CultureInfo.InvariantCulture;
        sb.Append("-- 데이터 비교·동기화 스크립트 (Oranda)\n");
        sb.Append("-- 원본: ").Append(Name(plan.SourceTable)).Append(options.SourceLabel is { } s ? " @ " + s : string.Empty).Append('\n');
        sb.Append("-- 대상: ").Append(Name(plan.TargetTable)).Append(options.TargetLabel is { } t ? " @ " + t : string.Empty).Append('\n');
        sb.Append("-- 키: ").Append(string.Join(", ", plan.KeyNames)).Append('\n');
        sb.Append("-- 원본에만 있는 행 ").Append(result.OnlyInSource.Count.ToString("N0", c))
          .Append(options.Insert ? (options.UseMerge ? " (MERGE)" : " (INSERT)") : " (넣지 않음)").Append(", 바뀐 행 ").Append(result.Changed.Count.ToString("N0", c))
          .Append(options.Update ? (options.UseMerge ? " (MERGE)" : " (UPDATE)") : " (넣지 않음)").Append(", 대상에만 있는 행 ").Append(result.OnlyInTarget.Count.ToString("N0", c))
          .Append(options.Delete ? " (DELETE)" : " (넣지 않음)").Append('\n');
        sb.Append("-- 문장 ").Append(writer.Statements.ToString("N0", c)).Append('개');
        if (writer.Skipped > 0)
        {
            sb.Append(", 건너뛴 행 ").Append(writer.Skipped.ToString("N0", c)).Append("개(아래 「-- 건너뜀」 줄)");
        }

        sb.Append('\n');
        if (plan.HasLobColumns)
        {
            sb.Append("-- LOB 열(").Append(string.Join(", ", plan.Columns.Where(x => x.Mode == CompareMode.Lob).Select(x => x.Name)))
              .Append(")은 넣지 않았습니다. LOB 값이 다른 행은 데이터 복사로 옮기세요.\n");
        }

        sb.Append("-- 실행하기 전에 검토하세요. COMMIT 은 넣지 않았습니다.\n\n");
    }

    private static string Name(Oranda.Core.Metadata.DbObjectRef table) => table.Owner + "." + table.Name;

    /// <summary>문장 쓰기와 셈.</summary>
    private sealed class Writer(DataComparePlan plan, IRollbackDialect dialect)
    {
        private readonly string _table = SqlIdentifier.QuoteAlways(plan.TargetTable.Owner) + "." + SqlIdentifier.QuoteAlways(plan.TargetTable.Name);

        /// <summary>스크립트에 쓰는 열(LOB 제외).</summary>
        private readonly int[] _writable = [.. Enumerable.Range(0, plan.Columns.Count).Where(i => plan.Columns[i].Mode == CompareMode.Value)];

        public int Statements { get; private set; }

        public int Skipped { get; private set; }

        public void Delete(StringBuilder sb, DiffRow row)
        {
            var where = Where(row.Target!, out var reason);
            if (where is null)
            {
                Skip(sb, "DELETE", row.Target!, reason);
                return;
            }

            sb.Append("DELETE FROM ").Append(_table).Append(" WHERE ").Append(where).Append(";\n");
            Statements++;
        }

        public void Insert(StringBuilder sb, DiffRow row)
        {
            var values = Literals(row.Source!, _writable, out var reason);
            if (values is null)
            {
                Skip(sb, "INSERT", row.Source!, reason);
                return;
            }

            sb.Append("INSERT INTO ").Append(_table).Append(" (").Append(Names(_writable)).Append(") VALUES (").Append(string.Join(", ", values)).Append(");\n");
            Statements++;
        }

        public void Update(StringBuilder sb, DiffRow row)
        {
            var columns = row.ChangedColumns.Where(i => plan.Columns[i].Mode == CompareMode.Value && !plan.KeyIndexes.Contains(i)).ToArray();
            if (columns.Length == 0)
            {
                Skip(sb, "UPDATE", row.Source!, "LOB 열만 다름");
                return;
            }

            var values = Literals(row.Source!, columns, out var reason);
            var where = values is null ? null : Where(row.Source!, out reason);
            if (values is null || where is null)
            {
                Skip(sb, "UPDATE", row.Source!, reason);
                return;
            }

            sb.Append("UPDATE ").Append(_table).Append(" SET ")
              .Append(string.Join(", ", columns.Select((i, n) => SqlIdentifier.QuoteAlways(plan.Columns[i].Name) + " = " + values[n])))
              .Append(" WHERE ").Append(where).Append(";\n");
            Statements++;
        }

        public void Merge(StringBuilder sb, DiffRow row, bool lobOnlyCheck)
        {
            if (lobOnlyCheck && row.ChangedColumns.All(i => plan.Columns[i].Mode == CompareMode.Lob))
            {
                Skip(sb, "MERGE", row.Source!, "LOB 열만 다름");
                return;
            }

            var values = Literals(row.Source!, _writable, out var reason);
            if (values is null)
            {
                Skip(sb, "MERGE", row.Source!, reason);
                return;
            }

            var q = _writable.Select(i => SqlIdentifier.QuoteAlways(plan.Columns[i].Name)).ToArray();
            var updates = _writable.Select((i, n) => (i, n)).Where(x => !plan.KeyIndexes.Contains(x.i)).Select(x => $"t.{q[x.n]} = s.{q[x.n]}").ToList();
            sb.Append("MERGE INTO ").Append(_table).Append(" t USING (SELECT ")
              .Append(string.Join(", ", values.Select((v, n) => v + " AS " + q[n]))).Append(" FROM DUAL) s ON (")
              .Append(string.Join(" AND ", plan.KeyIndexes.Select(k => $"t.{SqlIdentifier.QuoteAlways(plan.Columns[k].Name)} = s.{SqlIdentifier.QuoteAlways(plan.Columns[k].Name)}")))
              .Append(')');
            if (updates.Count > 0)
            {
                sb.Append(" WHEN MATCHED THEN UPDATE SET ").Append(string.Join(", ", updates));
            }

            sb.Append(" WHEN NOT MATCHED THEN INSERT (").Append(string.Join(", ", q)).Append(") VALUES (")
              .Append(string.Join(", ", q.Select(x => "s." + x))).Append(");\n");
            Statements++;
        }

        private string? Where(object?[] values, out string? reason)
        {
            var parts = new List<string>();
            foreach (var k in plan.KeyIndexes)
            {
                var literal = dialect.Literal(plan.Columns[k].Target, values[k], out reason);
                if (literal is null)
                {
                    return null;
                }

                parts.Add(OracleFamilyLiterals.Predicate(SqlIdentifier.QuoteAlways(plan.Columns[k].Name), literal));
            }

            reason = null;
            return string.Join(" AND ", parts);
        }

        private string[]? Literals(object?[] values, int[] columns, out string? reason)
        {
            var result = new string[columns.Length];
            for (var n = 0; n < columns.Length; n++)
            {
                var column = plan.Columns[columns[n]];
                var literal = dialect.Literal(column.Target, values[columns[n]], out reason);
                if (literal is null)
                {
                    return null;
                }

                result[n] = literal;
            }

            reason = null;
            return result;
        }

        private string Names(IEnumerable<int> columns) => string.Join(", ", columns.Select(i => SqlIdentifier.QuoteAlways(plan.Columns[i].Name)));

        private void Skip(StringBuilder sb, string verb, object?[] values, string? reason)
        {
            var key = string.Join(", ", plan.KeyIndexes.Select(k => plan.Columns[k].Name + "=" + DataCompareValues.Display(plan.Columns[k], values[k])));
            sb.Append("-- 건너뜀(").Append(verb).Append("): ").Append(Comment(key)).Append(" — ").Append(Comment(reason ?? "리터럴로 쓸 수 없는 값")).Append('\n');
            Skipped++;
        }

        /// <summary>주석 한 줄에 들어가게 줄바꿈을 빈칸으로.</summary>
        private static string Comment(string text) => text.Replace('\r', ' ').Replace('\n', ' ');
    }
}
