using Avalonia.Threading;
using Oranda.App.Features.Execution;
using Oranda.App.Features.LockMonitor;
using Oranda.App.Features.SessionMonitor;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Core.Settings;
using Oranda.Testing;
using Xunit;

namespace Oranda.App.Tests.Features.Execution;

/// <summary>설정 창 「실행」·「모니터」 탭의 값이 실제로 쓰인다(0.1.40 까지는 저장만 했다).</summary>
public sealed class ExecutionDefaultsTests
{
    private static readonly ExecutionSettings AllChanged = new()
    {
        AutoCommit = true, DbmsOutput = false, ScriptErrorMode = ScriptErrorMode.Stop, SplitOnBlankLine = true,
    };

    private static async Task<(SettingsService Settings, ExecutionState State, IEventBus Bus)> StartAsync(ExecutionSettings stored)
    {
        var bus = new EventBus();
        var settings = new SettingsService(new InMemorySettingsStore { Current = new AppSettings { Execution = stored } });
        await settings.LoadAsync();
        new ExecutionDefaults(settings, bus).Start();
        return (settings, ExecutionState.For(bus), bus);
    }

    private static async Task SaveAsync(SettingsService settings, IEventBus bus, Func<AppSettings, AppSettings> change, string section = "execution")
    {
        await settings.UpdateAsync(change);
        bus.Publish(new SettingsChanged(section));
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public Task The_app_starts_with_the_stored_values() => HeadlessHost.Run(async () =>
    {
        var (_, state, _) = await StartAsync(AllChanged);

        Assert.True(state.AutoCommit);
        Assert.False(state.DbmsOutputEnabled);
        Assert.Equal(ScriptErrorMode.Stop, state.ErrorMode);
        Assert.True(state.BlankLineDelimiter);
    });

    [Fact]
    public Task The_real_start_reads_the_file_and_follows_a_save() => HeadlessHost.Run(async () =>
    {
        var dir = Directory.CreateTempSubdirectory("oranda-exec-defaults-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "settings.json"),
                """{"schemaVersion":1,"features":{"allFeatures":true},"execution":{"autoCommitDefault":true,"dbmsOutput":false,"scriptErrorMode":"Continue"}}""");
            using var h = new ShellHarness(dir, show: false);
            var state = ExecutionState.For(h.Get<IEventBus>());
            Assert.True(state.AutoCommit);
            Assert.False(state.DbmsOutputEnabled);
            Assert.Equal(ScriptErrorMode.Ask, state.ErrorMode); // 쓰이지 않던 때의 옛 키는 읽지 않는다

            await h.Get<SettingsService>().UpdateAsync(s => s with { Execution = s.Execution with { AutoCommit = false } });
            Dispatcher.UIThread.RunJobs();
            Assert.False(state.AutoCommit);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    });

    [Fact]
    public Task The_first_values_are_the_same_as_before_when_nothing_was_stored() => HeadlessHost.Run(async () =>
    {
        var (_, state, _) = await StartAsync(new ExecutionSettings());

        Assert.False(state.AutoCommit);
        Assert.True(state.DbmsOutputEnabled);
        Assert.Equal(ScriptErrorMode.Ask, state.ErrorMode);
        Assert.False(state.BlankLineDelimiter);
    });

    [Fact]
    public Task Saving_changes_the_running_app_at_once() => HeadlessHost.Run(async () =>
    {
        var (settings, state, bus) = await StartAsync(new ExecutionSettings());

        await SaveAsync(settings, bus, s => s with { Execution = AllChanged });

        Assert.True(state.AutoCommit);
        Assert.False(state.DbmsOutputEnabled);
        Assert.Equal(ScriptErrorMode.Stop, state.ErrorMode);
        Assert.True(state.BlankLineDelimiter);
    });

    [Fact]
    public Task A_value_changed_for_this_run_stays_when_another_setting_is_saved() => HeadlessHost.Run(async () =>
    {
        var (settings, state, bus) = await StartAsync(new ExecutionSettings());
        state.AutoCommit = true; // SQL 메뉴 「자동 커밋 켜기/끄기 (이번 실행)」
        state.ErrorMode = ScriptErrorMode.Continue;

        await SaveAsync(settings, bus, s => s with { Execution = s.Execution with { PlsqlCompileWaitSeconds = 30, SplitOnBlankLine = true } });
        await SaveAsync(settings, bus, s => s with { Grid = s.Grid with { PageSize = 100 } }, "grid");

        Assert.True(state.AutoCommit);
        Assert.Equal(ScriptErrorMode.Continue, state.ErrorMode);
        Assert.True(state.BlankLineDelimiter);
    });

    [Theory]
    [InlineData(20, 20)]
    [InlineData(1, 2)] // 손으로 고친 파일의 값은 2~60 으로 맞춘다
    [InlineData(900, 60)]
    public Task Both_monitors_start_with_the_stored_interval(int stored, int expected) => HeadlessHost.Run(async () =>
    {
        var settings = new SettingsService(new InMemorySettingsStore { Current = new AppSettings { Monitor = new MonitorSettings { RefreshSeconds = stored } } });
        await settings.LoadAsync();
        var services = new OnlySettings(settings);

        Assert.Equal(expected, new SessionMonitorViewModel(services).RefreshSeconds);
        Assert.Equal(expected, new LockMonitorViewModel(services).RefreshSeconds);
    });

    private sealed class OnlySettings(SettingsService settings) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(SettingsService) ? settings : null;
    }
}
