using System.Collections.Concurrent;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Shell.Composition;
using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Core.Grid;
using Oranda.Core.History;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Language.Editing;

namespace Oranda.App.Features.Execution;

/// <summary>
/// 코드 값 풀이(idea §2.4)의 서버 쪽. 결과 열이 어느 테이블 열인지는 외래키 따라가기(GRID-11)와 같은 규칙(FROM 절 분석, 안 되면 드라이버가 알려 준 출처)으로 찾고,
/// 메타데이터의 단일 열 외래키·부모 키·이름 열(<see cref="CodeNameRule.PickNameColumn"/>)로 풀이할 열을 정한다.
/// 이름은 <c>SELECT key, name FROM parent WHERE key IN (:k1…)</c> 를 바인드로만 실행 엔진(정책 관문 → 드라이버)에 보내 읽는다.
/// <para>
/// 세션: 결과를 만든 그 세션(사용자의 연결)을 같이 쓴다 — 읽기 전용 보조 연결은 없고, 새 연결은 비밀번호·운영 접속 수를 다시 다뤄야 한다.
/// SELECT 한 문장이라 사용자의 트랜잭션(잠금·미반영 변경)을 건드리지 않는다(같은 세션이라 반영 전 부모 행도 보인다).
/// 사용자 실행 뒤에 줄을 서지 않는다: 세션이 실행 중이면 보내지 않고 <see cref="SessionBusyException"/>, 명령 잠금도 기다리지 않는다
/// (<see cref="SessionWait.BriefWithResume"/>, 시작 0). 세션을 「실행 중」으로 표시하지 않는다(실행 단추·명령이 꺼지지 않게).
/// 앱이 대신 하는 질의라 이력·「마지막 실행」에 남기지 않는다(<see cref="ExecutionOptions.SkipHistory"/>).
/// </para>
/// <para>
/// 읽은 이름은 접속(<see cref="ISession.DbKey"/>)·부모 테이블·키 열·이름 열마다 앱이 켜져 있는 동안 기억해 같은 키를 다시 묻지 않는다
/// (거르기·서버 정렬로 다시 조회한 결과는 서버에 가지 않고 바로 풀이된다). 한 질의는 <see cref="Timeout"/> 을 넘으면 끊고 「시간 초과」.
/// </para>
/// </summary>
public sealed class CodeLookupRunner(ExecutionState state, Func<IExecutionService> execution, Func<IMetadataProvider?> metadata) : ICodeNameSource
{
    /// <summary>앱이 대신 실행하는 도우미 질의라 이력·「마지막 실행」에 남기지 않는다(정책 관문은 그대로 거친다).</summary>
    private static readonly ExecutionOptions Options = new() { Source = HistorySource.Editor, SkipHistory = true };

    /// <summary>질의 하나(메타데이터 읽기 포함)의 상한.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>부모 테이블 하나마다 기억하는 키 수의 상한(넘으면 그 테이블의 기억을 비우고 다시 쌓는다).</summary>
    internal const int MaxCachedKeys = 50_000;

    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, string?>> _cache = new(StringComparer.Ordinal);

    /// <summary>앱 조립용: 실행 엔진·메타데이터 제공자는 부를 때 해석한다(시작 때 Oracle 어셈블리를 깨우지 않게). 상태는 버스마다 하나인 것.</summary>
    public static CodeLookupRunner Create(ServiceContainer container)
    {
        ArgumentNullException.ThrowIfNull(container);
        var state = ExecutionState.For(container.GetService<IEventBus>());
        return new CodeLookupRunner(
            state,
            () =>
            {
                ExecutionCommands.EnsureEngineServices(container, state);
                return container.GetRequiredService<IExecutionService>();
            },
            () => container.GetService<IMetadataProvider>());
    }

