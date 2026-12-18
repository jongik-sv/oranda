using System.Globalization;
using Oranda.Core.Execution;
using Oranda.Core.Metadata;

namespace Oranda.Core.Rollback.Capture;

public sealed partial class RollbackCaptureEngine
{
    /// <summary>문장 하나의 캡처(설계 6.2 의 0~3단계).</summary>
    private sealed partial class StatementCapture : IStatementCapture
    {
        private readonly RollbackCaptureEngine _engine;
        private readonly RollbackRequest _request;
        private readonly DmlShape? _shape;
        private readonly IRollbackChannel _channel;
        private readonly IRollbackDialect _dialect;
        private readonly RollbackSettings _settings;
        private readonly ChangePoint? _point;
        private readonly DateTimeOffset _executedAt;
        private readonly List<string> _incomplete = [];
        private CapturePlan _plan;
        private bool _savepointSet;
        private IReadOnlyList<object?[]> _locked = [];
        private IReadOnlyList<RollbackColumn> _readColumns = [];

        public StatementCapture(RollbackCaptureEngine engine, RollbackRequest request, RollbackOffer? offer, CapturePlan plan, ChangePoint? point,
                                IRollbackChannel channel, IRollbackDialect dialect, RollbackSettings settings, DateTimeOffset executedAt)
        {
            _engine = engine;
            _request = request;
            _shape = request.Shape ?? offer?.Shape;
            _plan = plan;
            _point = point;
            _channel = channel;
            _dialect = dialect;
            _settings = settings;
            _executedAt = executedAt;
            StatementToSend = request.Statement;
            BindsToSend = request.Binds;
            if (plan.Incomplete is { } why)
            {
                _incomplete.Add(why);
            }
        }

        public SqlStatement StatementToSend { get; private set; }

        public IReadOnlyDictionary<string, BindValue> BindsToSend { get; private set; }

        private bool Creating => _plan.Reason == NotCreatedReason.None && _plan.Table is not null;

        private RollbackTable Table => _plan.Table!;

        private bool ReturningAppended { get; set; }

        /// <summary>0·1단계(UPDATE·DELETE) 또는 RETURNING 붙이기(한 행 INSERT).</summary>
        public async Task StartAsync(CancellationToken ct)
        {
            if (!Creating || _shape is null)
            {
                return;
            }

            if (_shape.Verb == DmlVerb.InsertValues)
            {
                AppendReturning();
                return;
            }

            if (!ResolveColumns(out var why))
            {
                Stop(NotCreatedReason.Failed, why);
                return;
            }

            try
            {
                await _channel.ExecuteAsync("SAVEPOINT " + _dialect.SavepointName, ct).ConfigureAwait(false);
                _savepointSet = true;
                var rows = await _channel.QueryAsync(LockSql(), RollbackFlow.BindsFor(_shape.WhereText, _request.Binds),
                                                     _settings.MaxRowsPerStatement + 1, ct).ConfigureAwait(false);
                if (rows.Truncated || rows.Rows.Count > _settings.MaxRowsPerStatement)
                {
                    // 6.5: 읽기를 멈추고 원복 스크립트 없이 실행한다. 이미 건 잠금은 사용자 문장이 어차피 건다.
                    Stop(NotCreatedReason.OverLimit, $"상한 넘음(잠금 {rows.Rows.Count:N0}행 이상 > {_settings.MaxRowsPerStatement:N0})");
                    return;
                }

                _locked = rows.Rows;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await ReleaseAsync().ConfigureAwait(false);
                throw;
            }
            catch (Exception e)
            {
                await ReleaseAsync().ConfigureAwait(false);
                Stop(NotCreatedReason.Failed,
                     e is RollbackChannelException { Error.Kind: DbErrorKind.InsufficientPrivileges } ? "권한 없음" : FirstLine(e.Message));
            }
        }

