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
    // ---- 자동 새로 고침 ------------------------------------------------------------------------

    partial void OnRefreshSecondsChanged(int value)
    {
        var clamped = Math.Clamp(value, MinRefreshSeconds, MaxRefreshSeconds);
        if (clamped != value)
        {
            RefreshSeconds = clamped;
        }
    }

    partial void OnAutoRefreshChanged(bool value)
    {
        StopLoop();
        if (value && !_disposed)
        {
            var cts = new CancellationTokenSource();
            _autoLoop = cts;
            _ = LoopAsync(cts.Token);
        }

        NextRefreshIn = 0;
        UpdateKeys();
    }

    private void StopLoop()
    {
        if (Interlocked.Exchange(ref _autoLoop, null) is { } cts)
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                for (var left = Math.Clamp(RefreshSeconds, MinRefreshSeconds, MaxRefreshSeconds); left > 0; left--)
                {
                    var l = left;
                    PostToUi(() => NextRefreshIn = l);
                    await Task.Delay(TimeSpan.FromSeconds(1), ct);
                }

                if (_session is not null)
                {
                    await ReadAsync(keepDetail: true, ct);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 멈춤.
        }
    }

    partial void OnNextRefreshInChanged(int value)
    {
        if (!IsBusy)
        {
            UpdateStatusRight();
        }
    }
}