    public async Task<IReadOnlyList<CodeLookupColumn>> PlanAsync(ISession session, SqlStatement query, IReadOnlyList<ResultColumn> columns, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(columns);
        if (query.Kind != StatementKind.Query || metadata() is not { } meta)
        {
            return [];
        }

        var sources = ResolveColumns(query.Text, columns, (session.Server.SessionUser ?? session.Profile.User).ToUpperInvariant());
        if (sources.All(s => s is null))
        {
            return [];
        }

        var plan = new List<CodeLookupColumn>();
        await RunQuietlyAsync(session, async token =>
        {
            var tables = new Dictionary<DbObjectRef, TableInfo?>();
            for (var i = 0; i < columns.Count; i++)
            {
                if (sources[i] is not { } source || !CodeNameRule.IsKeyKind(columns[i].Kind))
                {
                    continue;
                }

                var child = await TableAsync(meta, session, tables, source.Table, token).ConfigureAwait(true);
                var fk = child?.Constraints.FirstOrDefault(c => c.Kind == ConstraintKind.ForeignKey && c.ReferencedTable is not null
                                                                 && c.Columns.Count == 1
                                                                 && string.Equals(c.Columns[0], source.Column, StringComparison.OrdinalIgnoreCase));
                if (fk?.ReferencedTable is not { } parentRef || await TableAsync(meta, session, tables, parentRef, token).ConfigureAwait(true) is not { } parent)
                {
                    continue;
                }

                if (RelatedRowsRunner.ReferencedKey(parent, fk) is not { Columns.Count: 1 } key
                    || CodeNameRule.PickNameColumn(parent, key.Columns) is not { } name)
                {
                    continue;
                }

                plan.Add(new CodeLookupColumn(i, parentRef, key.Columns[0], name.Name, columns[i].Kind == ColumnDataKind.Number));
            }

            return 0;
        }, ct).ConfigureAwait(true);
        return plan;
    }

    public async Task<IReadOnlyDictionary<string, string?>> LookupAsync(ISession session, CodeLookupColumn column, IReadOnlyList<CodeKey> keys, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(keys);
        var cache = _cache.GetOrAdd(CacheKey(session, column), _ => new ConcurrentDictionary<string, string?>(StringComparer.Ordinal));
        var answer = new Dictionary<string, string?>(StringComparer.Ordinal);
        var missing = new List<CodeKey>();
        foreach (var key in keys)
        {
            if (cache.TryGetValue(key.Normalized, out var name))
            {
                answer[key.Normalized] = name;
            }
            else if (!answer.ContainsKey(key.Normalized) && missing.All(m => m.Normalized != key.Normalized))
            {
                missing.Add(key);
            }
        }

        if (missing.Count == 0)
        {
            return answer;
        }

        var (stmt, binds) = CodeNameRule.BuildQuery(column, missing);
        var read = await RunQuietlyAsync(session, token => ReadNamesAsync(session, stmt, binds, column.Numeric, token), ct).ConfigureAwait(true);
        if (cache.Count + missing.Count > MaxCachedKeys)
        {
            cache.Clear();
        }

        foreach (var key in missing)
        {
            var name = read.GetValueOrDefault(key.Normalized);
            cache[key.Normalized] = name; // 부모 행이 없는 키도 기억한다(다시 묻지 않게)
            answer[key.Normalized] = name;
        }

        return answer;
    }

    /// <summary>
    /// 결과 열마다 그 열이 온 테이블과 열 이름(모르면 null). 외래키 따라가기와 같은 규칙: FROM 절을 분석해 맞추고(별칭·조인),
    /// 맞추지 못한 열은 드라이버가 알려 준 출처를 쓴다. 인라인 뷰·DB 링크 테이블·식은 빼고, 스키마를 적지 않은 테이블은 <paramref name="defaultOwner"/>.
    /// </summary>
    internal static CodeColumnSource?[] ResolveColumns(string sql, IReadOnlyList<ResultColumn> columns, string defaultOwner)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var result = new CodeColumnSource?[columns.Count];
        var shape = SelectAnalyzer.Analyze(sql);
        if (shape.Block == EditBlockReason.None && shape.Tables.Count > 0)
        {
            var mapped = RowEditPlanner.MapColumns(shape, columns);
            for (var i = 0; i < columns.Count && i < mapped.Count; i++)
            {
                if (mapped[i] is { Table: { IsInlineView: false, IsRemote: false, Name: { Length: > 0 } name } table, Column: { Length: > 0 } column }
                    && !string.Equals(column, "ROWID", StringComparison.OrdinalIgnoreCase))
                {
                    result[i] = new CodeColumnSource(new DbObjectRef(table.Owner ?? defaultOwner, name, "TABLE"), column);
                }
            }
        }

