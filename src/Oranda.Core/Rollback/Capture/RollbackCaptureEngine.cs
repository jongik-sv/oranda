using System.Collections.Concurrent;
using System.Globalization;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Core.Execution.Providers;
using Oranda.Core.Metadata;
using Oranda.Core.Security;
using Oranda.Core.Sessions;

namespace Oranda.Core.Rollback.Capture;

/// <summary>
/// 원복 스크립트 캡처 엔진(되돌리기 지점 설계 6장·7.1, RB-02). 공급자가 <see cref="IRollbackChannel"/>·<see cref="IRollbackDialect"/> 를 대고
/// 13.5 의 순서대로 부른다. 사용자 문장을 막지 않는다: 준비·시작·마무리의 내부 실패는 「만들지 않음」·「불완전」으로 담고, 사용자 취소만 전파한다.
/// </summary>
public sealed partial class RollbackCaptureEngine : IRollbackCapture
{
    /// <summary>한 행 INSERT 에 붙이는 출력 바인드 이름(<c>RETURNING ROWID INTO :ORANDA_RID</c>, RD-1).</summary>
    public const string ReturningBind = "ORANDA_RID";

    /// <summary>직후 값 읽기 한 번에 넣는 ROWID 수(설계 6.2 의 3단계).</summary>
    public const int RowIdChunk = 1000;

    /// <summary>문장마다 남기는 끝 판정 표본 수(설계 7.3).</summary>
    public const int MaxProbes = 5;

    private readonly IRollbackLedger _ledger;
    private readonly Func<RollbackSettings> _settings;
    private readonly IMetadataProvider? _metadata;
    private readonly IRollbackStore? _store;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<Guid, int> _pointMethod = new();
    private readonly RollbackTableCache<LoadedTable>? _tables;
    private readonly RollbackTableCache<IReadOnlyList<string>> _sideEffects;

    /// <summary>표 정보 캐시 수명. 다른 PC·PL/SQL 안의 DDL 은 무효화 알림이 오지 않으므로 짧게 둔다(그리드 반영은 몇 초 안에 몰린다).</summary>
    internal static readonly TimeSpan TableTtl = TimeSpan.FromSeconds(60);

    /// <summary>트리거·CASCADE 안내 캐시 수명(틀려도 확인 창 안내 문구에만 영향).</summary>
    internal static readonly TimeSpan SideEffectsTtl = TimeSpan.FromMinutes(5);

    /// <param name="ledger">원장(마무리에서 문장 기록을 넘긴다)</param>
    /// <param name="settings">지금 설정(실행할 때마다 읽는다)</param>
    /// <param name="metadata">표 정보·시노님 풀기(준비 단계, 명령 잠금 밖). null 이면 원복 스크립트를 만들지 않는다</param>
    /// <param name="store">묶음 저장소. null 이거나 <see cref="IRollbackStore.CanStoreScripts"/> 가 거짓이면 「안전한 저장소 없음」</param>
    /// <param name="time">시각(시험용)</param>
    /// <param name="events">
    /// DDL·변경 감지(<see cref="MetadataInvalidated"/>)와 세션 닫힘·끊김을 받을 버스. 있으면 소유자를 적은 직접 참조 표의 정보(열·PK·안내)를
    /// <see cref="TableTtl"/> 동안 캐시하고 DDL 알림 때 모두 버린다(RB-90: 그리드 한 행마다 되풀이하던 시노님 풀기·표 정보 왕복을 줄인다).
    /// null 이면 표 정보는 캐시하지 않고(시노님 풀기를 문장마다 서버에 묻는다), 틀려도 안내 문구에만 영향이 가는 트리거·CASCADE 찾기만 캐시한다.
    /// </param>
    public RollbackCaptureEngine(IRollbackLedger ledger, Func<RollbackSettings> settings, IMetadataProvider? metadata = null,
                                 IRollbackStore? store = null, TimeProvider? time = null, IEventBus? events = null)
    {
        _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _metadata = metadata;
        _store = store;
        _time = time ?? TimeProvider.System;
        _sideEffects = new RollbackTableCache<IReadOnlyList<string>>(_time, SideEffectsTtl);
        if (events is not null)
        {
            var tables = _tables = new RollbackTableCache<LoadedTable>(_time, TableTtl);
            // 다른 계정 접속(DbKey 가 다름)의 DDL 도 이 계정이 시노님으로 쓰는 표를 바꿀 수 있다: DB 를 가리지 않고 모두 버린다(드문 일이다).
            events.Subscribe<MetadataInvalidated>(this, _ =>
            {
                tables.InvalidateAll();
                _sideEffects.InvalidateAll();
            });
            events.Subscribe<SessionClosed>(this, e => Forget(e.SessionId));
            events.Subscribe<SessionBroken>(this, e => Forget(e.SessionId));
        }
    }

