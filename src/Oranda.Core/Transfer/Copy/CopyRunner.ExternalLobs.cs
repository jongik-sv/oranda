using System.Globalization;
using Oranda.Core.Execution;
using Oranda.Core.Text;
using Oranda.Core.Transfer.Copy.ExternalLoad;

namespace Oranda.Core.Transfer.Copy;

/// <summary>
/// 외부 적재 도구 뒤 LOB 의 NULL·빈 값 바로잡기(<see cref="LobFix"/>·<see cref="FixLobNullsAsync"/>).
/// </summary>
public partial class CopyRunner
{
    /// <summary>LOB 값 하나(빈 값 또는 NULL): 열 이름·BLOB 인가·그 행의 키.</summary>
    private sealed record LobMark(string Column, bool Binary, Dictionary<string, string?> Key);

    /// <summary>
    /// 외부 도구로 넣은 LOB 의 NULL·빈 값 바로잡기 재료(결정 96). SQL*Loader 는 LOBFILE 이름 칸이 비어도(NULL) 빈 LOB 을 넣는다(win144 #183:
    /// 원본 NULL 이 대상 길이 0). 그래서 적재 뒤 원본 NULL 이 있던 열의 빈 LOB 을 NULL 로 돌리고, 원본이 정말 빈 값이던 행만 키로 빈 LOB 으로 되돌린다.
    /// </summary>
    private sealed class LobFix
    {
        /// <summary>키로 하나씩 고치는 값은 이만큼까지(넘으면 알림만).</summary>
        public const int MaxKeyed = 10_000;

        /// <summary>원본에 NULL 이 있던 LOB 열(이름 → BLOB 인가).</summary>
        public Dictionary<string, bool> NullColumns { get; } = new(StringComparer.Ordinal);

        /// <summary>원본 NULL 값(키). 테이블 전체·범위를 넣지 않았을 때(추가만 하기) 키로 고친다.</summary>
        public List<LobMark> Nulls { get; } = [];

        /// <summary>원본 빈 값(키).</summary>
        public List<LobMark> Empties { get; } = [];

        public bool NullsOverflow { get; private set; }

        public bool EmptiesOverflow { get; private set; }

        public void Note(IReadOnlyList<LoaderColumn> columns, object?[] portable, RowShape shape, object?[] masked)
        {
            Dictionary<string, string?>? key = null;
            for (var i = 0; i < columns.Count && i < portable.Length; i++)
            {
                var type = columns[i].TargetType.Trim().ToUpperInvariant();
                var binary = type.StartsWith("BLOB", StringComparison.Ordinal);
                if (!binary && !type.StartsWith("CLOB", StringComparison.Ordinal) && !type.StartsWith("NCLOB", StringComparison.Ordinal))
                {
                    continue;
                }

                if (portable[i] is null or DBNull)
                {
                    NullColumns[columns[i].Name] = binary;
                    if (Nulls.Count < MaxKeyed)
                    {
                        Nulls.Add(new LobMark(columns[i].Name, binary, key ??= shape.KeyOf(masked)));
                    }
                    else
                    {
                        NullsOverflow = true;
                    }
                }
                else if (portable[i] is byte[] { Length: 0 } or string { Length: 0 })
                {
                    if (Empties.Count < MaxKeyed)
                    {
                        Empties.Add(new LobMark(columns[i].Name, binary, key ??= shape.KeyOf(masked)));
                    }
                    else
                    {
                        EmptiesOverflow = true;
                    }
                }
            }
        }
    }