        public async Task<RollbackStatementSummary> CompleteAsync(long? rowsAffected, IReadOnlyDictionary<string, object?> outValues,
                                                                  string? transactionId, CancellationToken ct)
        {
            var steps = new List<RollbackStep>();
            var probes = new List<RollbackProbe>();
            var touched = new List<string>();
            if (Creating && _shape is not null)
            {
                try
                {
                    switch (_shape.Verb)
                    {
                        case DmlVerb.Update:
                            await BuildUpdateAsync(rowsAffected, steps, probes, touched, ct).ConfigureAwait(false);
                            break;
                        case DmlVerb.Delete:
                            BuildDelete(rowsAffected, steps, probes, touched);
                            break;
                        case DmlVerb.InsertValues:
                            await BuildInsertAsync(outValues ?? new Dictionary<string, object?>(), steps, probes, touched, ct).ConfigureAwait(false);
                            break;
                    }
                }
                catch (Exception e)
                {
                    // 14장: 3단계 실패는 사용자 문장을 되돌리지 않는다. 만든 데까지 두고 불완전으로 둔다.
                    _incomplete.Add("실행 직후 값을 읽지 못함: " + FirstLine(e.Message));
                }
            }

            var state = Creating
                ? (_incomplete.Count > 0 ? RollbackScriptState.Incomplete : RollbackScriptState.Open)
                : (_incomplete.Count > 0 ? RollbackScriptState.Incomplete : RollbackScriptState.NotCreated);
            var record = new RollbackStatementRecord
            {
                SessionId = _request.Session.Id,
                ProfileId = _request.Session.Profile.Id,
                ProfileName = _request.Session.Profile.Name,
                DbKey = _request.Session.DbKey,
                ServerName = _request.Session.Server.DbUniqueName ?? _request.Session.Server.DatabaseName,
                Environment = _request.Session.Profile.Environment,
                Dbms = _request.Session.Server.Dbms,
                Source = _request.Options.Source,
                ExecutedAt = _executedAt,
                Text = _request.Statement.Text,
                Binds = RecordBinds(_request.Binds),
                Verb = _shape?.Verb ?? (_request.Statement.Kind == StatementKind.PlSql ? DmlVerb.PlSql : DmlVerb.Other),
                Table = Creating ? Table.Table : _shape is { Name: { } name } ? new DbObjectRef(_shape.Owner ?? string.Empty, name, "TABLE") : null,
                RowsAffected = rowsAffected,
                LockedRows = _savepointSet && Creating ? _locked.Count : null,
                BeforePoint = _point,
                TransactionId = transactionId,
                State = state,
                Reason = Creating ? NotCreatedReason.None : _plan.Reason,
                IncompleteReason = _incomplete.Count > 0 ? string.Join(" · ", _incomplete) : _plan.Message,
                Steps = steps,
                Probes = probes,
                TouchedRowIds = touched,
                ReturningAppended = ReturningAppended,
            };

            string? warning = null;
            try
            {
                _engine.Record(record);
            }
            catch (Exception e)
            {
                warning = "원복 스크립트를 저장하지 못했습니다: " + FirstLine(e.Message);
            }

            var mismatch = _incomplete.FirstOrDefault(r => r.StartsWith("행 수 다름", StringComparison.Ordinal));
            return new RollbackStatementSummary(state, record.Reason, steps.Count)
            {
                BeforePoint = _point,
                LogLine = LogLine(state, steps.Count),
                Warning = warning ?? (mismatch is null ? null : $"원복 스크립트 불완전: {mismatch} — 커밋 전에 확인하세요"),
                ReturningAppended = ReturningAppended,
            };
        }

        public async Task<RollbackStatementSummary> AbandonAsync(DbError? failure, CancellationToken ct)
        {
            if (!_savepointSet)
            {
                return RollbackStatementSummary.None with { BeforePoint = _point };
            }

            var released = await ReleaseAsync().ConfigureAwait(false);
            return RollbackStatementSummary.None with
            {
                BeforePoint = _point,
                LogLine = released ? "원복 스크립트용 잠금은 풀었습니다" : null,
                Warning = released ? null : "원복 스크립트용 잠금을 풀지 못했습니다. 트랜잭션을 끝내면 풀립니다",
            };
        }

        private string? LogLine(RollbackScriptState state, int steps) => state switch
        {
            RollbackScriptState.Open => $"원복 스크립트 {steps}문장 (운영 접속, 커밋하면 확정)",
            RollbackScriptState.Incomplete => $"원복 스크립트 불완전: {string.Join(" · ", _incomplete)} — 커밋 전에 확인하세요",
            _ when _plan.Reason == NotCreatedReason.OverLimit => $"원복 스크립트를 만들지 않았습니다: {_plan.Message ?? "상한 넘음"}",
            _ when _plan.Reason == NotCreatedReason.Failed => $"원복 스크립트를 만들지 않았습니다: {_plan.Message ?? "실패"}",
            _ => null, // SCN 만 기록한 문장은 줄을 남기지 않는다(10.2)
        };

        private void Stop(NotCreatedReason reason, string? message) => _plan = new CapturePlan(reason) { Message = message };

