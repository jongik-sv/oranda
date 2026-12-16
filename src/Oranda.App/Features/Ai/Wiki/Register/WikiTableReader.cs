using Oranda.App.Features.ConnectionManager;
using Oranda.App.Shell.Composition;
using Oranda.Core.Composition;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Language.Ai.References;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>SQL 이 쓰는 테이블·뷰를 DB 사전에서 읽은 결과.</summary>
/// <param name="Tables">읽은 테이블·뷰.</param>
/// <param name="Missing">사전에 없거나 권한이 없어 보이지 않는 이름 수.</param>
/// <param name="Error">중간에 그만둔 까닭(세션이 바쁨·끊김 등). 끝까지 읽었으면 null.</param>
public sealed record WikiTableRead(IReadOnlyList<TableInfo> Tables, int Missing, string? Error = null);

/// <summary>「DB 테이블 정보 포함」(설계 2026-12-16 결정 8·9): 이미 열린 접속의 사전만 읽는다. 접속을 열거나 행을 조회하지 않는다.</summary>
public interface IWikiTableReader
{
    /// <summary>이 접속의 사전을 읽을 수 없는 까닭. 읽을 수 있으면 null.</summary>
    string? BlockedReason(Guid? connectionId);

    /// <summary>문장들이 쓰는 테이블·뷰(시노님은 실제 대상으로)를 읽는다. 사전 오류는 예외가 아니라 결과에 담는다.</summary>
    Task<WikiTableRead> ReadAsync(Guid? connectionId, IReadOnlyCollection<string> statements, IProgress<(int Done, int Total)>? progress, CancellationToken ct);
}

/// <inheritdoc cref="IWikiTableReader"/>
[OrandaService(typeof(IWikiTableReader))]
public sealed class WikiTableReader : IWikiTableReader
{
    // 접속 서비스는 첫 접속 때 생긴다(시작 때 드라이버를 깨우지 않게): 만들 때가 아니라 쓸 때 꺼낸다.
    private readonly Func<IConnectionService?> _connections;
    private readonly Func<IMetadataProvider?> _metadata;

    public WikiTableReader(IServiceProvider services)
        : this(() => services.GetRegisteredOrDefault<IConnectionService>(), () => services.GetService(typeof(IMetadataProvider)) as IMetadataProvider)
    {
    }

    internal WikiTableReader(Func<IConnectionService?> connections, Func<IMetadataProvider?> metadata)
    {
        _connections = connections;
        _metadata = metadata;
    }

    /// <summary>레이아웃을 만들지 않는 소유자(DUAL·V$ 뷰 같은 DB 자체의 객체).</summary>
    private static readonly HashSet<string> SystemOwners = new(StringComparer.Ordinal) { "SYS", "SYSTEM", "PUBLIC" };

    public string? BlockedReason(Guid? connectionId) =>
        connectionId is null || connectionId == Guid.Empty ? WikiText.L(AutoRegisterText.TablesNoConnection)
        : SessionOf(connectionId) is null ? WikiText.L(AutoRegisterText.TablesNotConnected)
        : null;

    public async Task<WikiTableRead> ReadAsync(Guid? connectionId, IReadOnlyCollection<string> statements, IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(statements);
        if (SessionOf(connectionId) is not { } session || _metadata() is not { } metadata)
        {
            return new WikiTableRead([], 0, BlockedReason(connectionId) ?? WikiText.L(AutoRegisterText.TablesNotConnected));
        }

        return await Task.Run(() => ReadCoreAsync(metadata, session, statements, progress, ct), ct).ConfigureAwait(false);
    }

    private static async Task<WikiTableRead> ReadCoreAsync(IMetadataProvider metadata, ISession session, IReadOnlyCollection<string> statements, IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        var steps = new Dictionary<(string Owner, string Name), NameStep?>();
        var tables = new List<TableInfo>();
        var missing = 0;
        try
        {
            var written = statements.SelectMany(s => StatementReferenceExtractor.Extract(s).Objects).Where(o => !o.IsRemote).Distinct().ToList();
            var owner = (session.Server.SessionUser ?? session.Profile.User).ToUpperInvariant(); // 프록시로 들어왔으면 실제 사용자
            var seen = new HashSet<(string, string)>();
            for (var i = 0; i < written.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((i, written.Count));
                DbObjectRef target;
                try
                {
                    target = await SynonymResolver.ResolveAsync(StepAsync, new DbObjectRef(written[i].Owner ?? owner, written[i].Name, "TABLE"), written[i].Owner is not null).ConfigureAwait(false);
                }
                catch (SynonymResolutionException)
                {
                    missing++; // DB 링크 너머이거나 풀 수 없는 시노님
                    continue;
                }

                if (SystemOwners.Contains(target.Owner) || !seen.Add((target.Owner, target.Name)))
                {
                    continue;
                }

                if (await StepAsync(target.Owner, target.Name).ConfigureAwait(false) is null)
                {
                    missing++;
                    continue;
                }

                try
                {
                    tables.Add(await metadata.GetTableAsync(session, target, ct).ConfigureAwait(false));
                }
                catch (InvalidOperationException ex) when (ex is not SessionBusyException)
                {
                    missing++; // 이름은 보이지만 열을 읽을 권한이 없다
                }
            }

            progress?.Report((written.Count, written.Count));
            return new WikiTableRead(tables, missing);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // 드라이버마다 예외가 다르다. 레이아웃은 덤이라 읽은 만큼 쓰고 까닭을 알린다(쿼리 등록은 이어 간다).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return new WikiTableRead(tables, missing, ex.Message);
        }

        async Task<NameStep?> StepAsync(string stepOwner, string name)
        {
            ct.ThrowIfCancellationRequested();
            if (!steps.TryGetValue((stepOwner, name), out var step))
            {
                steps[(stepOwner, name)] = step = await metadata.GetNameStepAsync(session, stepOwner, name, ct).ConfigureAwait(false);
            }

            return step;
        }
    }

    private ISession? SessionOf(Guid? connectionId) =>
        connectionId is { } id && _connections() is { } connections && connections.SessionOf(id) is { } session
            && !connections.IsSessionBroken(session.Id) && session.State is not (SessionState.Broken or SessionState.Closed)
            ? session : null;
}
