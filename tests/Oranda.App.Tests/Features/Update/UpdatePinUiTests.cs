using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Oranda.App.Features.Localization;
using Oranda.App.Features.Update;
using Oranda.App.Shell;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Shell;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Settings;
using Oranda.Core.Shell;

namespace Oranda.App.Tests.Features.Update;

/// <summary>고정·다른 버전 설치 화면(Headless): 업데이트 창의 고정 칸, 도움말 명령, 다른 버전 설치 창, 설정 &gt; 업데이트의 고정 칸.</summary>
[Collection("UiLanguage")]
public sealed class UpdatePinUiTests
{
    private const string Repo = "https://github.com/acme/oranda";

    private static ShellText Ko()
    {
        var text = new ShellText(language: "ko");
        UiText.Current = text;
        return text;
    }

    private static T Named<T>(Control root, string name)
        where T : Control => root.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    private static void Refresh(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static readonly ReleaseNoteEntry[] Notes =
        [new("0.1.40", "# 0.1.40"), new("0.1.39", "# 0.1.39"), new("0.1.38", "# 0.1.38"), new("0.1.15", "# 0.1.15")];

    private static async Task<UpdateHarness> Installed040()
    {
        var h = new UpdateHarness();
        h.Updater.InstalledVersion = "0.1.40";
        await h.Configure(u => u with { FeedUrl = Repo });
        h.Updater.VersionFeeds[$"{Repo}/releases/download/v0.1.38/"] = "0.1.38";
        return h;
    }

    // ---- 명령 ----

    [Fact]
    public void Install_version_command_sits_in_the_help_menu_between_check_update_and_about()
    {
        var commands = ShellTestHelpers.AppContributions.Commands;
        var install = commands.Single(c => c.Definition.Id == "oranda.help.installVersion").Definition;

        Assert.Equal(CommandCategory.Help, install.Category);
        Assert.Equal(["menu:help/installVersion@895"], install.Placements);
        Assert.True(install.ShowInPalette);
        Assert.Equal("다른 버전 설치…", new ShellText(language: "ko").Lookup("Cmd.oranda.help.installVersion"));
        Assert.Equal("Install Another Version…", new ShellText(language: "en").Lookup("Cmd.oranda.help.installVersion"));
    }

    [Fact]
    public Task Install_version_command_opens_one_window_and_explains_a_development_build() => HeadlessHost.Run(async () =>
    {
        Ko();
        using var shell = new ShellHarness();
        var keys = shell.Get<IContextKeys>();
        var registry = shell.Get<ICommandRegistry>();

        await registry.ExecuteAsync("oranda.help.installVersion", keys);
        var first = InstallVersionWindow.Open;
        await registry.ExecuteAsync("oranda.help.installVersion", keys);

        Assert.NotNull(first);
        Assert.Same(first, InstallVersionWindow.Open);
        Refresh(first);
        Assert.StartsWith("설치하지 않은 실행본(개발 빌드)에서는", Named<TextBlock>(first, "StatusText").Text, StringComparison.Ordinal);
        Assert.False(Named<Button>(first, "InstallButton").IsEffectivelyEnabled);
        first.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(InstallVersionWindow.Open);
    });

    // ---- 업데이트 창 ----

    [Fact]
    public Task Update_window_pin_box_pins_and_unpins() => HeadlessHost.Run(async () =>
    {
        var text = Ko();
        var h = new UpdateHarness();
        await h.Configure(u => u with { AutoDownload = false });
        await h.Service.CheckAsync(manual: true);
        var window = new UpdateWindow { DataContext = new UpdateViewModel(h.Service, text) };
        window.Show();
        Refresh(window);
        var vm = (UpdateViewModel)window.DataContext!;
        Assert.True(Named<CheckBox>(window, "PinBox").IsEffectivelyVisible);
        Assert.False(Named<CheckBox>(window, "PinBox").IsChecked);
        Assert.True(Named<Button>(window, "InstallVersionButton").IsVisible);

        await vm.TogglePinCommand.ExecuteAsync(null);
        Refresh(window);
        Assert.True(Named<CheckBox>(window, "PinBox").IsChecked);
        Assert.Equal("이 버전(0.1.5)에 고정되어 있어 업데이트하지 않습니다.", Named<TextBlock>(window, "StatusText").Text);
        Assert.False(Named<Button>(window, "DownloadButton").IsVisible);
        Assert.False(Named<Button>(window, "SkipButton").IsVisible);

        await vm.TogglePinCommand.ExecuteAsync(null); // 풀면 다시 확인한다
        Refresh(window);
        Assert.False(Named<CheckBox>(window, "PinBox").IsChecked);
        Assert.Equal(UpdatePhase.Available, h.Service.Phase);
        Assert.True(Named<Button>(window, "DownloadButton").IsVisible);
        window.Close();
    });

    [Fact]
    public Task Update_window_hides_the_pin_box_in_a_development_build() => HeadlessHost.Run(async () =>
    {
        var text = Ko();
        var h = new UpdateHarness();
        h.Updater.IsInstalled = false;
        h.Updater.InstalledVersion = null;
        var window = new UpdateWindow { DataContext = new UpdateViewModel(h.Service, text) };
        window.Show();
        Refresh(window);

        Assert.False(Named<CheckBox>(window, "PinBox").IsEffectivelyVisible);
        window.Close();
        await Task.CompletedTask;
    });

    // ---- 다른 버전 설치 창 ----

    [Fact]
    public Task Install_window_lists_older_versions_and_pins_by_default() => HeadlessHost.Run(async () =>
    {
        var text = Ko();
        var h = await Installed040();
        var window = new InstallVersionWindow { DataContext = new InstallVersionViewModel(h.Service, text, Notes) };
        window.Show();
        Refresh(window);

        Assert.Equal("0.1.40", Named<TextBlock>(window, "CurrentVersionText").Text);
        Assert.Equal(["0.1.39", "0.1.38"], Named<ListBox>(window, "VersionList").ItemsSource!.Cast<string>());
        Assert.True(Named<CheckBox>(window, "PinBox").IsChecked);
        Assert.Contains("0.1.39 이하", Named<TextBlock>(window, "PinHint").Text, StringComparison.Ordinal);
        Assert.False(Named<Button>(window, "InstallButton").IsEffectivelyEnabled); // 고르기 전
        window.Close();
    });

    [Fact]
    public Task Install_window_asks_then_installs_and_closes() => HeadlessHost.Run(async () =>
    {
        var text = Ko();
        var h = await Installed040();
        var vm = new InstallVersionViewModel(h.Service, text, Notes);
        var window = new InstallVersionWindow { DataContext = vm };
        window.Show();
        string? asked = null;
        vm.Confirm = (_, message, _, _) =>
        {
            asked = message;
            return Task.FromResult(true);
        };

        vm.SelectedVersion = "0.1.38";
        Refresh(window);
        Assert.True(Named<Button>(window, "InstallButton").IsEffectivelyEnabled);
        await vm.InstallCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Contains("0.1.38", asked, StringComparison.Ordinal);
        Assert.Contains("고정하고", asked, StringComparison.Ordinal);
        Assert.Equal("0.1.38", h.Store.Saved.Update.PinnedVersion);
        Assert.False(window.IsVisible); // 다시 시작이 확정되면 닫힌다
        h.Service.CompleteExit();
        Assert.Equal(1, h.Updater.InstallAndRestartCalls);
    });

    [Fact]
    public Task Install_window_does_nothing_when_the_user_says_no() => HeadlessHost.Run(async () =>
    {
        var text = Ko();
        var h = await Installed040();
        var vm = new InstallVersionViewModel(h.Service, text, Notes) { Confirm = (_, _, _, _) => Task.FromResult(false) };

        vm.TypedVersion = "0.1.38";
        await vm.InstallCommand.ExecuteAsync(null);

        Assert.Equal(0, h.Updater.CheckVersionCalls);
        Assert.Null(h.Store.Saved.Update.PinnedVersion);
    });

    [Fact]
    public Task Install_window_reports_a_bad_or_old_version() => HeadlessHost.Run(async () =>
    {
        var text = Ko();
        var h = await Installed040();
        var vm = new InstallVersionViewModel(h.Service, text, Notes) { Confirm = (_, _, _, _) => Task.FromResult(true) };

        vm.TypedVersion = "0.1";
        await vm.InstallCommand.ExecuteAsync(null);
        Assert.Equal("버전은 0.1.38 처럼 숫자 세 개로 적으세요.", vm.StatusText);

        vm.TypedVersion = "0.1.15";
        await vm.InstallCommand.ExecuteAsync(null);
        Assert.Equal("0.1.16 보다 오래된 버전은 설치 파일이 없어 설치할 수 없습니다.", vm.StatusText);
        Assert.Equal(0, h.Updater.CheckVersionCalls);
    });

    [Fact]
    public Task Install_window_reports_a_missing_release_in_plain_words() => HeadlessHost.Run(async () =>
    {
        var text = Ko();
        var h = await Installed040();
        var vm = new InstallVersionViewModel(h.Service, text, Notes) { Confirm = (_, _, _, _) => Task.FromResult(true) };

        vm.TypedVersion = "0.1.37"; // 가짜 피드에 없는 릴리스
        await vm.InstallCommand.ExecuteAsync(null);

        Assert.StartsWith("0.1.37 을(를) 설치하지 못했습니다: 업데이트 파일을 찾지 못했습니다.", vm.StatusText, StringComparison.Ordinal);
        Assert.False(vm.IsBusy);
    });

    [Fact]
    public Task Install_window_explains_a_feed_that_cannot_pick_a_version() => HeadlessHost.Run(async () =>
    {
        var text = Ko();
        var h = new UpdateHarness(); // 일반 웹 서버 피드
        var vm = new InstallVersionViewModel(h.Service, text, Notes);

        Assert.True(vm.IsBlocked);
        Assert.StartsWith("다른 버전 설치는 GitHub 릴리스 피드에서만", vm.StatusText, StringComparison.Ordinal);
        Assert.False(vm.InstallCommand.CanExecute(null));
        await Task.CompletedTask;
    });

    [Fact]
    public void Picking_from_the_list_and_typing_replace_each_other()
    {
        var text = new ShellText(language: "ko");
        var h = new UpdateHarness();
        var vm = new InstallVersionViewModel(h.Service, text, Notes);

        vm.SelectedVersion = "0.1.38";
        Assert.Equal("0.1.38", vm.TargetVersion);
        vm.TypedVersion = "0.1.20";
        Assert.Null(vm.SelectedVersion);
        Assert.Equal("0.1.20", vm.TargetVersion);
        vm.SelectedVersion = "0.1.39";
        Assert.Equal(string.Empty, vm.TypedVersion);
        Assert.Equal("0.1.39", vm.TargetVersion);
    }

    // ---- 설정 > 업데이트 ----

    private static async Task<(SettingsService Settings, MemorySettingsStore Store, SettingsViewModel Vm)> Settings(string? installed, Func<UpdateSettings, UpdateSettings>? change = null)
    {
        var store = new MemorySettingsStore();
        var settings = new SettingsService(store);
        if (change is not null)
        {
            await settings.UpdateAsync(s => s with { Update = change(s.Update) });
        }

        return (settings, store, new SettingsViewModel(settings, new ShellText(language: "ko"), installedVersion: () => installed));
    }

    [Fact]
    public async Task Settings_pin_box_saves_the_running_version()
    {
        var (_, store, vm) = await Settings("0.1.40");
        Assert.True(vm.CanPinUpdate);
        Assert.False(vm.UpdatePinned);

        vm.UpdatePinned = true;
        await vm.SaveAsync();

        Assert.Equal("0.1.40", store.Saved.Update.PinnedVersion);
    }

    [Fact]
    public async Task Settings_unpin_restores_what_a_pinned_install_turned_off()
    {
        var (_, store, vm) = await Settings("0.1.40", u => u with { PinnedVersion = "0.1.40", CheckOnStartup = false, AutoDownload = false, PinBackup = new UpdatePinBackup(true, true) });
        Assert.True(vm.UpdatePinned);
        Assert.False(vm.UpdateCheckOnStartup);

        vm.UpdatePinned = false;
        Assert.True(vm.UpdateCheckOnStartup); // 칸에도 바로 되돌아온다
        Assert.True(vm.UpdateAutoDownload);
        await vm.SaveAsync();

        var saved = store.Saved.Update;
        Assert.Null(saved.PinnedVersion);
        Assert.Null(saved.PinBackup);
        Assert.True(saved.CheckOnStartup);
        Assert.True(saved.AutoDownload);
    }

    [Fact]
    public async Task Settings_save_keeps_a_pin_made_elsewhere_when_the_box_was_not_touched()
    {
        var (settings, store, vm) = await Settings("0.1.40");
        // 설정 창을 연 뒤 업데이트 창에서 고정했다.
        await settings.UpdateAsync(s => s with { Update = s.Update with { PinnedVersion = "0.1.40" } });

        await vm.SaveAsync();

        Assert.Equal("0.1.40", store.Saved.Update.PinnedVersion);
    }

    [Fact]
    public async Task Settings_pin_box_is_off_and_disabled_in_a_development_build()
    {
        var (_, _, vm) = await Settings(null, u => u with { PinnedVersion = "0.1.40" });

        Assert.False(vm.CanPinUpdate);
        Assert.False(vm.UpdatePinned);
    }

    [Fact]
    public Task Settings_window_shows_the_pin_box() => HeadlessHost.Run(async () =>
    {
        Ko();
        var (_, _, vm) = await Settings("0.1.40", u => u with { PinnedVersion = "0.1.40" });
        var window = new SettingsWindow { DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var tabs = window.GetVisualDescendants().OfType<TabControl>().First();
        tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(t => (string?)t.Header == "업데이트");
        Refresh(window);

        Assert.True(Named<CheckBox>(window, "UpdatePinBox").IsChecked);
        Assert.Equal("이 버전에 고정(업데이트하지 않음)", (string?)Named<CheckBox>(window, "UpdatePinBox").Content);
        Assert.True(Named<TextBlock>(window, "UpdatePinHint").IsVisible);
        window.Close();
    });
}
