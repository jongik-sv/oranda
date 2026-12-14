using Oranda.App.Features.Update;
using Oranda.Core.Settings;

namespace Oranda.App.Tests.Features.Update;

/// <summary>「다른 버전 설치」(가짜 업데이트 구현·가짜 닫기 흐름): 그 버전의 릴리스에서 찾아 받고, 설정을 쓰고, 닫기 흐름을 지난 뒤에만 설치한다.</summary>
public class UpdateInstallVersionTests
{
    private const string Repo = "https://github.com/acme/oranda";

    private static readonly string[] NoteVersions = ["0.1.40", "0.1.39", "0.1.38", "0.1.16", "0.1.15", "0.1.2", "notes"];

    private static async Task<UpdateHarness> GitHub(params string[] versions)
    {
        var h = new UpdateHarness();
        h.Updater.InstalledVersion = "0.1.40";
        await h.Configure(u => u with { FeedUrl = Repo });
        foreach (var v in versions)
        {
            h.Updater.VersionFeeds[$"{Repo}/releases/download/v{v}/"] = v;
        }

        return h;
    }

    [Fact]
    public async Task Installs_an_older_version_pins_it_and_restarts_after_the_exit_flow()
    {
        var h = await GitHub("0.1.38");
        var progress = new List<int>();

        var result = await h.Service.InstallVersionAsync("0.1.38", pin: true, new SyncProgress(progress.Add));

        Assert.Equal(InstallVersionOutcome.Restarting, result.Outcome);
        Assert.Equal($"{Repo}/releases/download/v0.1.38/", h.Updater.LastVersionFeed!.Location);
        Assert.Equal(1, h.Updater.DownloadCalls);
        Assert.Contains(100, progress);
        Assert.Equal(1, h.Exit.Requests);
        var saved = h.Store.Saved.Update;
        Assert.Equal("0.1.38", saved.PinnedVersion);
        Assert.False(saved.CheckOnStartup); // 고정을 모르는 0.1.39 이하도 되돌아오지 않게
        Assert.False(saved.AutoDownload);
        Assert.Equal(new UpdatePinBackup(true, true), saved.PinBackup);

        Assert.Equal(0, h.Updater.InstallAndRestartCalls); // 앱이 완전히 끝난 뒤에 갱신기를 띄운다
        h.Service.CompleteExit();
        Assert.Equal(1, h.Updater.InstallAndRestartCalls);
        Assert.Equal(0, h.Updater.ApplyOnExitCalls + h.Updater.ApplyAndRestartCalls);
    }

    [Fact]
    public async Task Without_pin_the_auto_update_values_stay_and_an_old_pin_is_released()
    {
        var h = await GitHub("0.1.38");
        await h.Configure(u => u with { PinnedVersion = "0.1.40", CheckOnStartup = false, PinBackup = new UpdatePinBackup(true, true) });

        var result = await h.Service.InstallVersionAsync("0.1.38", pin: false);

        Assert.Equal(InstallVersionOutcome.Restarting, result.Outcome);
        var saved = h.Store.Saved.Update;
        Assert.Null(saved.PinnedVersion);
        Assert.Null(saved.PinBackup);
        Assert.True(saved.CheckOnStartup);
    }

    [Fact]
    public async Task Pinned_app_can_still_install_another_version()
    {
        var h = await GitHub("0.1.38");
        await h.Configure(u => u with { PinnedVersion = "0.1.40" });

        var result = await h.Service.InstallVersionAsync("0.1.38", pin: true);
        h.Service.CompleteExit();

        Assert.Equal(InstallVersionOutcome.Restarting, result.Outcome);
        Assert.Equal(1, h.Updater.InstallAndRestartCalls);
    }

    [Fact]
    public async Task Install_overrides_an_update_that_was_waiting_for_exit()
    {
        var h = await GitHub("0.1.38");
        await h.Service.CheckAsync(manual: false); // 0.1.9 를 받아 둠
        Assert.Equal(UpdatePhase.Ready, h.Service.Phase);

        await h.Service.InstallVersionAsync("0.1.38", pin: true);
        h.Service.CompleteExit();

        Assert.Equal(1, h.Updater.InstallAndRestartCalls);
        Assert.Equal(0, h.Updater.ApplyOnExitCalls + h.Updater.ApplyAndRestartCalls);
    }

    [Fact]
    public async Task Cancelling_the_exit_flow_rolls_the_settings_back_and_installs_nothing()
    {
        var h = await GitHub("0.1.38");
        h.Exit.Passes = false;

        var result = await h.Service.InstallVersionAsync("0.1.38", pin: true);

        Assert.Equal(InstallVersionOutcome.ExitCancelled, result.Outcome);
        var saved = h.Store.Saved.Update;
        Assert.Null(saved.PinnedVersion);
        Assert.True(saved.CheckOnStartup);
        Assert.True(saved.AutoDownload);
        Assert.Null(saved.PinBackup);
        h.Exit.Quit(); // 나중의 평범한 종료는 그 버전을 설치하지 않는다
        h.Service.CompleteExit();
        Assert.Equal(0, h.Updater.InstallAndRestartCalls);
    }

