using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Oranda.App.Features.FormatterProfiles;
using Oranda.App.Shell;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Features.Update;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Formatting;
using Oranda.Core.Storage;

namespace Oranda.App.Tests.Shell;

/// <summary>설정 창 크기: 열 때 모든 범주 중 가장 큰 쪽에 맞추고(폭은 설계 상한 안에서), 범주를 바꾸거나 미리보기가 바뀌어도 창 크기는 그대로.</summary>
[Collection("UiLanguage")]
public sealed class SettingsWindowSizeTests
{
    private static async Task<SettingsViewModel> OpenVm()
    {
        var type = typeof(Oranda.Language.LanguageAssembly).Assembly.GetType("Oranda.Language.Formatting.SqlFormatter")!;
        var formatter = (ISqlFormatter)Activator.CreateInstance(type, nonPublic: true)!;
        var settings = new SettingsService(new MemorySettingsStore());
        var text = new ShellText(language: "ko");
        var page = new SqlFormatPage(new SqlFormatSettingsTests.ProfileStore(), formatter, settings.Current.FormatterProfileId, text);
        await page.Loaded;
        return new SettingsViewModel(settings, text, sqlFormat: page);
    }

    [Fact]
    public Task Window_size_stays_the_same_when_switching_categories_and_changing_format_options() => HeadlessHost.Run(async () =>
    {
        var vm = await OpenVm();
        var window = new SettingsWindow { DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var size = window.Bounds.Size;
        var tabs = window.GetVisualDescendants().OfType<TabControl>().First();
        Assert.Equal(0, tabs.SelectedIndex);

        for (var i = 0; i < tabs.ItemCount; i++)
        {
            tabs.SelectedIndex = i;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(size, window.Bounds.Size);

            // 창은 그 범주 내용이 들어갈 만큼 크다(스크롤 없이 보인다). 다만 폭 상한에 닿은 창은 넘치는 범주가 상한 안에서 줄어든다.
            var content = (Control)((TabItem)tabs.Items[i]!).Content!;
            content.Measure(Size.Infinity);
            var atCap = window.Bounds.Width + 0.5 >= SettingsWindow.MaxBodyWidth + 24;
            Assert.True(atCap || content.Bounds.Width + 0.5 >= content.DesiredSize.Width, $"tab {i} width {content.Bounds.Width} < {content.DesiredSize.Width}, window {window.Bounds.Size}");
        }

        tabs.SelectedIndex = SettingsViewModel.FormatTabIndex;
        Dispatcher.UIThread.RunJobs();
        vm.SqlFormat.CommaLeading = true;
        vm.SqlFormat.ByListMulti = true;
        vm.SqlFormat.CaseLower = true;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.Equal(size, window.Bounds.Size);
        window.Close();
    });

    [Fact]
    public Task Opening_resizes_the_window_once_instead_of_once_per_category() => HeadlessHost.Run(async () =>
    {
        // 열 때 범주를 하나씩 골라 크기를 재는 동안 창이 범주마다 그 크기로 바뀌면 느린 PC 에서 창이 범주 수만큼 출렁여 보인다.
        // 재는 동안 창이 따라가지 않으면 열 때 거치는 크기는 처음 크기 잡기 몇 번 + 마지막 한 번뿐이라 범주 수보다 적다
        // (headless 실측: 고치기 전 16가지, 고친 뒤 5가지, 범주 12개). 크기 바뀜 알림이 늦게 와서 "재는 동안" 을 직접 가릴 수는 없다.
        var vm = await OpenVm();
        var window = new SettingsWindow { DataContext = vm };
        var tabs = window.FindControl<TabControl>("Categories")!;
        var sizes = new List<Size>();
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == TopLevel.ClientSizeProperty && e.NewValue is Size s && (sizes.Count == 0 || sizes[^1] != s))
            {
                sizes.Add(s);
            }
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.True(sizes.Count < tabs.ItemCount, $"window went through {sizes.Count} sizes for {tabs.ItemCount} categories: {string.Join(" → ", sizes)}");
        Assert.Equal(0, tabs.SelectedIndex);
        window.Close();
    });

    [Fact]
    public Task Window_is_sized_before_it_is_shown() => HeadlessHost.Run(async () =>
    {
        // 열린 뒤에 크기를 정하면 창이 첫 범주 크기로 화면에 떴다가 가장 큰 범주 크기로 한 번 더 커지고 가운데로 옮겨 가는 것이 보인다.
        // Avalonia 는 첫 배치 → 소유자 지정 → 위치 잡기 → 화면에 띄우기 → Opened 순서로 연다. 소유자를 받는 때 이미 마지막 크기로 배치돼 있어야
        // 그 크기로 가운데에 자리 잡고 그대로 뜬다(headless 는 크기 바뀜 알림이 늦게 와서 알림 순서로는 가릴 수 없다).
        var vm = await OpenVm();
        var owner = new Window { Width = 1400, Height = 900 };
        owner.Show();
        Dispatcher.UIThread.RunJobs();
        var window = new SettingsWindow { DataContext = vm };
        var root = (Control)window.Content!;
        Size? bodyAtOwner = null;
        Size? layoutAtOwner = null;
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowBase.OwnerProperty && e.NewValue is not null)
            {
                bodyAtOwner = new Size(root.Width, root.Height);
                layoutAtOwner = window.DesiredSize;
            }
        };
        window.Show(owner);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.NotNull(bodyAtOwner);
        Assert.False(double.IsNaN(bodyAtOwner.Value.Width) || double.IsNaN(bodyAtOwner.Value.Height), $"body size not fixed when the owner was set: {bodyAtOwner}");
        Assert.Equal(new Size(root.Width, root.Height), bodyAtOwner.Value);
        Assert.Equal(window.DesiredSize, layoutAtOwner);
        Assert.Equal(0, window.FindControl<TabControl>("Categories")!.SelectedIndex);
        window.Close();
        owner.Close();
    });

    [Theory]
    [InlineData(2560)]
    [InlineData(600)]
    public Task Window_width_is_capped_even_when_the_main_window_is_very_wide(double ownerWidth) => HeadlessHost.Run(async () =>
    {
        var vm = await OpenVm();
        var owner = new Window { Width = ownerWidth, Height = 900 };
        owner.Show();
        Dispatcher.UIThread.RunJobs();
        var window = new SettingsWindow { DataContext = vm };
        window.Show(owner);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        // 본문 상한(MaxBodyWidth)과 주 창 폭 중 작은 값 + 바깥 여백 12*2. 상한이 없으면 가장 넓은 범주(편집기 886)까지 커진다.
        var cap = Math.Min(SettingsWindow.MaxBodyWidth + 24, ownerWidth);
        Assert.True(window.Bounds.Width <= cap + 0.5, $"window {window.Bounds.Width} > cap {cap}");

        // 상한에 걸려도 범주를 바꿔 크기가 흔들리지 않고, 넘치는 쪽은 가로로 밀려 나가지 않는다(본문 가로 스크롤 없음).
        var size = window.Bounds.Size;
        var tabs = window.GetVisualDescendants().OfType<TabControl>().First();
        for (var i = 0; i < tabs.ItemCount; i++)
        {
            tabs.SelectedIndex = i;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(size, window.Bounds.Size);
        }

        window.Close();
        owner.Close();
    });
}
