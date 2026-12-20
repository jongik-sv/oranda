using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Shell;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Core.History;
using Oranda.Core.Metadata;
using Oranda.Core.Monitoring;
using Oranda.Core.Monitoring.Providers;
using Oranda.Core.Sessions;
using Oranda.Core.Shell;

namespace Oranda.App.Features.SessionMonitor;

// SessionMonitorViewModel 의 일부: 고른 세션의 상세 읽기와 글자 표 만들기.
public sealed partial class SessionMonitorViewModel
{
    /// <summary>선택한 세션의 상세(현재·직전 SQL, 실제 계획, 트랜잭션, 잠금, 통계).</summary>
    public Task LoadDetailAsync(CancellationToken ct = default)
    {
        if (SelectedSession is not { } item)
        {
            return Task.CompletedTask;
        }

        return RunAsync(async (monitor, session) =>
        {
            var detail = await monitor.GetSessionDetailAsync(session, item.Row.Key, ct);
            PostToUi(() =>
            {
                Detail = detail;
                DetailText = FormatDetail(detail);
            });
        }, ct);
    }

    /// <summary>상세를 글자 표로 만든다(상세 탭).</summary>
    public static string FormatDetail(SessionDetail detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        var sb = new StringBuilder();
        var r = detail.Session;
        sb.Append(CultureInfo.InvariantCulture, $"SID {r.Key.Sid}, SERIAL# {r.Key.Serial}, 인스턴스 {r.Key.InstanceId} · {r.Username ?? "-"} · {r.Status}").AppendLine();
        sb.Append("대기: ").Append(r.Event ?? "-").Append(" (").Append(r.WaitClass ?? "-").Append(')').AppendLine();
        sb.AppendLine();
        sb.Append("[현재 SQL] ").AppendLine(r.SqlId ?? "-");
        sb.AppendLine(detail.CurrentSqlText ?? "(없음)");
        sb.AppendLine();
        sb.Append("[직전 SQL] ").AppendLine(r.PrevSqlId ?? "-");
        sb.AppendLine(detail.PreviousSqlText ?? "(없음)");
        foreach (var section in detail.Sections)
        {
            sb.AppendLine();
            sb.Append('[').Append(section.Title).AppendLine("]");
            // 이 DBMS 에 원본이 없는 구획(Tibero 의 대기 이력 등)은 질의하지 않고 빈 구획 + 이유로 온다 — 「없음」 대신 이유를 보인다.
            AppendTable(sb, section, detail.UnavailableSections.TryGetValue(section.Title, out var why) ? why : null);
        }

        return sb.ToString();
    }

    private static void AppendTable(StringBuilder sb, DetailSection section, string? unavailableReason = null)
    {
        if (section.Rows.Count == 0)
        {
            sb.AppendLine(string.IsNullOrWhiteSpace(unavailableReason) ? "(없음)" : "(없음 — " + unavailableReason.Trim() + ")");
            return;
        }

        if (section.Columns.Count == 1)
        {
            foreach (var row in section.Rows)
            {
                sb.AppendLine(Cell(row.Count > 0 ? row[0] : null));
            }

            return;
        }

        var widths = section.Columns.Select((c, i) => Math.Min(40, Math.Max(c.Length,
            section.Rows.Max(row => i < row.Count ? Cell(row[i]).Length : 0)))).ToArray();
        sb.AppendLine(string.Join("  ", section.Columns.Select((c, i) => c.PadRight(widths[i]))).TrimEnd());
        foreach (var row in section.Rows)
        {
            sb.AppendLine(string.Join("  ", widths.Select((w, i) => Cut(i < row.Count ? Cell(row[i]) : string.Empty, w).PadRight(w))).TrimEnd());
        }
    }

    private static string Cell(object? v) => v switch
    {
        null => string.Empty,
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? string.Empty,
    };

    private static string Cut(string s, int width) => s.Length <= width ? s : s[..(width - 1)] + "…";
}