        for (var i = 0; i < columns.Count; i++)
        {
            var c = columns[i];
            if (result[i] is null && c.BaseTable is { Length: > 0 } baseTable && c.BaseColumn is { Length: > 0 } baseColumn)
            {
                result[i] = new CodeColumnSource(new DbObjectRef(c.BaseOwner is { Length: > 0 } o ? o : defaultOwner, baseTable, "TABLE"), baseColumn);
            }
        }

        return result;
    }

    private static string CacheKey(ISession session, CodeLookupColumn column) =>
        string.Join('|', session.DbKey, column.Parent.Owner, column.Parent.Name, column.KeyColumn, column.NameColumn);

    private static async Task<TableInfo?> TableAsync(IMetadataProvider meta, ISession session, Dictionary<DbObjectRef, TableInfo?> seen, DbObjectRef table,
                                                     CancellationToken ct)
    {
        if (seen.TryGetValue(table, out var known))
        {
            return known;
        }

        TableInfo? info;
        try
        {
            info = await meta.GetTableAsync(session, table, ct).ConfigureAwait(true);
        }
        catch (Exception e) when (e is not (OperationCanceledException or SessionBusyException))
        {
            info = null; // 시노님·권한 없는 테이블 등: 그 열만 풀이하지 않는다
        }

        seen[table] = info;
        return info;
    }

    private async Task<Dictionary<string, string?>> ReadNamesAsync(ISession session, SqlStatement stmt, Dictionary<string, BindValue> binds, bool numeric,
                                                                  CancellationToken ct)
    {
        var exec = execution();
        var result = await Task.Run(() => exec.ExecuteAsync(session, stmt, binds, Options, ct), CancellationToken.None).ConfigureAwait(true);
        var rs = await GridFilterRunner.TakeResultAsync(result, ct, "풀이 질의가 결과를 돌려주지 않았습니다.").ConfigureAwait(true);
        var names = new Dictionary<string, string?>(StringComparer.Ordinal);
        try
        {
            var keyNumeric = numeric || rs.Columns is [{ Kind: ColumnDataKind.Number }, ..];
            for (var p = 0; ; p++)
            {
                var page = await rs.GetPageAsync(p, ct).ConfigureAwait(true);
                if (page.Columns.Count >= 2)
                {
                    for (var i = 0; i < page.RowCount; i++)
                    {
                        if (CodeNameRule.NormalizeKey(page.Columns[0][i], keyNumeric) is { } key)
                        {
                            names[key] = page.Columns[1][i] is { } v and not DBNull ? Convert.ToString(v, System.Globalization.CultureInfo.CurrentCulture) : null;
                        }
                    }
                }

                if (page.IsLast || page.RowCount == 0 || rs.IsComplete)
                {
                    break;
                }
            }
        }
        finally
        {
            await rs.DisposeAsync().ConfigureAwait(true);
        }

        return names;
    }

    /// <summary>
    /// 세션이 쉬고 있을 때만, 명령 잠금을 기다리지 않고(<see cref="SessionWait.BriefWithResume"/>) 상한 시간 안에서 일을 한다.
    /// 실행 중이면 <see cref="SessionBusyException"/>, 끊긴 세션은 이유를 담은 예외, 상한을 넘기면 <see cref="TimeoutException"/>.
    /// </summary>
    private async Task<T> RunQuietlyAsync<T>(ISession session, Func<CancellationToken, Task<T>> body, CancellationToken ct)
    {
        if (session.State is SessionState.Broken or SessionState.Closed || state.IsBroken(session.Id))
        {
            throw new InvalidOperationException("세션이 끊겼습니다.");
        }

        if (session.State == SessionState.Busy || state.IsBusy(session.Id))
        {
            throw new SessionBusyException();
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            using (SessionWait.BriefWithResume(TimeSpan.Zero, TimeSpan.FromSeconds(1)))
            {
                return await body(timeout.Token).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("시간 초과");
        }
    }
}

/// <summary>결과 열 하나가 온 테이블과 그 테이블의 열 이름.</summary>
internal sealed record CodeColumnSource(DbObjectRef Table, string Column);
