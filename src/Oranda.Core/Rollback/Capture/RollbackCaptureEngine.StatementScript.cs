using System.Globalization;
using Oranda.Core.Rollback.Literals;

namespace Oranda.Core.Rollback.Capture;

public sealed partial class RollbackCaptureEngine
{
    /// <summary>문장 하나의 캡처 중 원복 스크립트 만들기: UPDATE·DELETE·INSERT 마다 되돌리는 문장과 확인 조회, 리터럴·키.</summary>
    private sealed partial class StatementCapture
    {
        private string? Lit(RollbackColumn column, object? value)
        {
            var literal = _dialect.Literal(column, value, out var why);
            if (literal is null && why is not null && !_incomplete.Contains(why))
            {
                _incomplete.Add(why);
            }

            return literal;
        }

        private async Task BuildUpdateAsync(long? rowsAffected, List<RollbackStep> steps, List<RollbackProbe> probes, List<string> touched,
                                            CancellationToken ct)
        {
            CheckCounts(rowsAffected);
            var shape = _shape!;
            var allSet = shape.SetColumns.Select(n => Find(n)!).Distinct().ToList();
            var keyColumns = Table.KeyColumns.Select(n => Find(n)!).ToList();
            var pkChanged = keyColumns.Any(allSet.Contains);
            var usePk = keyColumns.Count > 0 && !pkChanged;
            // 큰 열은 NULL 여부만 읽으므로 값이 바뀌어도 같게 보이고 리터럴로 되돌릴 수도 없다(6.3). 그 열은 되돌리지 않고 불완전으로 알린다.
            var setColumns = allSet.Where(c => c.Kind != RollbackValueKind.Large).ToList();
            if (allSet.Count != setColumns.Count)
            {
                _incomplete.Add($"큰 열({string.Join(", ", allSet.Except(setColumns).Select(c => c.Name))})은 되돌리지 않음");
            }
            var index = _readColumns.Select((c, i) => (c, i)).ToDictionary(x => x.c, x => x.i + 1);
            var rowIds = _locked.Select(r => Convert.ToString(r[0], CultureInfo.InvariantCulture)!).ToList();
            if (!usePk)
            {
                touched.AddRange(rowIds); // ROWID 로 찾는 원복(RD-13 겹침 검사)
            }

            var after = await ReadAfterAsync(rowIds, _readColumns, ct).ConfigureAwait(false);
            var missing = 0;
            var table = RollbackSql.Table(Table.Table);
            foreach (var before in _locked)
            {
                var rowId = Convert.ToString(before[0], CultureInfo.InvariantCulture)!;
                if (!after.TryGetValue(rowId, out var now))
                {
                    missing++;
                    continue;
                }

                if (setColumns.Count == 0 || setColumns.All(c => Equals(before[index[c]], now[index[c]])))
                {
                    continue; // 바뀐 것이 없다(6.3)
                }

                var sets = new List<string>();
                var afterPreds = new List<string>();
                var beforePreds = new List<string>();
                var ok = true;
                foreach (var c in setColumns)
                {
                    var old = Lit(c, before[index[c]]);
                    var cur = Lit(c, now[index[c]]);
                    if (old is null || cur is null)
                    {
                        ok = false;
                        break;
                    }

                    sets.Add(RollbackSql.Ident(c.Name) + " = " + old);
                    afterPreds.Add(OracleFamilyLiterals.Predicate(RollbackSql.Ident(c.Name), cur));
                    beforePreds.Add(OracleFamilyLiterals.Predicate(RollbackSql.Ident(c.Name), old));
                }

                var key = ok ? Key(usePk, keyColumns, index, now, rowId) : null;
                if (key is null)
                {
                    continue;
                }

                steps.Add(new RollbackStep($"UPDATE {table} SET {string.Join(", ", sets)} WHERE {key} AND {string.Join(" AND ", afterPreds)}"));
                if (probes.Count < MaxProbes)
                {
                    probes.Add(new RollbackProbe($"SELECT COUNT(*) FROM {table} WHERE {key} AND {string.Join(" AND ", afterPreds)}",
                                                 $"SELECT COUNT(*) FROM {table} WHERE {key} AND {string.Join(" AND ", beforePreds)}"));
                }
            }

            if (missing > 0)
            {
                _incomplete.Add($"실행 직후 값을 읽지 못한 행 {missing:N0}개(행 이동)");
            }
        }

