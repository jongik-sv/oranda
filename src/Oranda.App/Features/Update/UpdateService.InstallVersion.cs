using System.Diagnostics;
using Oranda.App.Shell.Settings;
using Oranda.Core.Settings;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Update;

public sealed partial class UpdateService
{
    /// <summary>
    /// 「다른 버전 설치」 목록: 포함된 릴리스 노트의 버전 가운데 실행 중인 버전보다 낮고 <see cref="OldestInstallableVersion"/> 이상인 것, 새 버전부터.
    /// </summary>
    public static IReadOnlyList<string> InstallableVersions(IReadOnlyList<ReleaseNoteEntry> entries, string? runningVersion)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var running = ReleaseNotesCatalog.Parse(runningVersion);
        var oldest = ReleaseNotesCatalog.Parse(OldestInstallableVersion);
        return [.. entries
            .Select(e => (e.Version, Parsed: ReleaseNotesCatalog.Parse(e.Version)))
            .Where(e => e.Parsed is { } v && v >= oldest && (running is null || v < running))
            .OrderByDescending(e => e.Parsed)
            .Select(e => e.Version)];
    }

    /// <summary>「다른 버전 설치」를 지금 쓸 수 없는 이유. 쓸 수 있으면 <see cref="InstallBlock.None"/>.</summary>
    public InstallBlock InstallBlockReason()
    {
        if (!_updater.IsInstalled || _updater.InstalledVersion is null)
        {
            return InstallBlock.NotInstalled;
        }

        if (ResolveFeed().Feed is not { } feed)
        {
            return InstallBlock.NoFeed;
        }

        return UpdateFeedParser.VersionFeed(feed, "0.0.0") is null ? InstallBlock.FeedNotSupported : InstallBlock.None;
    }

    /// <summary>
    /// 다른 버전(보통 이전 버전)을 설치한다: 그 버전의 릴리스에서 찾아 받고, 설정을 쓰고(<paramref name="pin"/> 이면 <see cref="PinnedForInstall"/>,
    /// 아니면 <see cref="Unpinned"/>), 메인 창의 닫기 흐름을 돌린다. 통과하면 앱이 끝난 뒤 갱신기가 설치하고 다시 띄운다.
    /// 사용자가 닫기를 취소하면 설정을 되돌리고 설치하지 않는다. 받기 전에 실패하면 아무것도 쓰지 않는다.
    /// </summary>
    public async Task<InstallVersionResult> InstallVersionAsync(string versionText, bool pin, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (InstallBlockReason() != InstallBlock.None || ResolveFeed().Feed is not { } feed)
        {
            return new InstallVersionResult(InstallVersionOutcome.Blocked);
        }

        if (UpdateFeedParser.NormalizeVersion(versionText) is not { } version || UpdateFeedParser.VersionFeed(feed, version) is not { } versionFeed)
        {
            return new InstallVersionResult(InstallVersionOutcome.InvalidVersion);
        }

        if (SameVersion(version, _updater.InstalledVersion))
        {
            return new InstallVersionResult(InstallVersionOutcome.SameVersion);
        }

        if (ReleaseNotesCatalog.Parse(version) < ReleaseNotesCatalog.Parse(OldestInstallableVersion))
        {
            return new InstallVersionResult(InstallVersionOutcome.TooOld);
        }

        if (_updater.OtherInstanceRunning)
        {
            return new InstallVersionResult(InstallVersionOutcome.OtherInstance);
        }

        lock (_gate)
        {
            if (_installing)
            {
                return new InstallVersionResult(InstallVersionOutcome.Busy);
            }

            _installing = true;
        }

        var restarting = false;
        try
        {
            CancelDownload(); // 평범한 업데이트를 받는 중이면 멈춘다(같은 갱신기 상태를 쓴다)
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _life.Token);
            UpdateOffer offer;
            try
            {
                offer = await _updater.CheckVersionAsync(versionFeed, version, linked.Token).WaitAsync(CheckTimeout, linked.Token).ConfigureAwait(true);
                await _updater.DownloadAsync(offer, progress, linked.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                return new InstallVersionResult(InstallVersionOutcome.Cancelled);
            }
            catch (Exception ex)
            {
                var kind = LogFailure("다른 버전(" + version + ") 설치", versionFeed, ex);
                return new InstallVersionResult(InstallVersionOutcome.Failed, kind, UpdateFailures.Describe(ex));
            }

            var before = _settings.Current.Update;
            if (!await SaveUpdateAsync(u => pin ? PinnedForInstall(u, offer.Version) : Unpinned(u)).ConfigureAwait(true))
            {
                return new InstallVersionResult(InstallVersionOutcome.SettingsNotSaved);
            }

            _installVersion = offer.Version;
            bool passed;
            try
            {
                passed = await _exit.RequestExitAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Trace.TraceError("닫기 흐름 실패: {0}", ex);
                passed = false;
            }

            if (!passed)
            {
                _installVersion = null;
                await SaveUpdateAsync(u => u with
                {
                    PinnedVersion = before.PinnedVersion,
                    PinBackup = before.PinBackup,
                    CheckOnStartup = before.CheckOnStartup,
                    AutoDownload = before.AutoDownload,
                }).ConfigureAwait(true);
                RefreshSettings();
                return new InstallVersionResult(InstallVersionOutcome.ExitCancelled);
            }

            restarting = true;
            return new InstallVersionResult(InstallVersionOutcome.Restarting);
        }
        finally
        {
            if (!restarting)
            {
                lock (_gate)
                {
                    _installing = false;
                }

                // 갱신기는 방금 그 버전을 확인한 상태라 앞서 찾은 새 버전을 그대로 받을 수 없다: 「있음」이었으면 다시 확인하게 처음 상태로 둔다.
                if (Phase is UpdatePhase.Available or UpdatePhase.Error)
                {
                    Offer = null;
                    Set(UpdatePhase.Idle);
                }
            }
        }
    }
}
