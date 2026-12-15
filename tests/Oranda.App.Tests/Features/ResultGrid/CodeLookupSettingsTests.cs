using Oranda.App.Features.ResultGrid;
using Oranda.App.Shell;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Features.Update;
using Oranda.Core.Settings;

namespace Oranda.App.Tests.Features.ResultGrid;

/// <summary>
/// 코드 값 풀이(idea §2.4)의 설정: 기본은 운영이 아닌 접속 켬·운영 접속 끔, 단추로 바꾼 상태는 접속 종류마다 따로 남고,
/// 설정 창 「결과 그리드」 탭에서 두 값을 고칠 수 있다.
/// </summary>
[Collection("UiLanguage")]
public sealed class CodeLookupSettingsTests
{
    [Fact]
    public void Defaults_are_on_for_ordinary_connections_and_off_for_production()
    {
        var grid = new GridSettings();

        Assert.True(grid.CodeLookupEnabled);
        Assert.False(grid.CodeLookupOnProduction);
    }

    [Fact]
    public async Task Startup_reads_and_saves_the_value_for_the_kind_of_connection()
    {
        var settings = new SettingsService(new MemorySettingsStore());
        var previous = Oranda.App.Tests.Shell.Headless.StartupStatics.Capture();
        try
        {
            await new ResultGridSettingsStartup(settings).RunAsync(default);

            Assert.True(SqlResultPaneViewModel.CodeLookupDefaultProvider!(false));
            Assert.False(SqlResultPaneViewModel.CodeLookupDefaultProvider(true));

            await SqlResultPaneViewModel.CodeLookupDefaultSaver!(true, true); // 운영 접속에서 켰다
            Assert.True(settings.Current.Grid.CodeLookupOnProduction);
            Assert.True(settings.Current.Grid.CodeLookupEnabled);

            await SqlResultPaneViewModel.CodeLookupDefaultSaver(false, false); // 개발 접속에서 껐다
            Assert.False(settings.Current.Grid.CodeLookupEnabled);
            Assert.True(SqlResultPaneViewModel.CodeLookupDefaultProvider(true));
        }
        finally
        {
            previous.Restore();
        }
    }

    [Fact]
    public async Task The_settings_window_edits_both_switches()
    {
        var store = new MemorySettingsStore();
        var vm = new SettingsViewModel(new SettingsService(store), new ShellText(language: "ko"));
        Assert.True(vm.CodeLookupEnabled);
        Assert.False(vm.CodeLookupOnProduction);
        Assert.Equal("코드 값 풀이", vm.Strings["codeLookup"]);

        vm.CodeLookupEnabled = false;
        vm.CodeLookupOnProduction = true;
        await vm.SaveAsync();

        Assert.False(store.Saved.Grid.CodeLookupEnabled);
        Assert.True(store.Saved.Grid.CodeLookupOnProduction);
    }
}
