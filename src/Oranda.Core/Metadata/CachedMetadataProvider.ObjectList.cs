using System.Diagnostics;
using Oranda.Core.Events;
using Oranda.Core.Sessions;
using Oranda.Core.Storage;

namespace Oranda.Core.Metadata;

/// <summary>
/// 메타데이터 캐시의 객체 목록 갱신: 유형 하나·전체 목록 다시 읽기(갱신 잠금), 캐시와의 차이, 무효화 알림, 갱신 추적 기록.
/// </summary>
public abstract partial class CachedMetadataProvider
{
    /// <summary>
    /// 한 소유자·한 유형의 객체 목록을 서버에서 다시 받아(카탈로그 <c>meta.objects</c> 에 소유자·유형 조건) 캐시의 그 유형 행을 서버 목록으로 바꾼다:
    /// 새로 생긴 것은 넣고, DDL 시각·상태가 바뀐 것은 상세를 비우고, 사라진 것은 지운다. 바뀐 것이 있으면 <see cref="MetadataInvalidated"/> 를 낸다.
    /// 목록 기준 시각(<c>refreshed_at</c>)은 그대로 둔다(전체 목록을 받은 때가 아니다). 캐시가 없거나 무효화됐으면 전체 목록을 받는다.
    /// 세션 잠금은 보통 명령처럼 차례를 기다린다(사용자가 기다리는 동기 경로). 같은 DbKey 의 전체 갱신·초기화와는 차례를 지킨다(도는 중이면 끝난 뒤에 한다).
    /// </summary>
    public async Task<ObjectListChange> RefreshObjectTypeAsync(ISession s, string owner, string objectType, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentException.ThrowIfNullOrEmpty(owner);
        ArgumentException.ThrowIfNullOrEmpty(objectType);
        var dbKey = s.DbKey;
        var gate = _refreshGates.GetOrAdd(dbKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            // 잡은 뒤에 읽는다: 그동안 전체 갱신·초기화가 목록을 바꿨을 수 있다.
            var source = await TryCacheAsync(() => _cache.GetSourceAsync(dbKey, ct));
            if (source?.RefreshedAt is not null)
            {
                return await RefreshObjectTypeLockedAsync(s, owner, objectType, ct);
            }
        }
        finally
        {
            gate.Release();
        }

        // 그 유형만 채우면 나머지 유형이 빈 채로 「목록이 있다」가 된다: 전체를 받는다(같은 잠금을 다시 잡으므로 놓은 뒤에).
        var (_, whole) = await RefreshObjectListCoreAsync(s, "유형 새로 고침(캐시 없음)", ct);
        return whole;
    }

    /// <summary><see cref="RefreshObjectTypeAsync"/> 본체. 갱신 잠금(<c>_refreshGates</c>)을 쥔 채 부른다.</summary>
    private async Task<ObjectListChange> RefreshObjectTypeLockedAsync(ISession s, string owner, string objectType, CancellationToken ct)
    {
        var dbKey = s.DbKey;
        var reason = $"유형 새로 고침 {owner}.{objectType}";
        Trace.TraceInformation("메타데이터 객체 목록 갱신 시작 ({0}, {1})", dbKey, reason);
        var timer = Stopwatch.StartNew();
        try
        {
            var fetchedAt = DateTimeOffset.UtcNow;
            var fresh = await FetchObjectsAsync(s, new ObjectQuery { Owner = owner, ObjectTypes = [objectType] }, fetchedAt, ct);
            // 서버 조건과 같은 것만 비교한다(구현이 유형 조건을 덜 거른 경우에도 다른 유형 행을 지우지 않게).
            fresh = [.. fresh.Where(o => string.Equals(o.Owner, owner, StringComparison.Ordinal) && string.Equals(o.Type, objectType, StringComparison.Ordinal))];

            // 기준 시각은 서버를 읽은 뒤 다시 읽은 값만 지킨다: 그 사이 다른 곳(열 순서 바꾸기 등)이 무효화해 비웠으면 비운 채로 둔다.
            var current = await TryCacheAsync(() => _cache.GetSourceAsync(dbKey, ct));
            var cached = await TryCacheAsync(() => _cache.GetObjectsAsync(dbKey, owner, objectType, ct)) ?? [];
            var diff = Diff(cached, fresh, fetchedAt);

            var keep = new MetaSource
            {
                DbKey = dbKey,
                ServerVersion = s.Server.Version,
                RefreshedAt = current?.RefreshedAt, // 지울 때 비워진 기준 시각을 되돌린다(전체 목록 시각은 바뀌지 않았다)
                LastUsedAt = fetchedAt,
            };
            await TryCacheAsync(async () =>
            {
                if (diff.Vanished.Count > 0)
                {
                    await _cache.InvalidateAsync(dbKey, [.. diff.Vanished.Select(ToRef)], ct);
                }

                await _cache.UpsertAsync(keep, [.. diff.Added, .. diff.Changed], ct);
                return true;
            });

            var change = diff.Change;
            ForgetMarks(dbKey, owner); // 사용자가 F5 로 다시 받았다: 그 소유자의 표식도 다음 조회 때 간격을 기다리지 않고 다시 읽는다
            if (change.Total > 0)
            {
                _events?.Publish(new MetadataInvalidated(dbKey, [.. diff.Vanished.Concat(diff.Changed).Concat(diff.Added).Select(ToRef)]));
            }

            TraceDone(dbKey, reason, change, fresh.Count, timer.Elapsed);
            return change;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TraceFailed(dbKey, reason, ex);
            throw;
        }
    }

