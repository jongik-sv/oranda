using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Connection;
using Oranda.Core.Storage;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>
/// 개인 SQL 위키 일(등록의 채우기·넣기, 위키 점검)이 같이 쓰는 접속 판단. 한 곳에 두어 두 흐름의 판단이 어긋나지 않게 한다.
/// </summary>
internal static class WikiAiGate
{
    /// <summary>알고 있는 접속의 AI 허용 수준이 「끔」 이다: AI 를 돌리지 않는다. 접속이 없거나 알 수 없으면 거짓(가림으로 다룬다).</summary>
    public static bool AccessOff(ConnectionProfile? profile) => profile is not null && AiAccessPolicy.Effective(profile) == AiAccessLevel.Off;

    /// <summary>
    /// 업무 SQL 위키(<see cref="SqlWikiArea.SqlFolder"/>)를 돌릴 위키 항목: 같은 폴더의 항목 가운데 사용 확인을 받은 것(<see cref="AiWikiEntry.ConsentHash"/>)을 먼저, 없으면 첫 것.
    /// 등록(채우기·넣기 확인)·위키 점검·칩의 「내 SQL 위키만」·기본 업무 옮기기가 같은 항목을 고르게 한 곳에 둔다. 항목이 없으면 null.
    /// </summary>
    public static AiWikiEntry? EntryFor(AiWikiSettings wiki, SqlWikiArea area)
    {
        ArgumentNullException.ThrowIfNull(wiki);
        ArgumentNullException.ThrowIfNull(area);
        var entries = wiki.Entries.Where(e => WikiNames.SameFolder(e.Folder, area.SqlFolder)).ToList();
        return entries.FirstOrDefault(e => e.ConsentHash is not null) ?? entries.FirstOrDefault();
    }

    /// <summary>접속 프로필. 접속이 없으면 (null, 참). 저장소에 없거나 읽지 못하면 (null, 거짓) — 알 수 없는 접속(가리는 쪽·운영처럼).</summary>
    public static async Task<(ConnectionProfile? Profile, bool Known)> ProfileAsync(IConnectionStore? connections, Guid? id, CancellationToken ct)
    {
        if (id is not { } connectionId)
        {
            return (null, true);
        }

        if (connections is null)
        {
            return (null, false);
        }

        try
        {
            var document = await connections.LoadAsync(ct).ConfigureAwait(true);
            var profile = document.Value.Profiles.FirstOrDefault(p => p.Id == connectionId);
            return (profile, profile is not null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // 저장소를 못 읽으면 접속을 알 수 없는 쪽(가림·모든 값 체크)으로 이어 간다.
        catch (Exception)
#pragma warning restore CA1031
        {
            return (null, false);
        }
    }
}
