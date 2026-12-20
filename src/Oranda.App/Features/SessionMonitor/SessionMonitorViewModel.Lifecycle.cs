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

// SessionMonitorViewModel 의 일부: 모니터 전용 세션 열기·다른 접속으로 열기·닫기.
public sealed partial class SessionMonitorViewModel
{
    /// <summary>모니터 세션을 열고 첫 목록을 읽는다. 이미 열려 있으면 새로 고침만 한다.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        if (_session is not null)
        {
            await RefreshAsync(ct);
            return;
        }

        if (OpenSession is null)
        {
            StatusText = "모니터 세션을 열 수 없습니다(접속 정보 없음).";
            return;
        }

        ISession? session;
        try
        {
            session = await OpenSession(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusText = "모니터 세션을 열지 못했습니다: " + MonitorRows.FirstLine(ex.Message);
            return;
        }

        if (session is null)
        {
            StatusText = "모니터 세션을 열지 않았습니다.";
            return;
        }

        await AttachAsync(session, chosen: false, ct);
    }

    /// <summary>
    /// 「다른 접속으로 열기」. 고른 프로필의 전용 세션으로 바꾼다(메인 작업 접속은 그대로).
    /// 고른 계정도 V$ 뷰를 못 읽으면 이미 열려 있던 모니터 접속을 그대로 두고 알리기만 한다.
    /// </summary>
    public async Task OpenWithOtherAccountAsync(CancellationToken ct = default)
    {
        if (ChooseSession is null)
        {
            StatusText = "다른 접속으로 열 수 없습니다(접속 정보 없음).";
            return;
        }

        ISession? session;
        try
        {
            session = await ChooseSession(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusText = "모니터 세션을 열지 못했습니다: " + MonitorRows.FirstLine(ex.Message);
            return;
        }

        if (session is null)
        {
            if (_session is null)
            {
                StatusText = "모니터 세션을 열지 않았습니다.";
            }

            return;
        }

        await AttachAsync(session, chosen: true, ct);
    }

    /// <summary>열린 세션을 점검해 모니터 세션으로 삼는다. 권한이 없으면 닫고 안내 띠를 켠다(이미 열린 세션이 있으면 그대로 둔다).</summary>
    private async Task AttachAsync(ISession session, bool chosen, CancellationToken ct)
    {
        if (!session.Server.Capabilities.CanQueryPerformanceViews)
        {
            await ConnectionService.CloseAsync(session, timeout: CloseTimeout);
            if (_session is null)
            {
                Access.ShowDenied(session.Profile);
                Access.SetAccount(null);
            }

            StatusText = $"계정 '{session.Profile.User}' 은(는) v$session 을 읽을 권한이 없어 세션 모니터를 쓸 수 없습니다.";
            return;
        }

        var previous = Interlocked.Exchange(ref _session, session);
        IsOpen = true;
        Access.ClearNotice();
        Access.SetAccount(session.Profile);
        OnPropertyChanged(nameof(CanKill));
        OnPropertyChanged(nameof(CanTrace));
        UpdateKeys();
        if (chosen)
        {
            Remember?.Invoke(session.Profile);
        }

        if (previous is not null)
        {
            PostToUi(() =>
            {
                Sessions.Clear();
                BlockingRoots.Clear();
                SelectedSession = null;
            });
            await CloseSessionAsync(previous);
        }

        await RefreshAsync(ct);
    }

    /// <summary>세션을 쓰는 중인 작업이 끝나기를 기다린 뒤, UI 스레드를 붙들지 않고 제한 시간까지만 기다려 닫는다.</summary>
    private async Task CloseSessionAsync(ISession session)
    {
        await _gate.WaitAsync();
        try
        {
            await ConnectionService.CloseAsync(session, timeout: CloseTimeout);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>자동 새로 고침을 멈추고 모니터 세션을 닫는다.</summary>
    public async Task StopAsync()
    {
        AutoRefresh = false;
        StopLoop();
        var session = Interlocked.Exchange(ref _session, null);
        IsOpen = false;
        UpdateKeys();
        Access.SetAccount(null);
        if (session is not null)
        {
            await CloseSessionAsync(session);
        }
    }
}