    /// <summary>
    /// 이 접속의 객체 목록 캐시를 모두 비우고(<see cref="IMetadataCache.InvalidateAsync"/> 빈 목록 = 전체) 서버의 전체 목록을 바로 다시 받는다.
    /// 끝나면 그 DB 전체의 <see cref="MetadataInvalidated"/>(빈 목록)를 낸다: 자동 완성 등도 다시 읽는다.
    /// </summary>
    public async Task<ObjectListChange> ResetObjectListCacheAsync(ISession s, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(s);
        var dbKey = s.DbKey;
        Trace.TraceInformation("메타데이터 캐시 초기화 ({0})", dbKey);
        // 비우기도 갱신 잠금 안에서 한다: 도는 유형 새로 고침이 비운 뒤에 옛 기준 시각을 되살리지 않게.
        var (_, change) = await RefreshObjectListCoreAsync(s, "캐시 초기화", ct, resetFirst: true);
        ForgetMarks(dbKey, owner: null); // 비운 캐시에는 표식도 없다: 다음 조회 때 간격을 기다리지 않고 다시 읽는다
        _events?.Publish(new MetadataInvalidated(dbKey, []));
        return change;
    }

    /// <summary>
    /// 서버의 전체 객체 목록을 받아 캐시와 비교한다. 새로 생기거나 마지막 DDL 시각(<see cref="MetaObject.LastDdlTime"/>)·상태가 바뀐 것은 상세(payload)를 비우고,
    /// 사라진 것은 지운다. 이전 갱신이 있었고 바뀐 것이 있으면 <see cref="MetadataInvalidated"/> 를 낸다. 같은 <c>DbKey</c> 의 갱신은 한 번에 하나만 돈다.
    /// </summary>
    /// <returns>갱신 후 캐시에 있는 전체 목록(캐시를 못 쓰면 서버에서 받은 목록).</returns>
    protected async Task<IReadOnlyList<MetaObject>> RefreshObjectListAsync(ISession s, CancellationToken ct)
        => (await RefreshObjectListCoreAsync(s, "직접 호출", ct)).All;

