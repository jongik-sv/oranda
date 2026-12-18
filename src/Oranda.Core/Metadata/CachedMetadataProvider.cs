using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Oranda.Core.Events;
using Oranda.Core.Sessions;
using Oranda.Core.Storage;

namespace Oranda.Core.Metadata;

/// <summary>
/// 객체 목록 캐시 흐름의 DBMS 공통 부분. 메타데이터 제공자(<see cref="IMetadataProvider"/> 구현)가 이 형식을 상속하고 인터페이스는 스스로 선언한다:
/// <see cref="ListObjectsAsync"/>·<see cref="FindObjectsByPrefixAsync"/> 는 여기 공개 메서드가 그대로 인터페이스 멤버가 된다.
/// <para>
/// 객체 목록은 메모리가 아닌 <see cref="IMetadataCache"/>(SQLite) 에 서버 전체 목록으로 둔다. 캐시가 있으면 서버를 읽지 않고 답하고,
/// 뒤에서 <see cref="RefreshObjectListAsync"/> 가 마지막 DDL 시각(<see cref="MetaObject.LastDdlTime"/>)·상태 변경을 감지해 <see cref="MetadataInvalidated"/> 를 낸다.
/// 테이블·프로시저 같은 상세는 객체 행의 payload 에 담아 두고 <see cref="FindCachedAsync"/>·<see cref="TryReadPayload"/>·<see cref="StorePayloadAsync"/> 로 쓴다.
/// </para>
/// <para>
/// 상속한 형식이 정하는 것: 서버에서 객체 목록 읽기(<see cref="FetchObjectsAsync"/>), 백그라운드 갱신이 삼켜도 되는 실패(<see cref="IsIgnorableBackgroundRefreshFailure"/>).
/// </para>
/// <para>
/// 뒤 갱신이 세션이 바빠(<see cref="SessionBusyException"/>) 멈추면 「남은 일」로 두고 짧은 간격으로 다시 한다(<see cref="BackgroundRetryDelay"/>·<see cref="BackgroundRetryLimit"/>).
/// 세션 잠금(<c>SessionCommandGate</c>)에는 풀릴 때의 알림이 없고, 메타데이터 전용 세션은 접속 정보·인증을 Core 가 다시 다뤄야 해서 다시 하기를 골랐다.
/// 다시 해도 넘으면 남은 일로 두었다가 다음 목록 조회가 갱신 간격을 기다리지 않고 바로 다시 시작한다. 갱신 시작·끝·건수·실패는 앱 로그(<see cref="Trace"/>)에 남긴다.
/// </para>
/// <para>
/// D-041 원칙: 뒤 갱신은 사용자의 실행 뒤에 줄을 서지 않는다. 질의를 시작하는(커서를 여는) 잠금은 기다리지 않고(0) 바쁘면 바로 다시 하기로 가며,
/// 세션 상태가 <see cref="SessionState.Busy"/> 이면 시도하지 않는다. 잠금을 기다려 주는 것은 이미 시작한 읽기를 이어 갈 때(Oracle 의 행마다 다시 잡기)뿐이다
/// (<see cref="SessionWait.BriefWithResume"/>·<see cref="SessionWait.Resume"/>). 줄을 서면 여러 문장 스크립트·결과 페이지 넘김 사이의 빈틈에 뒤 갱신이 끼어
/// 분 단위 전체 목록 읽기가 사용자의 다음 문장을 막는다.
/// </para>
/// <para>
/// 같은 <c>DbKey</c> 의 전체 갱신·유형 새로 고침·캐시 초기화는 한 잠금(<c>_refreshGates</c>)으로 차례를 지킨다: 겹치면 오래된 스냅샷이 새 결과를 지우거나 되살린다.
/// </para>
/// </summary>
public abstract partial class CachedMetadataProvider
{
    /// <summary>캐시로 답한 뒤 백그라운드 갱신을 다시 시작하는 기본 최소 간격.</summary>
    protected static readonly TimeSpan DefaultBackgroundRefreshInterval = TimeSpan.FromSeconds(60);

    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly IMetadataCache _cache;
    private readonly IEventBus _events;
    private readonly TimeSpan _backgroundRefreshInterval;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastRefresh = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _refreshGates = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TimeSpan> _refreshCost = new(StringComparer.Ordinal);

