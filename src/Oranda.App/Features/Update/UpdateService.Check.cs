using System.Diagnostics;
using Oranda.App.Shell.Settings;
using Oranda.Core.Settings;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Update;

public sealed partial class UpdateService
{
    /// <summary>
    /// 시작할 때 한 번: 앞선 실행에서 받아 둔 업데이트가 있으면 「준비됨」으로 두고(종료할 때 적용), 아니면 자동 확인이 켜져 있을 때
    /// (마지막 확인이 언제였든) <paramref name="delay"/> 뒤 조용히 확인한다. 지연 동안 사용자가 직접 확인했거나 설정이 바뀌었으면 조건을 다시 보고 물러난다.
    /// 실패는 로그만 남긴다. 부르는 쪽이 기다리지 않아도 되도록 설계했다.
    /// </summary>
    public async Task RunStartupAsync(TimeSpan delay, CancellationToken ct = default)
    {
        if (!_updater.IsInstalled)
        {
            return;
        }

        await ReleaseStalePinAsync().ConfigureAwait(false);
        if (IsPinned)
        {
            return; // 고정 중: 받아 둔 업데이트도 알리지 않고 확인도 하지 않는다
        }

        if (PendingVersion() is { } pending)
        {
            MarkReady(pending);
            return;
        }

        if (!AutoCheckEnabled())
        {
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _life.Token);
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, Time, linked.Token).ConfigureAwait(false);
                if (Phase != UpdatePhase.Idle || !AutoCheckEnabled())
                {
                    return; // 지연 동안 상황이 바뀌었다(직접 확인·설정 변경)
                }
            }

            await CheckAsync(manual: false, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 앱이 끝나는 중이다.
        }
    }

    /// <summary>
    /// 앱이 떠 있는 동안 <see cref="PeriodicInterval"/> 마다 조용히 확인한다(<see cref="CheckAsync"/> 의 시작 확인과 같은 경로).
    /// 자동 확인이 꺼져 있거나 이미 찾았거나 받는 중이거나 받았으면 그 차례는 건너뛴다. 앱이 끝나거나 <paramref name="ct"/> 가 취소되면 끝난다.
    /// </summary>
    public async Task RunPeriodicAsync(CancellationToken ct = default)
    {
        if (!_updater.IsInstalled)
        {
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _life.Token);
        using var timer = new PeriodicTimer(PeriodicInterval, Time);
        try
        {
            while (await timer.WaitForNextTickAsync(linked.Token).ConfigureAwait(false))
            {
                if (Phase is UpdatePhase.Available or UpdatePhase.Downloading or UpdatePhase.Ready || !AutoCheckEnabled())
                {
                    continue;
                }

                try
                {
                    await CheckAsync(manual: false, linked.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Trace.TraceWarning("주기 업데이트 확인 실패: {0}", ex.Message);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 앱이 끝나는 중이다.
        }
    }

    /// <summary>
    /// 새 버전을 확인한다. <paramref name="manual"/> 이 false(시작 확인)면 실패·건너뛴 버전·최신 버전을 화면에 알리지 않고
    /// (<see cref="UpdatePhase.Idle"/> 그대로), 새 버전이 있고 자동 내려받기가 켜져 있으면 이어서 내려받는다.
    /// 조용한 확인이 도는 동안 사용자가 직접 확인하면 그 확인을 사용자의 것으로 올려 결과를 보인다.
    /// </summary>
    public async Task CheckAsync(bool manual, CancellationToken ct = default)
    {
        if (IsPinned)
        {
            if (manual)
            {
                Set(UpdatePhase.Pinned);
            }

            return;
        }

        Task running;
        var announce = false;
        lock (_gate)
        {
            if (_installing || Phase is UpdatePhase.Ready or UpdatePhase.Downloading)
            {
                return; // 이미 받았거나 받는 중이다
            }

            if (_check is { IsCompleted: false } existing)
            {
                running = existing;
                if (manual && !_manualWanted)
                {
                    _manualWanted = true;
                    announce = true;
                }
            }
            else
            {
                _manualWanted = manual;
                running = _check = CheckCoreAsync(ct);
            }
        }

        if (announce)
        {
            Set(UpdatePhase.Checking);
        }

        await running.ConfigureAwait(false);
        if (!manual && !_manualWanted && Phase == UpdatePhase.Available && _settings.Current.Update.AutoDownload && !IsPinned)
        {
            await DownloadAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task CheckCoreAsync(CancellationToken ct)
    {
        if (!_updater.IsInstalled)
        {
            if (_manualWanted)
            {
                Set(UpdatePhase.NotInstalled);
            }

            return;
        }

        if (PendingVersion() is { } pending)
        {
            MarkReady(pending);
            return;
        }

        var (feed, error) = ResolveFeed();
        if (feed is null)
        {
            if (_manualWanted)
            {
                FeedError = error;
                Set(error == UpdateFeedError.None ? UpdatePhase.NoFeed : UpdatePhase.InvalidFeed);
            }

            return;
        }

        if (_manualWanted)
        {
            Set(UpdatePhase.Checking);
        }

        UpdateOffer? offer;
        try
        {
            offer = await _updater.CheckAsync(feed, ct).WaitAsync(CheckTimeout, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (Phase == UpdatePhase.Checking)
            {
                Set(UpdatePhase.Idle);
            }

            return;
        }
        catch (Exception ex)
        {
            var kind = LogFailure("확인", feed, ex);
            if (_manualWanted)
            {
                ErrorDetail = UpdateFailures.Describe(ex);
                ErrorKind = kind;
                ErrorWhileDownloading = false;
                Set(UpdatePhase.Error);
            }

            return;
        }

        await RecordCheckedAsync().ConfigureAwait(false);
        if (IsPinned)
        {
            // 확인하는 사이 고정했다: 찾은 버전을 알리지 않는다.
            if (_manualWanted)
            {
                Set(UpdatePhase.Pinned);
            }

            return;
        }

        if (offer is null)
        {
            Offer = null;
            IsSkipped = false;
            if (_manualWanted)
            {
                Set(UpdatePhase.UpToDate);
            }

            return;
        }

        Offer = offer;
        IsSkipped = string.Equals(_settings.Current.Update.SkippedVersion, offer.Version, StringComparison.Ordinal);
        if (!_manualWanted && IsSkipped)
        {
            return; // 건너뛴 버전은 시작 확인에서 알리지도 받지도 않는다
        }

        Set(UpdatePhase.Available);
    }

    // 「자동으로 업데이트 확인」 설정이 켜져 있고 피드가 있을 때만 조용한 확인(시작·주기)을 한다.
    private bool AutoCheckEnabled() => _settings.Current.Update.CheckOnStartup && !IsPinned && ResolveFeed().Feed is not null;

    private async Task RecordCheckedAsync()
    {
        try
        {
            var now = Time.GetUtcNow();
            await _settings.UpdateAsync(s => s with { Update = s.Update with { LastCheckedUtc = now } }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("마지막 업데이트 확인 시각을 저장하지 못했다: {0}", ex.Message);
        }
    }
}
