using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.ExecutionPlan;
using Oranda.App.Features.SessionMonitor;
using Oranda.App.Shell;
using Oranda.App.Shell.Features;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Language.Errors;
using Oranda.Core.History;
using Oranda.Core.Monitoring;
using Oranda.Core.Monitoring.Providers;
using Oranda.Core.Plans;
using Oranda.Core.Sessions;
using Oranda.Core.Settings;
using Oranda.Core.Shell;

namespace Oranda.App.Features.LockMonitor;

public sealed partial class LockMonitorViewModel
{
    /// <summary>「실제 계획」: 대기자 SQL(없으면 보유자 SQL)의 커서 계획을 계획 창에.</summary>
    public Task ShowPlanAsync(CancellationToken ct = default)
    {
        var (holder, waiter) = SelectedPair;
        var sqlId = waiter?.Node.SqlId ?? holder?.CurrentOrPreviousSqlId;
        if (string.IsNullOrEmpty(sqlId) || ShowPlan is not { } show)
        {
            return Task.CompletedTask;
        }

        return RunAsync((_, session) => show(session, new CursorRef(sqlId), ct), ct, reportAsBanner: false);
    }

    /// <summary>「편집기로 열기」: 보유자·대기자 SQL 을 새 SQL 탭에(실행하지 않는다).</summary>
    public void OpenSqlInEditor()
    {
        var text = SqlForCopy();
        if (text.Length == 0)
        {
            return;
        }

        if (OpenEditor is { } open)
        {
            open(text);
        }
        else
        {
            SqlEditor.SqlEditorHost.Current.NewDocument(text).Title = "Lock 모니터 SQL";
        }
    }

    /// <summary>글을 새 SQL 탭에 넣는다(실행하지 않는다). 데드락 기록 Enter 가 쓴다.</summary>
    public void OpenTextInEditor(string text, string title)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (OpenEditor is { } open)
        {
            open(text);
        }
        else
        {
            SqlEditor.SqlEditorHost.Current.NewDocument(text).Title = title;
        }
    }

    /// <summary>SQL 탭의 보유자·대기자 SQL(주석 머리 포함).</summary>
    public string SqlForCopy()
    {
        var parts = new List<string>();
        if (HolderSql is { } h)
        {
            parts.Add("-- " + HolderCaption + "\n" + h.TrimEnd() + ";");
        }

        if (WaiterSql is { } w)
        {
            parts.Add("-- " + WaiterCaption + "\n" + w.TrimEnd() + ";");
        }

        return string.Join("\n\n", parts);
    }

    // ---- 복사·CSV ----------------------------------------------------------------------------

    /// <summary>「복사」: 대기 트리와 잠금 목록을 TSV 로(머리글 포함, 트리는 들여쓰기).</summary>
    public string BuildCopyText()
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join('\t', "세션", "사용자", "상태", "대기", "이벤트", "객체", "sql_id"));
        foreach (var t in _allTree)
        {
            sb.AppendLine(string.Join('\t', new string(' ', t.Depth * 2) + t.KeyText, LockText.Tsv(t.Username), t.StatusText, t.WaitText,
                LockText.Tsv(t.EventText), LockText.Tsv(t.ObjectText), LockText.Tsv(t.SqlText)));
        }

        sb.AppendLine();
        sb.AppendLine(string.Join('\t', LockItem.Columns));
        foreach (var l in Locks)
        {
            sb.AppendLine(string.Join('\t', l.Cells.Select(c => LockText.Tsv(c as string))));
        }

        return sb.ToString();
    }

    /// <summary>「CSV 내보내기」: 잠금 목록(머리글 + 행, RFC 4180 따옴표).</summary>
    public string BuildLocksCsv()
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(',', LockItem.Columns.Select(LockText.Csv))).Append("\r\n");
        foreach (var l in Locks)
        {
            sb.Append(string.Join(',', l.Cells.Select(c => LockText.Csv(c as string)))).Append("\r\n");
        }

        return sb.ToString();
    }

    public static string SuggestedCsvName => string.Create(CultureInfo.InvariantCulture, $"locks-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
}