    [Fact]
    public async Task Missing_release_is_reported_and_nothing_is_written()
    {
        var h = await GitHub();

        var result = await h.Service.InstallVersionAsync("0.1.38", pin: true);

        Assert.Equal(InstallVersionOutcome.Failed, result.Outcome);
        Assert.Equal(UpdateFailure.NotFound, result.Failure);
        Assert.Equal(0, h.Updater.DownloadCalls);
        Assert.Null(h.Store.Saved.Update.PinnedVersion);
        Assert.Equal(0, h.Exit.Requests);
    }

    [Fact]
    public async Task An_older_package_left_by_a_cancelled_install_is_never_applied_as_an_update()
    {
        var h = await GitHub("0.1.38");
        h.Exit.Passes = false;
        await h.Service.InstallVersionAsync("0.1.38", pin: true); // 받았지만 닫기를 취소 → 받은 0.1.38 패키지가 남는다
        h.Updater.Offer = null;

        await h.Service.CheckAsync(manual: true);
        Assert.NotEqual(UpdatePhase.Ready, h.Service.Phase);
        Assert.NotEqual("0.1.38", h.Service.ReadyVersion);

        await h.Service.RunStartupAsync(TimeSpan.Zero);
        Assert.NotEqual(UpdatePhase.Ready, h.Service.Phase);

        h.Exit.Quit();
        h.Service.CompleteExit();
        Assert.Equal(0, h.Updater.ApplyOnExitCalls + h.Updater.ApplyAndRestartCalls + h.Updater.InstallAndRestartCalls);
    }

    [Fact]
    public async Task A_found_update_is_reset_after_an_install_that_did_not_restart()
    {
        // 갱신기가 그 버전을 확인한 상태라 앞서 찾은 버전을 그대로 받을 수 없다: 다시 확인하게 한다.
        var h = await GitHub();
        await h.Configure(u => u with { AutoDownload = false });
        await h.Service.CheckAsync(manual: true);
        Assert.Equal(UpdatePhase.Available, h.Service.Phase);

        await h.Service.InstallVersionAsync("0.1.38", pin: true);

        Assert.Equal(UpdatePhase.Idle, h.Service.Phase);
        Assert.Null(h.Service.Offer);
    }

    [Fact]
    public async Task Download_failure_is_reported_and_nothing_is_written()
    {
        var h = await GitHub("0.1.38");
        h.Updater.DownloadFails = new IOException("disk full");

        var result = await h.Service.InstallVersionAsync("0.1.38", pin: true);

        Assert.Equal(InstallVersionOutcome.Failed, result.Outcome);
        Assert.Contains("disk full", result.Detail, StringComparison.Ordinal);
        Assert.Null(h.Store.Saved.Update.PinnedVersion);
        Assert.Equal(0, h.Exit.Requests);
    }

    [Theory]
    [InlineData("abc", InstallVersionOutcome.InvalidVersion)]
    [InlineData("0.1", InstallVersionOutcome.InvalidVersion)]
    [InlineData("0.1.40", InstallVersionOutcome.SameVersion)]
    [InlineData("v0.1.40", InstallVersionOutcome.SameVersion)]
    [InlineData("0.1.15", InstallVersionOutcome.TooOld)]
    public async Task Bad_version_text_is_refused_before_any_download(string text, InstallVersionOutcome expected)
    {
        var h = await GitHub("0.1.15");

        var result = await h.Service.InstallVersionAsync(text, pin: true);

        Assert.Equal(expected, result.Outcome);
        Assert.Equal(0, h.Updater.CheckVersionCalls);
    }

    [Fact]
    public async Task Another_running_instance_blocks_the_install_up_front()
    {
        var h = await GitHub("0.1.38");
        h.Updater.OtherInstanceRunning = true;

        var result = await h.Service.InstallVersionAsync("0.1.38", pin: true);

        Assert.Equal(InstallVersionOutcome.OtherInstance, result.Outcome);
        Assert.Equal(0, h.Updater.CheckVersionCalls);
    }

    [Fact]
    public async Task Install_reasons_follow_the_build_and_the_feed()
    {
        var h = new UpdateHarness(); // 기본 피드는 일반 웹 서버
        Assert.Equal(InstallBlock.FeedNotSupported, h.Service.InstallBlockReason());
        Assert.Equal(InstallVersionOutcome.Blocked, (await h.Service.InstallVersionAsync("0.1.38", pin: true)).Outcome);

        await h.Configure(u => u with { FeedUrl = Repo + "/releases/latest/download" });
        Assert.Equal(InstallBlock.None, h.Service.InstallBlockReason());

        h.Service.DefaultFeed = null;
        await h.Configure(u => u with { FeedUrl = null });
        Assert.Equal(InstallBlock.NoFeed, h.Service.InstallBlockReason());

        h.Updater.IsInstalled = false;
        Assert.Equal(InstallBlock.NotInstalled, h.Service.InstallBlockReason());
    }

    [Fact]
    public void Installable_versions_are_older_than_running_and_not_below_the_first_release_with_packages()
    {
        List<ReleaseNoteEntry> entries = [.. NoteVersions.Select(v => new ReleaseNoteEntry(v, "# x"))];

        var versions = UpdateService.InstallableVersions(entries, "0.1.39");

        Assert.Equal(["0.1.38", "0.1.16"], versions);
    }

    private sealed class SyncProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
}
