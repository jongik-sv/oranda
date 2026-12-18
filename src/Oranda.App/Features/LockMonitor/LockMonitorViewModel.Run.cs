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
    // ---- 공통 -------------------------------------------------------------------------------

    /// <summary>모니터 세션에서 한 번에 하나씩 실행한다. 성공하면 true. 실패는 띠(목록 읽기) 또는 상태 줄(동작)에 보인다.</summary>
    private async Task<bool> RunAsync(Func<IMonitorService, ISession, Task> work, CancellationToken ct, bool reportAsBanner = true, bool isSessionChange = false)
    {
        if (_session is not { } session)
        {
            StatusText = "모니터 세션이 열려 있지 않습니다.";
            return false;
        }

        var monitor = _monitor ??= _services?.GetService(typeof(IMonitorService)) as IMonitorService;
        if (monitor is null)
        {
            StatusText = "모니터 서비스가 없습니다.";
            return false;
        }

        try
        {
            await _gate.WaitAsync(ct);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException)
        {
            return false;
        }

        try
        {
            await work(monitor, session);
            return true;
        }
        catch (OperationCanceledException)
        {
            PostToUi(() => StatusText = "취소했습니다.");
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PostToUi(() => ShowFailure(ex, session, reportAsBanner, isSessionChange));
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void ShowFailure(Exception ex, ISession session, bool banner, bool isSessionChange = false)
    {
        var message = MonitorRows.FirstLine(ex.Message);
        if (isSessionChange && MonitorAccessState.IsPrivilegeError(ex))
        {
            // 종료·연결 끊기는 목록을 읽을 권한(SELECT_CATALOG_ROLE)이 아니라 ALTER SYSTEM 이 모자란 것이다 — 목록·새로 고침은 그대로 두고 상태 줄에만 알린다.
            StatusText = "세션 종료 권한(ALTER SYSTEM)이 없습니다 · " + (OraCode(message) ?? message);
            return;
        }

        if (MonitorAccessState.IsPrivilegeError(ex))
        {
            AutoRefresh = false;
            ClearData();
            Access.ShowDenied(session.Profile);
            State = LockViewState.Denied;
            StatusText = "권한 없음 · " + (OraCode(message) ?? message);
            UpdateKeys();
            return;
        }

        if (!banner)
        {
            StatusText = message;
            return;
        }

        var broken = IsDisconnect(ex) || session.State == SessionState.Broken;
        ErrorIsDisconnect = broken;
        ErrorText = broken
            ? $"모니터 세션이 끊겼습니다 — {message}. 자동 새로 고침을 멈췄습니다."
            : $"잠금 정보를 읽지 못했습니다 — {message}";
        if (broken)
        {
            AutoRefresh = false;
        }

        IsStale = _snapshot is not null;
        if (_snapshot is null && State == LockViewState.Loading)
        {
            State = LockViewState.Empty;
            EmptyHint = "F5 로 다시 읽습니다.";
        }

        StatusText = broken ? "끊김" : "오류 · " + (OraCode(message) ?? message);
        StatusRight = _snapshot is { } s
            ? $"마지막으로 읽은 {s.CollectedAt.ToLocalTime():HH:mm:ss} 자료를 흐리게 보입니다"
            : string.Empty;
    }

    private void ClearError()
    {
        ErrorText = null;
        ErrorIsDisconnect = false;
        IsStale = false;
    }

    private static bool IsDisconnect(Exception ex) => DbErrorClassification.IsDisconnected(ex);

    private static string? OraCode(string message) => DbErrorClassification.CodeOf(message);
}
