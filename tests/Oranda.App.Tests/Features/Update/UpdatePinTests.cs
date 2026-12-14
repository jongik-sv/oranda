using Oranda.App.Features.Update;
using Oranda.App.Shell;
using Oranda.Core.Settings;

namespace Oranda.App.Tests.Features.Update;

/// <summary>「이 버전에 고정」(가짜 업데이트 구현): 고정하면 조용한 확인·자동 내려받기·종료 때 적용을 하지 않고, 직접 확인은 「고정됨」만 알린다.</summary>
public class UpdatePinTests
{
    private static Task Pin(UpdateHarness h, string version = "0.1.5") => h.Configure(u => u with { PinnedVersion = version });

    [Fact]
    public async Task Pin_is_active_only_for_the_running_version()
    {
        var h = new UpdateHarness();
        Assert.False(h.Service.IsPinned);

        await Pin(h);
        Assert.True(h.Service.IsPinned);
        Assert.Equal("0.1.5", h.Service.PinnedVersion);

        await Pin(h, "0.1.4");
        Assert.False(h.Service.IsPinned); // 다른 버전으로 옮겨 왔으면 고정이 아니다
    }

    [Fact]
    public async Task Pin_is_never_active_in_a_development_build()
    {
        var h = new UpdateHarness();
        h.Updater.IsInstalled = false;
        h.Updater.InstalledVersion = null;
        await Pin(h);

        Assert.False(h.Service.IsPinned);
        Assert.False(h.Service.CanPin);
    }

    [Fact]
    public async Task Pinned_app_skips_the_startup_check()
    {
        var h = new UpdateHarness();
        await Pin(h);

        await h.Service.RunStartupAsync(TimeSpan.Zero);

        Assert.Equal(0, h.Updater.CheckCalls);
        Assert.Equal(UpdatePhase.Idle, h.Service.Phase);
    }

    [Fact]
    public async Task Pinned_app_skips_the_periodic_check()
    {
        var h = new UpdateHarness();
        h.Time.FakeTimers = true;
        await Pin(h);
        using var cts = new CancellationTokenSource();
        var loop = h.Service.RunPeriodicAsync(cts.Token);

        h.Time.Advance(UpdateService.PeriodicInterval * 3);
        await Task.Delay(50);
        await cts.CancelAsync();
        await loop;

        Assert.Equal(0, h.Updater.CheckCalls);
    }

    [Fact]
    public async Task Pinned_app_does_not_offer_an_update_downloaded_earlier()
    {
        var h = new UpdateHarness();
        h.Updater.PendingRestart = "0.1.9";
        await Pin(h);

        await h.Service.RunStartupAsync(TimeSpan.Zero);
        Assert.NotEqual(UpdatePhase.Ready, h.Service.Phase);

        h.Exit.Quit();
        h.Service.CompleteExit();
        Assert.Equal(0, h.Updater.ApplyOnExitCalls + h.Updater.ApplyAndRestartCalls);
    }

    [Fact]
    public async Task Manual_check_while_pinned_says_so_without_asking_the_server()
    {
        var h = new UpdateHarness();
        await Pin(h);

        await h.Service.CheckAsync(manual: true);

        Assert.Equal(UpdatePhase.Pinned, h.Service.Phase);
        Assert.Equal(0, h.Updater.CheckCalls);
        Assert.Equal("이 버전(0.1.5)에 고정되어 있어 업데이트하지 않습니다.", UpdateTexts.Status(h.Service, new ShellText(language: "ko")));
        Assert.Contains("0.1.5", UpdateTexts.Status(h.Service, new ShellText(language: "en")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pinning_a_ready_update_cancels_applying_it_on_exit()
    {
        var h = new UpdateHarness();
        await h.Service.CheckAsync(manual: false); // 자동으로 받아 「준비됨」
        Assert.Equal(UpdatePhase.Ready, h.Service.Phase);

        await h.Service.PinAsync();

        Assert.Equal("0.1.5", h.Store.Saved.Update.PinnedVersion);
        Assert.Equal(UpdatePhase.Pinned, h.Service.Phase);
        Assert.Equal(UpdateApplyMode.None, h.Service.ApplyMode);
        h.Exit.Quit();
        h.Service.CompleteExit();
        Assert.Equal(0, h.Updater.ApplyOnExitCalls + h.Updater.ApplyAndRestartCalls);
    }

    [Fact]
    public async Task Pinning_during_a_download_cancels_it()
    {
        var h = new UpdateHarness();
        await h.Configure(u => u with { AutoDownload = false });
        await h.Service.CheckAsync(manual: true);
        h.Updater.DownloadGate = new TaskCompletionSource();
        var download = h.Service.DownloadAsync();

        await h.Service.PinAsync();
        await download;

        Assert.Equal(UpdatePhase.Pinned, h.Service.Phase);
    }

    [Fact]
    public async Task Unpinning_resumes_and_a_manual_check_finds_the_new_version()
    {
        var h = new UpdateHarness();
        await Pin(h);
        await h.Service.CheckAsync(manual: true);

        await h.Service.UnpinAsync();
        Assert.Null(h.Store.Saved.Update.PinnedVersion);
        Assert.Equal(UpdatePhase.Idle, h.Service.Phase);

        await h.Service.CheckAsync(manual: true);
        Assert.Equal(UpdatePhase.Available, h.Service.Phase);
    }

    [Fact]
    public async Task Unpinning_restores_the_auto_update_values_a_pinned_install_turned_off()
    {
        var h = new UpdateHarness();
        await h.Configure(u => u with { PinnedVersion = "0.1.5", CheckOnStartup = false, AutoDownload = false, PinBackup = new UpdatePinBackup(true, true) });

        await h.Service.UnpinAsync();

        var saved = h.Store.Saved.Update;
        Assert.Null(saved.PinnedVersion);
        Assert.Null(saved.PinBackup);
        Assert.True(saved.CheckOnStartup);
        Assert.True(saved.AutoDownload);
    }

    [Fact]
    public async Task Unpinning_without_a_backup_keeps_the_auto_update_values()
    {
        var h = new UpdateHarness();
        await h.Configure(u => u with { PinnedVersion = "0.1.5", CheckOnStartup = false });

        await h.Service.UnpinAsync();

        Assert.False(h.Store.Saved.Update.CheckOnStartup);
    }

    [Fact]
    public async Task A_pin_left_for_another_version_is_cleared_at_startup()
    {
        // 0.1.38 에 고정해 설치한 뒤 사용자가 직접 0.1.5(지금) 로 옮겼다: 남은 고정을 풀고 꺼 둔 자동 업데이트를 되돌린다.
        var h = new UpdateHarness();
        await h.Configure(u => u with { PinnedVersion = "0.1.4", CheckOnStartup = false, AutoDownload = false, PinBackup = new UpdatePinBackup(true, true) });

        await h.Service.RunStartupAsync(TimeSpan.Zero);

        var saved = h.Store.Saved.Update;
        Assert.Null(saved.PinnedVersion);
        Assert.True(saved.CheckOnStartup);
        Assert.Equal(1, h.Updater.CheckCalls); // 되돌린 설정으로 시작 확인이 돈다
    }

    [Fact]
    public async Task Refresh_after_a_settings_save_applies_the_pin()
    {
        var h = new UpdateHarness();
        await h.Service.CheckAsync(manual: false);
        await Pin(h);

        h.Service.RefreshSettings();

        Assert.Equal(UpdatePhase.Pinned, h.Service.Phase);
        Assert.Equal(UpdateApplyMode.None, h.Service.ApplyMode);
    }
}