    /// <summary>
    /// LOB 의 NULL·빈 값 바로잡기(<see cref="LobFix"/>). 이번 적재가 채운 행만 고친다:
    /// 테이블 전체를 넣었으면(새 테이블·「모두 지우고 넣기」) 열마다 한 문장(길이 0 인 값을 NULL 로), 범위 지우고 넣기면 그 범위 조건으로,
    /// 그 밖(추가만 하기)은 키로 하나씩. 그 뒤 원본이 빈 값이던 행을 키로 <c>EMPTY_BLOB()</c>·<c>EMPTY_CLOB()</c> 로. 조건이 「지금 값이 틀린 행」이라 도구가 맞게 넣었으면 바뀌는 것이 없다.
    /// 키가 없거나 너무 많거나 실패하면 알림만(적재 결과는 그대로).
    /// </summary>
    private async Task FixLobNullsAsync(RunState run, CopyTablePlan plan, TableState table, RowShape shape, LobFix fix, CancellationToken ct)
    {
        if (fix.NullColumns.Count == 0 && fix.Empties.Count == 0)
        {
            return;
        }

        var target = CopyCommonStatements.Qualified(TargetOwnerOf(plan), plan.Rule.Table);
        var keyWhere = string.Join(" AND ", shape.KeyNames.Select((k, i) => $"{SqlIdentifier.QuoteAlways(k)} = :K{(i + 1).ToString(CultureInfo.InvariantCulture)}"));
        var hasKey = shape.KeyNames.Count > 0;
        var delete = run.Builder.TargetDelete(table.Name);
        var whole = CopyLoad.Fresh(plan) || (delete is not null && !delete.Sql.Contains(" WHERE ", StringComparison.Ordinal));
        var range = !whole && delete is not null ? delete.Sql[(delete.Sql.IndexOf(" WHERE ", StringComparison.Ordinal) + 7)..] : null;
        var changed = 0L;

        async Task<bool> Exec(string sql, IReadOnlyDictionary<string, BindValue> binds)
        {
            var stmt = new SqlStatement(sql, default, StatementKind.Dml) { Verb = "UPDATE" };
            var confirmed = new HashSet<string>(run.HistoryOptions.PreConfirmed ?? new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal) { sql };
            var r = await _execution.ExecuteAsync(run.Target, stmt, binds, run.HistoryOptions with { SkipHistory = true, PreConfirmed = confirmed }, ct);
            if (r.Status != ExecutionStatus.Succeeded)
            {
                run.Log($"LOB NULL·빈 값 바로잡기 실패: {Describe(r)}", CopyLogKind.Warning);
                run.Notices.Add($"{table.Name}: 외부 도구로 넣은 LOB 의 NULL·빈 값을 바로잡지 못했습니다(NULL 이 빈 LOB 으로 남았을 수 있음): {Describe(r)}");
                await ControlLoggedAsync(run, run.Target, CopyCommonStatements.Rollback(), ct, "LOB 바로잡기 취소");
                return false;
            }

            changed += r.RowsAffected ?? 0;
            return true;
        }

        // 1. 원본 NULL → 대상에 빈 LOB 으로 들어간 것을 NULL 로.
        foreach (var name in fix.NullColumns.Keys)
        {
            var column = SqlIdentifier.QuoteAlways(name);
            var wrong = $"{column} IS NOT NULL AND DBMS_LOB.GETLENGTH({column}) = 0";
            if (whole)
            {
                if (!await Exec($"UPDATE {target} SET {column} = NULL WHERE {wrong}", new Dictionary<string, BindValue>(StringComparer.Ordinal)))
                {
                    return;
                }
            }
            else if (range is not null)
            {
                if (!await Exec($"UPDATE {target} SET {column} = NULL WHERE ({range}) AND {wrong}", delete!.Binds))
                {
                    return;
                }
            }
            else if (!hasKey || fix.NullsOverflow)
            {
                run.Notices.Add($"{table.Name}: 열 {name} 의 NULL 이 외부 도구로 빈 LOB 으로 들어갔을 수 있습니다({(hasKey ? "값이 너무 많아" : "키가 없어")} 바로잡지 않았습니다).");
            }
            else
            {
                foreach (var mark in fix.Nulls.Where(m => string.Equals(m.Column, name, StringComparison.Ordinal)))
                {
                    if (!await Exec($"UPDATE {target} SET {column} = NULL WHERE {wrong} AND {keyWhere}", shape.KeyBinds(new FailedRow(table.Name, mark.Key, string.Empty))))
                    {
                        return;
                    }
                }
            }
        }

        // 2. 원본 빈 값 → 1 이 NULL 로 돌렸거나 도구가 NULL 로 넣은 것을 빈 LOB 으로.
        if (fix.Empties.Count > 0)
        {
            if (!hasKey || fix.EmptiesOverflow)
            {
                run.Notices.Add($"{table.Name}: 빈 LOB(EMPTY_BLOB·EMPTY_CLOB) 값이 NULL 로 남았을 수 있습니다({(hasKey ? "값이 너무 많아" : "키가 없어")} 되돌리지 않았습니다).");
            }
            else
            {
                foreach (var mark in fix.Empties)
                {
                    var column = SqlIdentifier.QuoteAlways(mark.Column);
                    var sql = $"UPDATE {target} SET {column} = {(mark.Binary ? "EMPTY_BLOB()" : "EMPTY_CLOB()")} WHERE {column} IS NULL AND {keyWhere}";
                    if (!await Exec(sql, shape.KeyBinds(new FailedRow(table.Name, mark.Key, string.Empty))))
                    {
                        return;
                    }
                }
            }
        }

        var commit = await ControlLoggedAsync(run, run.Target, CopyCommonStatements.Commit(), ct, "LOB NULL·빈 값 바로잡기 확정");
        if (commit.Status != ExecutionStatus.Succeeded)
        {
            run.Notices.Add($"{table.Name}: 외부 도구로 넣은 LOB 의 NULL·빈 값 바로잡기를 확정하지 못했습니다.");
            return;
        }

        run.Log($"LOB NULL·빈 값 바로잡기: NULL 열 {fix.NullColumns.Count.ToString("N0", CultureInfo.InvariantCulture)}개 · 빈 값 {fix.Empties.Count.ToString("N0", CultureInfo.InvariantCulture)}개 · 바꾼 행 {changed.ToString("N0", CultureInfo.InvariantCulture)}");
    }
}