        private void BuildDelete(long? rowsAffected, List<RollbackStep> steps, List<RollbackProbe> probes, List<string> touched)
        {
            CheckCounts(rowsAffected);
            var keyColumns = Table.KeyColumns.Select(n => Find(n)!).ToList();
            var index = _readColumns.Select((c, i) => (c, i)).ToDictionary(x => x.c, x => x.i + 1);
            var table = RollbackSql.Table(Table.Table);
            var names = string.Join(", ", _readColumns.Select(c => RollbackSql.Ident(c.Name)));
            var identity = _readColumns.FirstOrDefault(c => c.IsIdentity);
            var note = identity is null ? null : $"불완전: ID 열 {identity.Name}(GENERATED ALWAYS 면 ORA-32795 로 넣을 수 없음)";
            if (identity is not null)
            {
                _incomplete.Add($"ID 열({identity.Name})");
            }

            var largeSkipped = 0;
            foreach (var row in _locked)
            {
                var rowId = Convert.ToString(row[0], CultureInfo.InvariantCulture)!;
                touched.Add(rowId); // 되살린 행은 ROWID 가 바뀐다: 같은 묶음의 앞 문장이 ROWID 로 찾으면 못 찾는다(RD-13)

                var values = new List<string>();
                var ok = true;
                foreach (var c in _readColumns)
                {
                    var v = row[index[c]];
                    if (c.Kind == RollbackValueKind.Large)
                    {
                        // 읽는 식은 NULL 이면 1. 값이 있는 큰 열은 리터럴로 담을 수 없다(RD-12, 행 단위).
                        if (v is null or DBNull || Convert.ToInt64(v, CultureInfo.InvariantCulture) != 1)
                        {
                            ok = false;
                            largeSkipped++;
                            break;
                        }

                        values.Add("NULL");
                        continue;
                    }

                    if (Lit(c, v) is not { } literal)
                    {
                        ok = false;
                        break;
                    }

                    values.Add(literal);
                }

                if (!ok)
                {
                    continue; // 이유는 큰 열이면 아래에서, 리터럴 실패면 Lit 이 _incomplete 에 남겼다
                }

                steps.Add(new RollbackStep($"INSERT INTO {table} ({names}) VALUES ({string.Join(", ", values)})") { Note = note });
                if (probes.Count < MaxProbes && Key(keyColumns.Count > 0, keyColumns, index, row, rowId) is { } key)
                {
                    probes.Add(new RollbackProbe($"SELECT CASE WHEN COUNT(*) = 0 THEN 1 ELSE 0 END FROM {table} WHERE {key}",
                                                 $"SELECT COUNT(*) FROM {table} WHERE {key}"));
                }
            }

            if (largeSkipped > 0 && !_incomplete.Any(r => r.StartsWith("큰 열", StringComparison.Ordinal)))
            {
                _incomplete.Add($"큰 열 값이 있는 행 {largeSkipped:N0}개");
            }
        }