    private void Forget(Guid sessionId)
    {
        _tables?.Forget(sessionId);
        _sideEffects.Forget(sessionId);
    }

    /// <summary>준비 단계가 읽은 표와 PK 가 켜져 있는지(꺼진 PK 는 중복이 있을 수 있어 한 행 판정에 쓰지 않는다).</summary>
    private sealed record LoadedTable(RollbackTable Table, bool PrimaryKeyEnabled);

    /// <summary><c>COUNT(*)</c> 예상 행 수의 제한 시간(RD-11, 변경 일지와 같은 값).</summary>
    public TimeSpan CountTimeout { get; init; } = ChangeCapture.Timeout;

    private RollbackSettings Settings => (_settings() ?? new RollbackSettings()).Normalized();

    public async Task<ConfirmExtras> PrepareAsync(RollbackRequest request, IRollbackChannel gatedChannel, IRollbackDialect dialect, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(gatedChannel);
        ArgumentNullException.ThrowIfNull(dialect);
        try
        {
            return await PrepareCoreAsync(request, gatedChannel, dialect, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            // 반목표 1: 준비 실패가 사용자 문장을 막지 않는다.
            return request.Shape is null ? ConfirmExtras.None
                : Offer(RollbackOffer.NotApplicable(NotCreatedReason.Failed, FirstLine(e.Message)) with { Shape = request.Shape });
        }
    }

    private async Task<ConfirmExtras> PrepareCoreAsync(RollbackRequest request, IRollbackChannel gatedChannel, IRollbackDialect dialect, CancellationToken ct)
    {
        var s = request.Session;
        if (RollbackFlow.RecordingFor(s, request.Options) != ChangeRecording.Normal || request.Shape is not { } shape
            || s.Profile.Environment != ConnectionEnvironment.Production || !RollbackFlow.IsRecordedWrite(request.Statement))
        {
            return ConfirmExtras.None;
        }

        if (NotTargetReason(shape) is { } notTarget)
        {
            return Offer(RollbackOffer.NotApplicable(NotCreatedReason.NotTarget, notTarget) with { Shape = shape });
        }

        if (_store is not { CanStoreScripts: true })
        {
            return Offer(RollbackOffer.NotApplicable(NotCreatedReason.NoSecureStore, "안전한 저장소 없음") with { Shape = shape });
        }

        if (_metadata is null)
        {
            return Offer(RollbackOffer.NotApplicable(NotCreatedReason.Failed, "표 정보를 읽을 수 없음") with { Shape = shape });
        }

        var settings = Settings;
        try
        {
            var loaded = await LoadTableAsync(s, shape, gatedChannel, dialect, ct).ConfigureAwait(false);
            var table = loaded?.Table;
            if (table is null)
            {
                return Offer(RollbackOffer.NotApplicable(NotCreatedReason.NotTarget, "뷰") with { Shape = shape });
            }

            var warnings = new List<string>(table.SideEffects);
            var large = shape.Verb switch
            {
                DmlVerb.Delete => table.Columns.Where(c => c.Kind == RollbackValueKind.Large && !c.IsVirtual).ToList(),
                DmlVerb.Update => table.Columns.Where(c => c.Kind == RollbackValueKind.Large
                                                           && shape.SetColumns.Contains(c.Name, StringComparer.OrdinalIgnoreCase)).ToList(),
                _ => [],
            };
            if (large.Count > 0)
            {
                warnings.Add(shape.Verb == DmlVerb.Update
                    ? $"큰 열({string.Join(", ", large.Select(c => c.Name))})은 원복 스크립트로 되돌리지 않습니다"
                    : $"큰 열({string.Join(", ", large.Select(c => c.DataType).Distinct())})이 있어 일부 행은 원복 문장을 만들 수 없습니다");
            }

            // 한 행 INSERT 와 키로 한 행만 고르는 문장(그리드 반영 등)은 예상 1행: COUNT(*) 왕복을 하지 않는다(RB-90).
            var estimated = shape.Verb == DmlVerb.InsertValues || SingleRowKey.Matches(shape.WhereText, table, loaded!.PrimaryKeyEnabled)
                ? 1
                : await CountAsync(shape, table, request.Binds, gatedChannel, ct).ConfigureAwait(false);
            var over = estimated > settings.MaxRowsPerStatement;
            return Offer(new RollbackOffer(true, NotCreatedReason.None)
            {
                Shape = shape,
                Table = table,
                EstimatedRows = estimated,
                OverLimit = over,
                DefaultOn = settings.ScriptOnProduction,
                Warnings = warnings,
                Message = over ? $"상한 넘음(예상 {estimated:N0}행 > {settings.MaxRowsPerStatement:N0})" : null,
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (RollbackChannelException e) when (e.Error.Kind == DbErrorKind.InsufficientPrivileges)
        {
            return Offer(RollbackOffer.NotApplicable(NotCreatedReason.Failed, "권한 없음") with { Shape = shape });
        }
        catch (SynonymResolutionException e)
        {
            return Offer(RollbackOffer.NotApplicable(NotCreatedReason.NotTarget, e.Message) with { Shape = shape });
        }
        catch (Exception e)
        {
            return Offer(RollbackOffer.NotApplicable(NotCreatedReason.Failed, FirstLine(e.Message)) with { Shape = shape });
        }
    }

    public async Task<IStatementCapture> BeginAsync(RollbackRequest request, ConfirmExtras extras, ConfirmAnswer answer,
                                                    IRollbackChannel channel, IRollbackDialect dialect, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(dialect);
        extras ??= ConfirmExtras.None;
        answer ??= ConfirmAnswer.Default(extras);
        try
        {
            return await BeginCoreAsync(request, extras, answer, channel, dialect, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // 반목표 1: 시작 실패가 사용자 문장을 막지 않는다(저장점을 건 뒤의 실패는 StatementCapture 가 스스로 푼다).
            return new PassThroughStatementCapture(request.Statement, request.Binds);
        }
    }

    private async Task<IStatementCapture> BeginCoreAsync(RollbackRequest request, ConfirmExtras extras, ConfirmAnswer answer,
                                                         IRollbackChannel channel, IRollbackDialect dialect, CancellationToken ct)
    {
        var recording = RollbackFlow.RecordingFor(request.Session, request.Options);
        if (recording == ChangeRecording.None || !RollbackFlow.IsRecordedWrite(request.Statement))
        {
            return new PassThroughStatementCapture(request.Statement, request.Binds);
        }

        var settings = Settings;
        var point = settings.RecordPoint ? await ReadPointCoreAsync(request.Session.Id, channel, dialect, ct).ConfigureAwait(false) : null;
        var plan = Plan(request, extras, answer, recording, settings);
        var production = request.Session.Profile.Environment == ConnectionEnvironment.Production;
        if (point is null && plan.Reason != NotCreatedReason.None && plan.Incomplete is null
            && (!production || plan.Reason == NotCreatedReason.Suppressed))
        {
            // 남길 것(시점·원복)이 없다. 운영 접속의 「만들지 않음」(상한·거절·대상 아님)은 묶음이 불완전함을 알리도록 늘 기록한다.
            return new PassThroughStatementCapture(request.Statement, request.Binds);
        }

        var capture = new StatementCapture(this, request, extras.Rollback, plan, point, channel, dialect, settings, _time.GetUtcNow());
        await capture.StartAsync(ct).ConfigureAwait(false);
        return capture;
    }

    public async Task<TransactionEndKind> ProbeEndAsync(Guid sessionId, IRollbackChannel channel, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(channel);
        var probes = _ledger.Probes(sessionId, MaxProbes);
        if (probes.Count == 0)
        {
            return TransactionEndKind.Unknown;
        }

        TransactionEndKind? verdict = null;
        try
        {
            foreach (var probe in probes)
            {
                var committed = await ScalarAsync(channel, probe.CommittedIfOne, ct).ConfigureAwait(false) == 1;
                var rolledBack = await ScalarAsync(channel, probe.RolledBackIfOne, ct).ConfigureAwait(false) == 1;
                var one = committed == rolledBack ? TransactionEndKind.Unknown : committed ? TransactionEndKind.Commit : TransactionEndKind.Rollback;
                if (one == TransactionEndKind.Unknown || (verdict is { } v && v != one))
                {
                    return TransactionEndKind.Unknown;
                }

                verdict = one;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return TransactionEndKind.Unknown;
        }

        return verdict ?? TransactionEndKind.Unknown;
    }

    public Task<ChangePoint?> ReadPointAsync(Guid sessionId, IRollbackChannel channel, IRollbackDialect dialect, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(dialect);
        return ReadPointCoreAsync(sessionId, channel, dialect, ct);
    }

    /// <summary>원복 대상이 아닌 이유(설계 6.3 끝 줄). null = 대상.</summary>
    internal static string? NotTargetReason(DmlShape shape)
    {
        if (shape.NotTarget is { } reason)
        {
            return reason;
        }

        if (shape.DbLink is not null)
        {
            return "DB 링크";
        }

        return shape.Verb switch
        {
            DmlVerb.Update or DmlVerb.Delete or DmlVerb.InsertValues when shape.Name is not null => null,
            DmlVerb.InsertSelect => "INSERT … SELECT",
            DmlVerb.Merge => "MERGE",
            DmlVerb.PlSql => "PL/SQL",
            _ => "대상 아님",
        };
    }

    private static ConfirmExtras Offer(RollbackOffer offer) => new(offer, null);

    private static string FirstLine(string message)
    {
        var line = message.Split('\n')[0].Trim();
        return line.Length <= 200 ? line : line[..200];
    }

    /// <summary>원복 스크립트를 만들지와 그 까닭(설계 6.1·10.1).</summary>
    private static CapturePlan Plan(RollbackRequest request, ConfirmExtras extras, ConfirmAnswer answer, ChangeRecording recording, RollbackSettings settings)
    {
        var shape = request.Shape;
        if (request.Session.Profile.Environment != ConnectionEnvironment.Production)
        {
            return new CapturePlan(NotCreatedReason.NotProduction);
        }

        if (recording == ChangeRecording.PointOnly)
        {
            return new CapturePlan(NotCreatedReason.Suppressed);
        }

        if (shape is not null && shape.Verb == DmlVerb.InsertSelect && shape.NotTarget is null && shape.DbLink is null)
        {
            return new CapturePlan(NotCreatedReason.NotTarget, "INSERT … SELECT"); // 6.3: 「불완전 · INSERT … SELECT」, 시점 비교로 넘긴다
        }

        if (extras.Rollback is not { } offer || shape is null)
        {
            return new CapturePlan(shape is null ? NotCreatedReason.NotTarget : NotCreatedReason.Failed);
        }

        if (!offer.Applicable || offer.Table is null)
        {
            return new CapturePlan(offer.Applicable ? NotCreatedReason.Failed : offer.Reason) { Message = offer.Message };
        }

        if (offer.OverLimit)
        {
            return new CapturePlan(NotCreatedReason.OverLimit) { Message = offer.Message, Rows = offer.EstimatedRows };
        }

        if (!answer.CreateScript)
        {
            return new CapturePlan(settings.ScriptOnProduction ? NotCreatedReason.Declined : NotCreatedReason.SettingOff);
        }

        return new CapturePlan(NotCreatedReason.None) { Table = offer.Table };
    }

    private async Task<LoadedTable?> LoadTableAsync(ISession s, DmlShape shape, IRollbackChannel channel, IRollbackDialect dialect, CancellationToken ct)
    {
        // 소유자 없는 이름은 늘 그랬듯 세션 사용자의 것으로 본다. 캐시 키도 같은 소유자로 만들고, 시노님을 거쳐 풀린 표는 캐시하지 않는다(아래).
        var owner = shape.Owner ?? s.Server.SessionUser ?? s.Profile.User;
        RollbackTableKey? key = new RollbackTableKey(s.Id, owner, shape.Name!, shape.Verb == DmlVerb.Delete);
        if (key is { } hit && _tables is not null && _tables.TryGet(hit, out var cached))
        {
            return cached;
        }

        var tableGeneration = _tables?.Generation ?? 0;
        var noticeGeneration = _sideEffects.Generation;

        var metadata = _metadata!;
        var written = new DbObjectRef(owner, shape.Name!, "TABLE");
        var resolved = await SynonymResolver.ResolveAsync((o, n) => metadata.GetNameStepAsync(s, o, n, ct), written, shape.Owner is not null,
                                                          (name, link) => $"DB 링크 시노님({name}@{link})").ConfigureAwait(false);
        var info = await metadata.GetTableAsync(s, resolved, ct).ConfigureAwait(false);
        if (info.Table.ObjectType.Contains("VIEW", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (info.Columns.Count == 0)
        {
            throw new InvalidOperationException("열 정보 없음");
        }

        var columns = info.Columns.OrderBy(c => c.Position)
            .Select(c => new RollbackColumn(c.Name, c.DataType, dialect.KindOf(c))
            {
                Scale = c.Scale,
                IsVirtual = c.IsVirtual,
                IsIdentity = c.IsIdentity,
                IsInvisible = c.IsInvisible,
            })
            .ToList();
        var primaryKey = info.Constraints.FirstOrDefault(c => c.Kind == ConstraintKind.PrimaryKey);
        var keys = primaryKey?.Columns ?? [];
        var table = new DbObjectRef(info.Table.Owner, info.Table.Name, "TABLE");
        IReadOnlyList<string>? found = null;
        if (key is not { } noticeKey || !_sideEffects.TryGet(noticeKey, out var sideEffects))
        {
            found = await SideEffectsAsync(table, shape.Verb, channel, dialect, ct).ConfigureAwait(false);
            sideEffects = found ?? [];
            if (found is not null && key is { } putKey)
            {
                _sideEffects.Put(putKey, found, noticeGeneration);
            }
        }
        else
        {
            found = sideEffects;
        }

        var loaded = new LoadedTable(new RollbackTable(table, columns, keys) { SideEffects = sideEffects }, primaryKey?.IsEnabled ?? false);
        // 시노님(PUBLIC 시노님 포함)을 거쳐 풀린 표와 안내를 찾지 못한 표는 표 캐시에 넣지 않는다(시노님은 다른 곳에서 다시 가리킬 수 있고,
        // 실패한 안내는 다시 찾아야 한다). 같은 스키마에 같은 이름의 표와 시노님은 함께 있을 수 없으므로, 바로 풀린 이름은 DDL 전까지 같은 표다.
        var direct = string.Equals(resolved.Owner, written.Owner, StringComparison.Ordinal) && string.Equals(resolved.Name, written.Name, StringComparison.Ordinal);
        if (key is { } tableKey && direct && found is not null)
        {
            _tables?.Put(tableKey, loaded, tableGeneration);
        }

        return loaded;
    }

    /// <summary>트리거·ON DELETE CASCADE 안내(설계 10.1). 찾지 못해도 실행은 계속한다(null: 캐시하지 않는다).</summary>
    private static async Task<IReadOnlyList<string>?> SideEffectsAsync(DbObjectRef table, DmlVerb verb, IRollbackChannel channel, IRollbackDialect dialect,
                                                                      CancellationToken ct)
    {
        if (dialect.SideEffectsSql is not { } sql)
        {
            return [];
        }

        try
        {
            var binds = new Dictionary<string, BindValue>(StringComparer.OrdinalIgnoreCase)
            {
                ["owner"] = new(BindDataType.Varchar2, table.Owner),
                ["name"] = new(BindDataType.Varchar2, table.Name),
            };
            var rows = await channel.QueryAsync(sql, binds, 200, ct).ConfigureAwait(false);
            var triggers = 0;
            var cascades = new List<string>();
            foreach (var row in rows.Rows)
            {
                var kind = row.Length > 0 ? Convert.ToString(row[0], CultureInfo.InvariantCulture) : null;
                var name = row.Length > 1 ? Convert.ToString(row[1], CultureInfo.InvariantCulture) : null;
                if (string.Equals(kind, "TRIGGER", StringComparison.OrdinalIgnoreCase))
                {
                    triggers++;
                }
                else if (name is not null && verb == DmlVerb.Delete)
                {
                    cascades.Add(name);
                }
            }

            var result = new List<string>();
            if (triggers > 0)
            {
                result.Add($"대상 테이블에 트리거 {triggers}개가 있습니다. 트리거가 바꾼 것은 원복 스크립트에 들어가지 않습니다");
            }

            foreach (var child in cascades)
            {
                result.Add($"ON DELETE CASCADE 로 자식 테이블 {child} 가 함께 지워집니다. 원복 스크립트에 들어가지 않습니다");
            }

            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>같은 WHERE 의 <c>COUNT(*)</c>(RD-11). 제한 시간·권한·그 밖 오류면 null(모름)이고 실행은 계속한다.</summary>
    private async Task<long?> CountAsync(DmlShape shape, RollbackTable table, IReadOnlyDictionary<string, BindValue> binds, IRollbackChannel channel,
                                         CancellationToken ct)
    {
        var sql = "SELECT COUNT(*) FROM " + (shape.TableText ?? RollbackSql.Table(table.Table)) + Where(shape.WhereText);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(CountTimeout);
        try
        {
            var rows = await channel.QueryAsync(sql, RollbackFlow.BindsFor(shape.WhereText, binds), 1, limit.Token).ConfigureAwait(false);
            return rows.Rows.Count > 0 && rows.Rows[0].Length > 0 && rows.Rows[0][0] is { } v ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string Where(string? where) => string.IsNullOrWhiteSpace(where) ? string.Empty : " WHERE " + where;

    private async Task<ChangePoint?> ReadPointCoreAsync(Guid sessionId, IRollbackChannel channel, IRollbackDialect dialect, CancellationToken ct)
    {
        var queries = dialect.PointQueries;
        var start = _pointMethod.TryGetValue(sessionId, out var remembered) ? remembered : 0;
        for (var i = start; i < queries.Count; i++)
        {
            try
            {
                var rows = await channel.QueryAsync(queries[i], new Dictionary<string, BindValue>(), 1, ct).ConfigureAwait(false);
                if (rows.Rows.Count > 0 && rows.Rows[0].Length > 0 && rows.Rows[0][0] is { } v and not DBNull)
                {
                    var number = Convert.ToInt64(v, CultureInfo.InvariantCulture);
                    _pointMethod[sessionId] = i;
                    return new ChangePoint(number, dialect.PointName, _time.GetUtcNow(), queries[i]);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // 다음 방법(7.1). 모두 실패하면 기록만 건너뛴다.
            }
        }

        return null;
    }

    private static async Task<long?> ScalarAsync(IRollbackChannel channel, string sql, CancellationToken ct)
    {
        var rows = await channel.QueryAsync(sql, new Dictionary<string, BindValue>(), 1, ct).ConfigureAwait(false);
        return rows.Rows.Count > 0 && rows.Rows[0].Length > 0 && rows.Rows[0][0] is { } v and not DBNull
            ? Convert.ToInt64(v, CultureInfo.InvariantCulture)
            : null;
    }

    /// <summary>원장에 넘기는 바인드 값 글(비밀로 보이는 이름은 값을 남기지 않는다, data-model 5.2).</summary>
    internal static IReadOnlyList<RollbackBind> RecordBinds(IReadOnlyDictionary<string, BindValue> binds) =>
    [
        .. binds.Where(b => b.Value.Direction is BindDirection.In or BindDirection.InOut)
            .Select(b => new RollbackBind(b.Key, b.Value.Type, SensitiveBindNames.IsSensitive(b.Key) ? null : BindText(b.Value.Value))),
    ];

    private static string? BindText(object? value) => value switch
    {
        null or DBNull => null,
        DateTime dt => dt.ToString("o", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToString("o", CultureInfo.InvariantCulture),
        byte[] bytes => Convert.ToHexString(bytes),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    private void Record(RollbackStatementRecord record) => _ledger.Record(record);

    /// <summary>시작 단계가 정한 일. <see cref="Reason"/> 이 None 이면 원복 스크립트를 만든다.</summary>
    private sealed record CapturePlan(NotCreatedReason Reason, string? Incomplete = null)
    {
        public RollbackTable? Table { get; init; }

        public string? Message { get; init; }

        public long? Rows { get; init; }
    }
}