    /// <summary>
    /// 도는 중인 뒤 갱신(다시 하기 기다림 포함). DbKey 하나에 하나만. 어느 세션으로 할지는 그 안에 두고, 같은 DbKey 의 다른 세션이 목록을 물으면 그 세션으로 넘긴다.
    /// </summary>
    private readonly ConcurrentDictionary<string, BackgroundRun> _running = new(StringComparer.Ordinal);

    /// <summary>세션이 바빠 끝내지 못한 뒤 갱신(남은 일). 다음 목록 조회가 갱신 간격을 기다리지 않고 다시 시작한다.</summary>
    private readonly ConcurrentDictionary<string, byte> _pending = new(StringComparer.Ordinal);

    /// <param name="cache">객체 목록·상세 캐시. 여기서는 받아 두기만 한다(서버만 읽는 시험은 null 을 넘긴다).</param>
    /// <param name="events">변경 감지 알림(<see cref="MetadataInvalidated"/>)을 낼 버스.</param>
    /// <param name="backgroundRefreshInterval">캐시로 답한 뒤 백그라운드 갱신을 다시 시작하는 최소 간격. <see cref="Timeout.InfiniteTimeSpan"/> = 하지 않음(시험용).</param>
    protected CachedMetadataProvider(IMetadataCache cache, IEventBus events, TimeSpan backgroundRefreshInterval)
    {
        _cache = cache;
        _events = events;
        _backgroundRefreshInterval = backgroundRefreshInterval;

        // 세션이 닫히거나 끊기면 그 세션으로 다시 하기를 기다리던 뒤 갱신을 바로 깨운다(옛 세션에 묶여 같은 DbKey 의 새 세션 갱신을 막지 않게).
        events?.Subscribe<SessionClosed>(this, e => WakeRunsOf(e.SessionId));
        events?.Subscribe<SessionBroken>(this, e => WakeRunsOf(e.SessionId));
    }

    /// <summary>
    /// payload_json 형식 버전(맨 위 <c>"v"</c>). 다르면 캐시가 없는 것으로 본다. payload 는 Core 모델(<see cref="TableInfo"/>·<see cref="ProcedureInfo"/>)의 JSON 이라 기본값을 함께 쓴다.
    /// 2: 외래키 제약에 참조 키 이름(<see cref="ConstraintInfo.ReferencedConstraint"/>)을 더했다.
    /// 3: 테이블 편집기 메타데이터(TE-29) — 열 길이 기준·신원 속성, FK 삭제 규칙·참조 열, 인덱스 DESC·테이블스페이스·만든 제약·식, 테이블 종류·테이블스페이스·파티션 여부.
    /// 4: 테이블 저장 속성(<see cref="TableInfo.Storage"/>)·LOB 저장 절(<see cref="TableInfo.Lobs"/>)(설계 18.2), 파티션 정보(<see cref="TableInfo.Partitioning"/>, 18.4).
    /// 5: Oracle·Tibero 공급자가 저장 속성·LOB 저장 절을 실제로 채운다(T13c) — 4 로 저장된 캐시는 비어 있어 버린다.
    /// 6: 스키마 브라우저 표식 — 인덱스 파티션·UNUSABLE(<see cref="IndexInfo.IsPartitioned"/>·<see cref="IndexInfo.IsUnusable"/>), 제약 NOVALIDATE(<see cref="ConstraintInfo.IsValidated"/>),
    /// 객체 테이블(<see cref="TableKind.ObjectTable"/>).
    /// 한 DBMS 의 읽기만 바뀌어 그 DBMS 캐시만 버려야 하면 상속한 형식이 올린다.
    /// </summary>
    protected virtual int PayloadVersion => 6;