        private async Task BuildInsertAsync(IReadOnlyDictionary<string, object?> outValues, List<RollbackStep> steps, List<RollbackProbe> probes,
                                            List<string> touched, CancellationToken ct)
        {
            if (!ReturningAppended)
            {
                return; // 이유는 이미 _incomplete 에 있다
            }

            var rowId = outValues.FirstOrDefault(kv => string.Equals(kv.Key, ReturningBind, StringComparison.OrdinalIgnoreCase)).Value is { } v and not DBNull
                ? Convert.ToString(v, CultureInfo.InvariantCulture)
                : null;
            if (string.IsNullOrEmpty(rowId))
            {
                _incomplete.Add("넣은 행의 ROWID 를 받지 못함");
                return;
            }

            var columns = Table.Columns.Where(c => !c.IsVirtual).ToList();
            var after = await ReadAfterAsync([rowId], columns, ct).ConfigureAwait(false);
            if (!after.TryGetValue(rowId, out var row))
            {
                _incomplete.Add("넣은 행을 읽지 못함");
                return;
            }

            var table = RollbackSql.Table(Table.Table);
            var keyNames = new HashSet<string>(Table.KeyColumns, StringComparer.Ordinal);
            var preds = new List<string>();
            var lossy = false;
            for (var i = 0; i < columns.Count; i++)
            {
                var c = columns[i];
                if (c.Kind == RollbackValueKind.Large)
                {
                    // 큰 열은 값으로 견주지 않는다(6.3). NULL 이면 IS NULL 만 넣고, 값이 있으면 이 원복 문장의 반대 문장(RD-8)이 그 값을 잃으므로 만들지 않게 표시한다.
                    if (row[i + 1] is { } flag and not DBNull && Convert.ToInt64(flag, CultureInfo.InvariantCulture) == 1)
                    {
                        preds.Add(RollbackSql.Ident(c.Name) + " IS NULL");
                    }
                    else
                    {
                        lossy = true;
                    }

                    continue;
                }

                var literal = _dialect.Literal(c, row[i + 1], out var why);
                if (literal is null)
                {
                    if (keyNames.Contains(c.Name) || keyNames.Count == 0)
                    {
                        // 키 값이 없거나(PK 없는 표에서 조건이 빠지면 ROWNUM = 1 이 다른 행을 지울 수 있다) 만들 수 없다.
                        _incomplete.Add(why ?? "값을 리터럴로 쓸 수 없음");
                        return;
                    }

                    // PK 로 행을 찾으므로 지우는 데는 지장이 없지만, 그 열을 남이 바꿨는지는 보지 못한다.
                    _incomplete.Add(why ?? $"값을 리터럴로 쓸 수 없음({c.Name})");
                    continue;
                }

                preds.Add(OracleFamilyLiterals.Predicate(RollbackSql.Ident(c.Name), literal));
            }

            if (keyNames.Count == 0)
            {
                preds.Add("ROWNUM = 1"); // RD-1: PK 없는 표에서 같은 값의 다른 행을 함께 지우지 않는다
                touched.Add(rowId);
            }

            steps.Add(new RollbackStep($"DELETE FROM {table} WHERE {string.Join(" AND ", preds)}") { Note = lossy ? RollbackSql.NoReverseNote : null });
            var byRowId = "ROWID = " + _dialect.RowIdLiteral(rowId);
            probes.Add(new RollbackProbe($"SELECT COUNT(*) FROM {table} WHERE {byRowId}",
                                         $"SELECT CASE WHEN COUNT(*) = 0 THEN 1 ELSE 0 END FROM {table} WHERE {byRowId}"));
        }

        /// <summary>행을 찾는 조건: PK 가 있으면 PK = 값, 아니면 ROWID. 리터럴로 쓸 수 없으면 null.</summary>
        private string? Key(bool usePk, IReadOnlyList<RollbackColumn> keys, Dictionary<RollbackColumn, int> index, object?[] row, string rowId)
        {
            if (!usePk)
            {
                return "ROWID = " + _dialect.RowIdLiteral(rowId);
            }

            var parts = new List<string>();
            foreach (var k in keys)
            {
                if (Lit(k, row[index[k]]) is not { } literal)
                {
                    return null;
                }

                parts.Add(OracleFamilyLiterals.Predicate(RollbackSql.Ident(k.Name), literal));
            }

            return string.Join(" AND ", parts);
        }
    }
}