    /// <summary><see cref="RefreshObjectListAsync"/> 본체. <paramref name="reason"/> 은 로그에 남길 계기(뒤 갱신·캐시 없음·초기화 …).</summary>
    /// <param name="resetFirst">갱신 잠금을 잡은 뒤 서버를 읽기 전에 이 DbKey 의 캐시를 모두 비우고 남은 일을 지운다(캐시 초기화).</param>
    /// <param name="background">
    /// 뒤 갱신: 같은 DbKey 의 다른 갱신(사용자가 기다리는 초기화·유형 새로 고침 — 그것도 사용자 실행 뒤에 줄을 섰을 수 있다)이 갱신 잠금을 쥐었으면
    /// 그 뒤에 줄을 서지 않고 바쁨(<see cref="SessionBusyException"/>)으로 끝나 다시 하기로 간다(D-041).
    /// </param>
    private async Task<(IReadOnlyList<MetaObject> All, ObjectListChange Change)> RefreshObjectListCoreAsync(
        ISession s, string reason, CancellationToken ct, bool resetFirst = false, bool background = false)
    {
        ArgumentNullException.ThrowIfNull(s);
        var dbKey = s.DbKey;
        var gate = _refreshGates.GetOrAdd(dbKey, _ => new SemaphoreSlim(1, 1));
        if (!background)
        {
            await gate.WaitAsync(ct);
        }
        else if (!await gate.WaitAsync(TimeSpan.Zero, ct))
        {
            throw new SessionBusyException("같은 접속의 다른 객체 목록 갱신이 도는 중입니다.");
        }

        try
        {
            if (resetFirst)
            {
                await TryCacheAsync(async () =>
                {
                    await _cache.InvalidateAsync(dbKey, [], ct);
                    return true;
                });
                _pending.TryRemove(dbKey, out _);
            }

            return await RefreshObjectListLockedAsync(s, reason, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary><see cref="RefreshObjectListCoreAsync"/> 의 갱신 잠금 안쪽.</summary>
    private async Task<(IReadOnlyList<MetaObject> All, ObjectListChange Change)> RefreshObjectListLockedAsync(ISession s, string reason, CancellationToken ct)
    {
        var dbKey = s.DbKey;
        Trace.TraceInformation("메타데이터 객체 목록 갱신 시작 ({0}, {1})", dbKey, reason);
        var timer = Stopwatch.StartNew();
        try
        {
            var fetchedAt = DateTimeOffset.UtcNow;
            IReadOnlyList<MetaObject> fresh;
            using (var meter = SessionWait.MeasureHold())
            {
                fresh = await FetchObjectsAsync(s, new ObjectQuery(), fetchedAt, ct);
                // 갱신 비용(다음 뒤 갱신 간격의 바탕)은 서버에 명령을 보낸 시간만 잰다: 세션 잠금을 기다린 시간(긴 실행 중 「캐시 초기화」 등)을 넣으면
                // 간격이 그 30 배로 늘어 몇 시간씩 갱신하지 않는다. 세션 잠금을 쓰지 않는 구현(시험 가짜)은 걸린 시간 전체.
                _refreshCost[dbKey] = meter.Entered ? meter.Held : timer.Elapsed;
            }

            var previousSource = await TryCacheAsync(() => _cache.GetSourceAsync(dbKey, ct));
            var cached = previousSource is null
                ? []
                : await TryCacheAsync(() => _cache.GetObjectsAsync(dbKey, null, null, ct)) ?? [];
            // 이 읽기를 시작한 뒤에 받은 행(fetched_at 이 더 늦음)은 이 스냅샷보다 새것이라 사라짐·바뀜으로 보지 않는다.
            var diff = Diff(cached, fresh, fetchedAt);
            var cachedByKey = diff.CachedByKey;
            var vanished = diff.Vanished;
            var changed = diff.Changed;
            var added = diff.Added;

            var source = new MetaSource
            {
                DbKey = dbKey,
                ServerVersion = s.Server.Version,
                RefreshedAt = fetchedAt,
                LastUsedAt = fetchedAt,
            };
            var stored = await TryCacheAsync(async () =>
            {
                if (vanished.Count > 0)
                {
                    await _cache.InvalidateAsync(dbKey, [.. vanished.Select(ToRef)], ct);
                }

                await _cache.UpsertAsync(source, [.. added, .. changed], ct);
                return true;
            });

            _lastRefresh[dbKey] = DateTimeOffset.UtcNow; // 읽기를 마친 때부터 간격을 센다
            var change = diff.Change;
            TraceDone(dbKey, reason, change, fresh.Count, timer.Elapsed);

            if (previousSource?.RefreshedAt is not null && change.Total > 0)
            {
                _events?.Publish(new MetadataInvalidated(dbKey, [.. vanished.Concat(changed).Concat(added).Select(ToRef)]));
            }

            if (!stored)
            {
                return (fresh, change);
            }

            _events?.Publish(new ObjectListRefreshed(dbKey, fetchedAt, change));

            // 바뀌지 않은 항목(이 스냅샷보다 새로 받은 행 포함)의 payload 를 보존하려고 캐시 값을 다시 합친다.
            var result = fresh.Select(o => cachedByKey.TryGetValue((o.Owner, o.Name, o.Type), out var old)
                && (old.FetchedAt > fetchedAt
                    || (old.LastDdlTime == o.LastDdlTime && string.Equals(old.Status, o.Status, StringComparison.Ordinal)))
                    ? old
                    : o);
            return ([.. result], change);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !IsSessionBusy(ex))
        {
            TraceFailed(dbKey, reason, ex); // 바쁨은 뒤 갱신이 다시 하기와 함께 따로 남긴다
            throw;
        }
    }

    /// <summary>
    /// 캐시 행과 서버 행을 (소유자, 이름, 유형) 으로 맞춰 본다. 캐시 행 중 <paramref name="snapshotAt"/>(이 서버 목록을 읽기 시작한 때)보다 늦게 받은 것은
    /// 이 목록보다 새것이라 사라짐·바뀜에서 뺀다.
    /// </summary>
    private static ListDiff Diff(IReadOnlyList<MetaObject> cached, IReadOnlyList<MetaObject> fresh, DateTimeOffset snapshotAt)
    {
        var cachedByKey = cached.ToDictionary(o => (o.Owner, o.Name, o.Type));
        var freshKeys = fresh.Select(o => (o.Owner, o.Name, o.Type)).ToHashSet();
        var vanished = cached.Where(o => !freshKeys.Contains((o.Owner, o.Name, o.Type)) && o.FetchedAt <= snapshotAt).ToList();
        var changed = new List<MetaObject>();
        var added = new List<MetaObject>();
        foreach (var o in fresh)
        {
            if (!cachedByKey.TryGetValue((o.Owner, o.Name, o.Type), out var old))
            {
                added.Add(o);
            }
            else if (old.FetchedAt <= snapshotAt
                && (old.LastDdlTime != o.LastDdlTime || !string.Equals(old.Status, o.Status, StringComparison.Ordinal)))
            {
                changed.Add(o);
            }
        }

        return new ListDiff(cachedByKey, added, changed, vanished);
    }

    private sealed record ListDiff(
        Dictionary<(string Owner, string Name, string Type), MetaObject> CachedByKey,
        List<MetaObject> Added,
        List<MetaObject> Changed,
        List<MetaObject> Vanished)
    {
        public ObjectListChange Change => new(Added.Count, Changed.Count, Vanished.Count);
    }

    private static void TraceDone(string dbKey, string reason, ObjectListChange change, int count, TimeSpan elapsed)
        => Trace.TraceInformation(
            "메타데이터 객체 목록 갱신 끝 ({0}, {1}): 추가 {2} · 바뀜 {3} · 지움 {4}, 서버 {5}개, {6}초",
            dbKey, reason, change.Added, change.Changed, change.Removed, count, Math.Round(elapsed.TotalSeconds, 1));

    // 메시지만 남긴다: 예외 전체(ToString)에는 드라이버가 붙인 접속 정보가 섞일 수 있다.
    private static void TraceFailed(string dbKey, string reason, Exception ex)
        => Trace.TraceWarning("메타데이터 객체 목록 갱신 실패 ({0}, {1}): {2}: {3}", dbKey, reason, ex.GetType().Name, ex.Message);

    /// <summary>세션 잠금을 한도 안에 잡지 못했다(<see cref="SessionBusyException"/>, 감싼 것 포함). 서버에는 그 명령을 보내지 않았다.</summary>
    private static bool IsSessionBusy(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is SessionBusyException)
            {
                return true;
            }

            if (e is AggregateException agg && agg.InnerExceptions.Any(IsSessionBusy))
            {
                return true;
            }
        }

        return false;
    }
}
