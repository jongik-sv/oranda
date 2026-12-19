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

// SessionMonitorViewModel 의 일부: 고른 세션 종료(KILL)·연결 끊기·SQL 트레이스와 그 확인.
public sealed partial class SessionMonitorViewModel
{
    /// <summary>선택한 세션을 종료(KILL)한다. 대상 정보를 보여 주는 확인 뒤, 실행 엔진의 위험 명령 확인을 거친다.</summary>
    public Task KillAsync(bool immediate, CancellationToken ct = default) =>
        ChangeSessionAsync(immediate ? "세션 종료(KILL IMMEDIATE)" : "세션 종료(KILL)", async (monitor, session, row) =>
            await monitor.KillAsync(session, row.Key, immediate, ct), ct, row => PreviewKillTarget(row.Key, immediate));

    /// <summary>서비스가 KILL 로 보낼 재입력 이름(보내지 않는다). 서비스·세션이 없거나 미리보기를 지원하지 않으면 null.</summary>
    private string? PreviewKillTarget(SessionKey key, bool immediate)
    {
        if (_session is not { } session)
        {
            return null;
        }

        var monitor = _monitor ??= _services?.GetService(typeof(IMonitorService)) as IMonitorService;
        try
        {
            return monitor?.PreviewKill(session, key, immediate).DangerousTarget;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>선택한 세션의 연결을 끊는다(DISCONNECT, <c>POST_TRANSACTION</c> 또는 <c>IMMEDIATE</c>).</summary>
    public Task DisconnectAsync(bool immediate, CancellationToken ct = default) =>
        ChangeSessionAsync(immediate ? "세션 연결 끊기(DISCONNECT IMMEDIATE)" : "세션 연결 끊기(DISCONNECT POST_TRANSACTION)", async (_, session, row) =>
        {
            var exec = Execution ?? _services?.GetService(typeof(IExecutionService)) as IExecutionService
                ?? throw new InvalidOperationException("실행 엔진이 없습니다.");
            // 이 DBMS·버전에 문장이 없으면 던진다 — 목록 아래 실패 안내(ChangeSessionAsync 의 기존 실패 경로)에 이유가 보인다.
            var stmt = SessionMonitorCommands.DisconnectStatement(_services, session, row.Key, immediate, session.Server.IsRac)
                ?? throw new InvalidOperationException(CatalogRouting.Unavailable(session));
            var result = await exec.ExecuteAsync(session, stmt, new Dictionary<string, BindValue>(),
                new ExecutionOptions { Source = HistorySource.Monitor }, ct);
            switch (result.Status)
            {
                case ExecutionStatus.Cancelled:
                    throw new OperationCanceledException();
                case ExecutionStatus.Denied:
                    throw new UnauthorizedAccessException(result.Policy?.Message ?? "정책 관문이 막았습니다.");
                case ExecutionStatus.Failed:
                    throw new InvalidOperationException(result.Error?.Message ?? "실행하지 못했습니다.");
            }
        }, ct);

    /// <summary>선택한 세션의 SQL 트레이스를 켜거나 끈다. 켜면 트레이스 파일 경로를 보여 준다.</summary>
    public Task SetTraceAsync(bool enable, CancellationToken ct = default)
    {
        if (SelectedSession is not { } item)
        {
            return Task.CompletedTask;
        }

        var options = new TraceOptions { Waits = TraceWaits, Binds = TraceBinds };
        return RunAsync(async (monitor, session) =>
        {
            var path = await monitor.SetTraceAsync(session, item.Row.Key, enable, options, ct);
            PostToUi(() =>
            {
                TracePath = path;
                StatusText = enable
                    ? $"SID {item.Row.Key.Sid} 트레이스를 켰습니다. 파일: {path ?? "(알 수 없음)"}"
                    : $"SID {item.Row.Key.Sid} 트레이스를 껐습니다.";
            });
        }, ct);
    }

    /// <summary>Kill·Disconnect 확인 대화상자에 보일 대상 세션 정보.</summary>
    public static string DescribeTarget(SessionRow row, string action, string? retypeName = null)
    {
        ArgumentNullException.ThrowIfNull(row);
        var sb = new StringBuilder();
        sb.Append("다음 세션에 ").Append(action).AppendLine(" 을(를) 보냅니다.");
        sb.Append(CultureInfo.InvariantCulture, $"SID {row.Key.Sid}, SERIAL# {row.Key.Serial}, 인스턴스 {row.Key.InstanceId}").AppendLine();
        if (LockMonitor.LockText.KillTargetNote(row.Key, retypeName) is { } note)
        {
            sb.Append("재입력 이름: ").AppendLine(note);
        }

        sb.Append("사용자: ").Append(row.Username ?? "-").Append(" / OS: ").Append(row.OsUser ?? "-").AppendLine();
        sb.Append("머신: ").Append(row.Machine ?? "-").AppendLine();
        sb.Append("프로그램: ").Append(row.Program ?? "-").Append(" / 모듈: ").Append(row.Module ?? "-").AppendLine();
        sb.Append("상태: ").Append(row.Status).Append(" / SQL ID: ").Append(row.SqlId ?? "-");
        return sb.ToString();
    }

    private async Task ChangeSessionAsync(string action, Func<IMonitorService, ISession, SessionRow, Task> change, CancellationToken ct,
        Func<SessionRow, string?>? previewRetypeName = null)
    {
        if (SelectedSession is not { } item)
        {
            return;
        }

        if (Confirm is null || !await Confirm(DescribeTarget(item.Row, action, previewRetypeName?.Invoke(item.Row))))
        {
            StatusText = $"{action} 을(를) 취소했습니다.";
            return;
        }

        var done = false;
        await RunAsync(async (monitor, session) =>
        {
            await change(monitor, session, item.Row);
            done = true;
        }, ct, isSessionChange: true);

        if (done)
        {
            await RefreshAsync(ct);
            PostToUi(() => StatusText = $"SID {item.Row.Key.Sid}: {action} 을(를) 마쳤습니다.");
        }
    }
}