    /// <summary>
    /// 뒤 갱신이 이미 시작한 읽기를 이어 갈 때(Oracle: 커서를 연 뒤 행마다 잠금을 다시 잡을 때) 세션 잠금을 기다리는 한도. 이보다 오래 다른 명령(긴 실행 등)이
    /// 잠금을 쥐면 바쁨으로 멈추고 나중에 다시 한다. 0 이 아닌 까닭: 캐시로 답한 직후 트리·속성 창이 보내는 짧은 질의마다 분 단위 전체 목록 읽기가 끊기지 않게.
    /// 질의를 시작하는 잠금은 이 값과 상관없이 기다리지 않는다(D-041: 사용자 실행 뒤에 줄을 서지 않음. 줄을 서면 여러 문장 스크립트·결과 페이지 넘김 사이의
    /// 빈틈에 뒤 갱신이 먼저 잠금을 받아 사용자의 다음 문장이 분 단위로 기다린다).
    /// </summary>
    protected TimeSpan BackgroundBusyWait { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>바빠 멈춘 뒤 갱신을 다시 하기까지 처음 기다리는 시간. 다시 할 때마다 두 배(최대 1분).</summary>
    protected TimeSpan BackgroundRetryDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>바빠 멈춘 뒤 갱신을 다시 하는 최대 횟수. 넘으면 남은 일로 두고 다음 목록 조회 때 다시 시작한다.</summary>
    protected int BackgroundRetryLimit { get; set; } = 8;

    /// <summary>
    /// 서버에서 조건 <paramref name="q"/> 에 맞는 객체 목록을 읽는다. 빈 조건(<c>new ObjectQuery()</c>)이면 캐시에 넣을 서버 전체 목록이다.
    /// 행마다 <see cref="MetaObject.DbKey"/> = <c>s.DbKey</c>, <see cref="MetaObject.FetchedAt"/> = <paramref name="fetchedAt"/> 으로 채운다.
    /// </summary>
    protected abstract Task<IReadOnlyList<MetaObject>> FetchObjectsAsync(ISession s, ObjectQuery q, DateTimeOffset fetchedAt, CancellationToken ct);

    /// <summary>
    /// 백그라운드 갱신 실패 중 삼켜도 되는 것(세션이 닫혔거나 끊겼거나 바쁘다). 다음 조회 때 다시 시도한다.
    /// false 인 실패도 뒤 갱신은 앱 로그에 오류로 남기고 끝낸다(남은 일은 지운다: 같은 실패로 목록 조회마다 전체 갱신을 다시 시작하지 않게).
    /// </summary>
    protected abstract bool IsIgnorableBackgroundRefreshFailure(Exception ex);

    /// <summary>객체 이름 목록. 캐시가 있으면 캐시로 답하고 뒤에서 갱신을 시작한다. 캐시가 없으면 전체 목록을 한 번 받아 채운 뒤 답한다.</summary>
    public async Task<IReadOnlyList<DbObjectRef>> ListObjectsAsync(ISession s, ObjectQuery q, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(q);

        // 생성 시각은 캐시에 없다. 이 조건만 서버에 직접 묻는다.
        // INVALID 상태도 서버에 묻는다: 캐시의 상태는 마지막 갱신 때 값이라, 표를 지우거나 열을 바꿔 새로 INVALID 가 된 객체를 놓친다
        // (캐시로 답하면 「INVALID 만」 거르기가 비어 나온다). 서버 질의는 소유자·유형으로 좁혀 보내므로 작다.
        if (q.CreatedAfter is not null || q.InvalidOnly)
        {
            return ToRefs(await FetchObjectsAsync(s, q, DateTimeOffset.UtcNow, ct));
        }

        var source = await TryCacheAsync(() => _cache.GetSourceAsync(s.DbKey, ct));
        if (source?.RefreshedAt is { } refreshedAt)
        {
            var cached = await TryCacheAsync(() => _cache.GetObjectsAsync(s.DbKey, q.Owner, null, ct));
            if (cached is not null)
            {
                // 목록이 최대 유효기간(설정)을 넘었으면 읽는 데 걸린 시간에 맞춘 긴 간격을 기다리지 않는다(접속한 뒤 첫 조회에서 바로 다시 받는다).
                var maxAge = TryMaxAge();
                var stale = maxAge is { } max && max > TimeSpan.Zero && DateTimeOffset.UtcNow - refreshedAt > max;
                StartBackgroundRefresh(s, stale);
                return ToRefs(FilterCached(cached, q));
            }
        }

        // 캐시 없음: 전체 목록을 한 번 받아 캐시에 채운 뒤 거기서 답한다.
        var (all, _) = await RefreshObjectListCoreAsync(s, "캐시 없음", ct);
        return ToRefs(FilterCached(all, q));
    }

    /// <summary>객체 목록 캐시의 기준 시각(마지막 전체 목록, UTC). 캐시가 없거나 무효화됐거나 캐시를 못 쓰면 null.</summary>
    public async Task<DateTimeOffset?> GetObjectListRefreshedAtAsync(ISession s, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(s);
        return (await TryCacheAsync(() => _cache.GetSourceAsync(s.DbKey, ct)))?.RefreshedAt;
    }

    /// <summary>
    /// 캐시에서만 찾는다: 키 입력마다 불리므로 서버의 전체 목록을 읽지 않고 갱신도 시작하지 않는다(캐시는 <see cref="ListObjectsAsync"/> 가 채운다).
    /// 캐시로 답할 수 없으면 실패로 끝낸다: 빈 목록으로 답하면 부른 쪽 메모리에 남아 캐시가 찬 뒤에도 그 접두어의 후보가 나오지 않는다.
    /// </summary>
    /// <exception cref="InvalidOperationException">객체 목록 캐시가 아직 없다.</exception>
    public async Task<IReadOnlyList<DbObjectRef>> FindObjectsByPrefixAsync(ISession s, string namePrefix, int limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(namePrefix);
        var source = await TryCacheAsync(() => _cache.GetSourceAsync(s.DbKey, ct));
        var found = source?.RefreshedAt is null ? null : await TryCacheAsync(() => _cache.FindByPrefixAsync(s.DbKey, namePrefix, limit, ct));
        return found is null ? throw new InvalidOperationException("객체 목록 캐시가 아직 없습니다.") : ToRefs(found);
    }

    /// <summary>캐시의 객체 목록 최대 유효기간. 캐시가 없거나(시험) 읽지 못하면 null(기한 없음).</summary>
    private TimeSpan? TryMaxAge()
    {
        try
        {
            return _cache?.ObjectListMaxAge;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>캐시 오류는 기능을 막지 않는다(캐시는 언제든 다시 만들 수 있다). 취소는 그대로 전파한다.</summary>
    protected static async Task<T?> TryCacheAsync<T>(Func<Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            return await action();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return default;
        }
    }

    /// <summary>캐시에 있는 객체 행 하나(상세 payload 를 읽고 쓰는 자리). 유형이 비어 있으면 소유자·이름만 맞춘다. 없거나 캐시를 못 쓰면 null.</summary>
    protected async Task<MetaObject?> FindCachedAsync(ISession s, DbObjectRef obj, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(obj);
        var found = await TryCacheAsync(() => _cache.FindByPrefixAsync(s.DbKey, obj.Name, 500, ct));
        return found?.FirstOrDefault(o =>
            string.Equals(o.Owner, obj.Owner, StringComparison.Ordinal)
            && string.Equals(o.Name, obj.Name, StringComparison.Ordinal)
            && (string.IsNullOrEmpty(obj.ObjectType) || string.Equals(o.Type, obj.ObjectType, StringComparison.Ordinal)));
    }

    /// <summary>상세 <paramref name="value"/> 를 객체 행 <paramref name="row"/> 의 payload(<c>{"v": 버전, field: 값}</c>)로 저장한다. 캐시 오류는 삼킨다.</summary>
    protected async Task StorePayloadAsync<T>(ISession s, MetaObject? row, string field, T value, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (row is null)
        {
            return; // 목록에 없는 객체는 캐시 행이 없으므로 상세만 저장하지 않는다.
        }

        var payload = new Dictionary<string, object> { ["v"] = PayloadVersion, [field] = value! };
        var source = new MetaSource
        {
            DbKey = s.DbKey,
            ServerVersion = s.Server.Version,
            LastUsedAt = DateTimeOffset.UtcNow,
        };
        await TryCacheAsync(async () =>
        {
            await _cache.UpsertAsync(source, [row with { PayloadJson = JsonSerializer.Serialize(payload, Json) }], ct);
            return true;
        });
    }

    /// <summary>
    /// 객체들의 상세 캐시(payload)만 비운다: 목록 행은 그대로 둔다(트리를 다시 그리지 않는다, 알림도 내지 않는다). 통계 수집 뒤처럼 DDL 시각은 그대로인데
    /// 사전 값이 바뀐 때 쓴다. 다음 <see cref="IMetadataProvider.GetTableAsync"/> 는 서버를 다시 읽는다. 유형이 빈 것은 소유자·이름만 맞춘다.
    /// 목록에 없는 객체·캐시 오류는 그냥 지나간다.
    /// </summary>
    public async Task ForgetObjectDetailsAsync(ISession s, IReadOnlyList<DbObjectRef> objects, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(objects);
        foreach (var obj in objects)
        {
            var found = await TryCacheAsync(() => _cache.FindByPrefixAsync(s.DbKey, obj.Name, 500, ct));
            var rows = (found ?? []).Where(o => o.PayloadJson is not null
                && string.Equals(o.Owner, obj.Owner, StringComparison.Ordinal)
                && string.Equals(o.Name, obj.Name, StringComparison.Ordinal)
                && (string.IsNullOrEmpty(obj.ObjectType) || string.Equals(o.Type, obj.ObjectType, StringComparison.Ordinal))).ToList();
            if (rows.Count == 0)
            {
                continue;
            }

            var source = new MetaSource { DbKey = s.DbKey, ServerVersion = s.Server.Version, LastUsedAt = DateTimeOffset.UtcNow };
            await TryCacheAsync(async () =>
            {
                await _cache.UpsertAsync(source, [.. rows.Select(r => r with { PayloadJson = null })], ct);
                return true;
            });
        }
    }

    /// <summary>payload 에서 <paramref name="field"/> 를 읽는다. 형식 버전이 <see cref="PayloadVersion"/> 와 다르거나 깨졌으면 false.</summary>
    protected bool TryReadPayload<T>(string json, string field, out T? value)
    {
        ArgumentNullException.ThrowIfNull(json);
        value = default;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || v.GetInt32() != PayloadVersion
                || !doc.RootElement.TryGetProperty(field, out var element))
            {
                return false;
            }

            value = element.Deserialize<T>(Json);
            return value is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// SQL LIKE(<c>%</c>, <c>_</c>, 이스케이프 <c>\</c>) 를 정규식으로 옮긴다. 기본은 서버 쿼리와 같은 뜻(대소문자 구분)이다.
    /// <paramref name="ignoreCase"/> 는 주석처럼 대소문자가 섞인 글을 맞출 때 쓴다.
    /// </summary>
    public static Regex LikeToRegex(string like, bool ignoreCase = false)
    {
        ArgumentNullException.ThrowIfNull(like);
        var sb = new StringBuilder("^");
        for (var i = 0; i < like.Length; i++)
        {
            var ch = like[i];
            if (ch == '\\' && i + 1 < like.Length)
            {
                sb.Append(Regex.Escape(like[++i].ToString()));
            }
            else if (ch == '%')
            {
                sb.Append("(?s:.*)");
            }
            else if (ch == '_')
            {
                sb.Append("(?s:.)");
            }
            else
            {
                sb.Append(Regex.Escape(ch.ToString()));
            }
        }

        return new Regex(sb.Append('$').ToString(), RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None));
    }

    /// <summary>캐시 행 → 객체 참조(소유자·이름·유형).</summary>
    protected static DbObjectRef ToRef(MetaObject o)
    {
        ArgumentNullException.ThrowIfNull(o);
        return new(o.Owner, o.Name, o.Type);
    }

    private static List<DbObjectRef> ToRefs(IEnumerable<MetaObject> objects) => [.. objects.Select(ToRef)];

    private static IEnumerable<MetaObject> FilterCached(IEnumerable<MetaObject> cached, ObjectQuery q)
    {
        var types = q.ObjectTypes.Count == 0 ? null : new HashSet<string>(q.ObjectTypes, StringComparer.Ordinal);
        var pattern = q.NamePattern is null ? null : LikeToRegex(q.NamePattern);
        var result = cached.Where(o =>
            (q.Owner is null || string.Equals(o.Owner, q.Owner, StringComparison.Ordinal))
            && (types is null || types.Contains(o.Type))
            && (pattern is null || pattern.IsMatch(o.Name))
            && (q.ModifiedAfter is null || o.LastDdlTime > q.ModifiedAfter))
            .OrderBy(o => o.Owner, StringComparer.Ordinal)
            .ThenBy(o => o.Type, StringComparer.Ordinal)
            .ThenBy(o => o.Name, StringComparer.Ordinal);
        return q.Limit is { } limit ? result.Take(limit) : result;
    }
}