        private async Task<bool> ReleaseAsync()
        {
            if (!_savepointSet)
            {
                return true;
            }

            try
            {
                await _channel.ExecuteAsync("ROLLBACK TO SAVEPOINT " + _dialect.SavepointName, CancellationToken.None).ConfigureAwait(false);
                _savepointSet = false;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void AppendReturning()
        {
            if (!_dialect.SupportsReturningRowId)
            {
                _incomplete.Add("RETURNING 미지원");
                return;
            }

            if (_request.Binds.Keys.Any(k => string.Equals(k, ReturningBind, StringComparison.OrdinalIgnoreCase))
                || RollbackFlow.BindNamesIn(_request.Statement.Text).Any(n => string.Equals(n, ReturningBind, StringComparison.OrdinalIgnoreCase)))
            {
                _incomplete.Add("바인드 이름 " + ReturningBind + " 이 이미 있음");
                return;
            }

            StatementToSend = _request.Statement with
            {
                // 끝의 줄 주석(-- …) 안으로 들어가지 않게 줄을 바꿔 붙인다.
                Text = _request.Statement.Text.TrimEnd() + "\nRETURNING ROWID INTO :" + ReturningBind,
                // 원래 BindNames 가 비고 바인드 사전만 있는 문장(만든 쪽이 이름 목록을 채우지 않음)에 출력 바인드만 넣으면 사용자 바인드가 빠진다.
                // 그래서 이름 목록이 비었으면 사전 키를 먼저 이름으로 옮긴 뒤 덧붙인다.
                BindNames = [.. (_request.Statement.BindNames.Count > 0 ? _request.Statement.BindNames : _request.Binds.Keys), ReturningBind],
            };
            BindsToSend = new Dictionary<string, BindValue>(_request.Binds, StringComparer.OrdinalIgnoreCase)
            {
                [ReturningBind] = new(BindDataType.Varchar2, null, BindDirection.Out),
            };
            ReturningAppended = true;
        }

        /// <summary>읽을 열: UPDATE = 키 + SET 열, DELETE = 가상 열을 뺀 모든 열.</summary>
        private bool ResolveColumns(out string? why)
        {
            why = null;
            var shape = _shape!;
            if (shape.Verb == DmlVerb.Delete)
            {
                _readColumns = [.. Table.Columns.Where(c => !c.IsVirtual)];
                return true;
            }

            var list = new List<RollbackColumn>();
            foreach (var name in Table.KeyColumns.Concat(shape.SetColumns))
            {
                if (Find(name) is not { } column)
                {
                    why = $"열을 찾지 못함({name})";
                    return false;
                }

                if (!list.Contains(column))
                {
                    list.Add(column);
                }
            }

            _readColumns = list;
            return true;
        }

        private RollbackColumn? Find(string name) =>
            Table.Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal))
            ?? Table.Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

        private string Column(RollbackColumn column) =>
            string.IsNullOrEmpty(_shape!.Alias) ? RollbackSql.Ident(column.Name) : _shape.Alias + "." + RollbackSql.Ident(column.Name);

        private string LockSql()
        {
            var shape = _shape!;
            var rowId = string.IsNullOrEmpty(shape.Alias) ? "ROWIDTOCHAR(ROWID)" : $"ROWIDTOCHAR({shape.Alias}.ROWID)";
            var list = string.Join(", ", _readColumns.Select(c => _dialect.ReadExpression(c, Column(c))).Prepend(rowId));
            return $"SELECT {list} FROM {shape.TableText ?? RollbackSql.Table(Table.Table)}{Where(shape.WhereText)} FOR UPDATE";
        }

        private string ReadSql(int count, IReadOnlyList<RollbackColumn> columns)
        {
            var list = string.Join(", ", columns.Select(c => _dialect.ReadExpression(c, RollbackSql.Ident(c.Name))).Prepend("ROWIDTOCHAR(ROWID)"));
            var marks = string.Join(", ", Enumerable.Range(1, count).Select(i => ":r" + i.ToString(CultureInfo.InvariantCulture)));
            return $"SELECT {list} FROM {RollbackSql.Table(Table.Table)} WHERE ROWID IN ({marks})";
        }

        private async Task<Dictionary<string, object?[]>> ReadAfterAsync(List<string> rowIds, IReadOnlyList<RollbackColumn> columns, CancellationToken ct)
        {
            var after = new Dictionary<string, object?[]>(StringComparer.Ordinal);
            for (var start = 0; start < rowIds.Count; start += RowIdChunk)
            {
                var chunk = rowIds.Skip(start).Take(RowIdChunk).ToList();
                var binds = new Dictionary<string, BindValue>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < chunk.Count; i++)
                {
                    binds["r" + (i + 1).ToString(CultureInfo.InvariantCulture)] = new BindValue(BindDataType.Varchar2, chunk[i]);
                }

                var rows = await _channel.QueryAsync(ReadSql(chunk.Count, columns), binds, chunk.Count, ct).ConfigureAwait(false);
                foreach (var row in rows.Rows)
                {
                    if (row.Length > 0 && Convert.ToString(row[0], CultureInfo.InvariantCulture) is { } id)
                    {
                        after[id] = row;
                    }
                }
            }

            return after;
        }

        private void CheckCounts(long? rowsAffected)
        {
            if (rowsAffected is { } n && n != _locked.Count)
            {
                _incomplete.Add($"행 수 다름(잠금 {_locked.Count:N0}, 실행 {n:N0})");
            }
        }
    }
}
