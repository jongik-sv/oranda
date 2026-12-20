using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.Core.Monitoring;

namespace Oranda.App.Features.SessionMonitor;

/// <summary>세션 목록 한 줄.</summary>
public sealed partial class SessionItem(SessionRow row) : ObservableObject
{
    private static readonly (string Name, string Short)[] DeltaNames =
    [
        ("CPU used by this session", "CPU"),
        ("session logical reads", "LIO"),
        ("physical reads", "PIO"),
        ("execute count", "EXEC"),
        ("redo size", "REDO"),
    ];

    [ObservableProperty]
    private bool _showDeltas;

    public SessionRow Row { get; } = row;

    public string KeyText => Row.Key.InstanceId == 1
        ? string.Create(CultureInfo.InvariantCulture, $"{Row.Key.Sid},{Row.Key.Serial}")
        : string.Create(CultureInfo.InvariantCulture, $"{Row.Key.Sid},{Row.Key.Serial},@{Row.Key.InstanceId}");

    public string Username => Row.Username ?? "(백그라운드)";

    public string Status => Row.Status;

    public string Event => Row.Event ?? string.Empty;

    public string SqlId => Row.SqlId ?? string.Empty;

    public string Program => Row.Program ?? string.Empty;

    public string Machine => Row.Machine ?? string.Empty;

    public string Module => Row.Module ?? string.Empty;

    public string Elapsed => Row.LastCallElapsedSeconds is { } s ? s.ToString(CultureInfo.InvariantCulture) + "s" : string.Empty;

    public string BlockedBy => Row.BlockingSession is { } b ? b.Sid.ToString(CultureInfo.InvariantCulture) : string.Empty;

    public bool IsBlocked => Row.BlockingSession is not null;

    /// <summary>델타 모드일 때 직전 조회 대비 증가량(0 이 아닌 것만).</summary>
    public string DeltaText => !ShowDeltas
        ? string.Empty
        : string.Join(" ", DeltaNames
            .Where(d => Row.Deltas.TryGetValue(d.Name, out var v) && v != 0)
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Short}+{Row.Deltas[d.Name]}")));

    partial void OnShowDeltasChanged(bool value) => OnPropertyChanged(nameof(DeltaText));
}

/// <summary>블로킹 트리 노드(뿌리 = 최종 블로커).</summary>
public sealed class BlockingItem(BlockingNode node)
{
    public BlockingNode Node { get; } = node;

    public IReadOnlyList<BlockingItem> Children { get; } = [.. node.Waiters.Select(w => new BlockingItem(w))];

    public string Title
    {
        get
        {
            var n = Node;
            var sb = new StringBuilder();
            sb.Append(CultureInfo.InvariantCulture, $"SID {n.Session.Sid},{n.Session.Serial}");
            if (n.Session.InstanceId != 1)
            {
                sb.Append(CultureInfo.InvariantCulture, $" @{n.Session.InstanceId}");
            }

            sb.Append("  ").Append(n.Username ?? "-");
            if (n.Event is { Length: > 0 } e)
            {
                sb.Append("  ").Append(e);
                if (n.SecondsInWait is { } s)
                {
                    sb.Append(CultureInfo.InvariantCulture, $" ({s}s)");
                }
            }

            if (n.LockedObject is { Length: > 0 } o)
            {
                sb.Append("  ← ").Append(o);
            }

            if (n.SqlId is { Length: > 0 } q)
            {
                sb.Append("  SQL ").Append(q);
            }

            return sb.ToString();
        }
    }
}
