using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Oranda.App.Shell.Settings;

/// <summary>설정 창. 열 때 모든 범주 중 가장 큰 쪽에 맞춘 뒤 크기를 고정하고(범주를 바꾸거나 미리보기가 바뀌어도 창이 출렁이지 않게),
/// 작업 영역보다 크면 본문만 스크롤한다.</summary>
public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        UpdateFeedBox.TemplateApplied += SolidPlaceholder;
        DataContextChanged += (_, _) =>
        {
            if (DataContext is SettingsViewModel vm)
            {
                vm.CloseRequested += (_, _) => Close();
                vm.Drivers.PickFile ??= () => PickDriverAsync(vm.Drivers, folder: false);
                vm.Drivers.PickFolder ??= () => PickDriverAsync(vm.Drivers, folder: true);
                foreach (var tool in vm.Drivers.ExternalTools)
                {
                    tool.PickFile ??= () => PickToolAsync(tool);
                }
            }
        };
        Opened += (_, _) =>
        {
            Current = this;
            if (!_fitted)
            {
                _fitted = true;
                FitLargestCategory();
            }

            // 첫 실행 묻기·실패 띠·옛 명령이 「도우미로」 열었으면 크기를 정한 뒤 이 창 위에 도우미를 띄운다(닫히면 「AI」 탭이 고른 값을 다시 읽는다).
            if (DataContext is SettingsViewModel vm)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = vm.AiHub.RunQueuedWizardAsync());
            }
        };
        Closed += (_, _) =>
        {
            if (ReferenceEquals(Current, this))
            {
                Current = null;
            }

            if (DataContext is SettingsViewModel vm)
            {
                vm.Features.Dispose();
                vm.AiHub.Dispose();
            }
        };
    }

    /// <summary>크기를 이미 정했는지. 창을 숨겼다 다시 보여도 한 번만 잰다.</summary>
    private bool _fitted;

    /// <summary>크기를 화면에 띄우기 전에 정한다. 열린 뒤에 정하면 창이 첫 범주 크기로 화면에 떴다가 가장 큰 범주 크기로 한 번 더 커지고
    /// 가운데로 옮겨 가는 것이 보인다(느린 PC 에서 더 뚜렷하다). Avalonia 는 첫 배치 → 소유자 지정 → 위치 잡기 → 화면에 띄우기 순서로 연다.
    /// 첫 배치 전에는 범주 내용이 아직 재지지 않고 소유자(폭 상한)도 없으므로, 소유자를 받는 순간에 잰다. 소유자 없이 여는 창은 열린 뒤에 잰다.</summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == OwnerProperty && change.NewValue is Window && IsVisible && !_fitted)
        {
            _fitted = true;
            FitLargestCategory();
            UpdateLayout();
        }
    }

    /// <summary>지금 열린 설정 창(하나만 연다). 도우미를 여는 길이 이 창의 「AI」 탭을 거치는 데 쓴다. 없으면 null.</summary>
    internal static SettingsWindow? Current { get; private set; }

    /// <summary>「드라이버」 탭의 찾아보기: 파일(dll·nupkg) 또는 폴더 하나의 로컬 경로. 취소하거나 로컬 경로가 아니면 null.</summary>
    private async Task<string?> PickDriverAsync(DriverSettingsPage page, bool folder)
    {
        var storage = StorageProvider;
        if (folder)
        {
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = page.FolderDialogTitle,
                AllowMultiple = false,
            }).ConfigureAwait(true);
            return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = page.FileDialogTitle,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(page.FileTypeName) { Patterns = ["*.dll", "*.nupkg"] }],
        }).ConfigureAwait(true);
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    /// <summary>「외부 적재 도구」의 찾아보기: 도구 실행 파일 하나의 로컬 경로. 취소하거나 로컬 경로가 아니면 null.</summary>
    private async Task<string?> PickToolAsync(ExternalToolEntry tool)
    {
        var name = tool.ExecutableName;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = tool.FileDialogTitle,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(tool.FileTypeName) { Patterns = [name + ".exe", name] }, FilePickerFileTypes.All],
        }).ConfigureAwait(true);
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    /// <summary>Fluent 템플릿이 안내 글자(PART_Placeholder)에 Opacity 0.5 를 직접 박아 스타일로는 되돌릴 수 없다. 반투명이면 어떤 색이든 4.5:1 에 못 미치므로
    /// 템플릿이 만들어질 때 불투명으로 돌린다(색은 axaml 의 PlaceholderForeground 테마 색).</summary>
    private static void SolidPlaceholder(object? sender, Avalonia.Controls.Primitives.TemplateAppliedEventArgs e)
    {
        if (e.NameScope.Find<TextBlock>("PART_Placeholder") is { } placeholder)
        {
            placeholder.Opacity = 1;
        }
    }

    /// <summary>본문 폭 상한(DIP). 헤드리스 측정에서 범주별 내용 폭은 428~886 이었고, 대부분 600 안쪽이며 넘는 쪽은 편집기(감사 열 칸)·업데이트(피드 주소 칸)처럼
    /// 입력 칸이 넓게 잡힌 경우였다. 760 이면 이 칸들이 조금 줄어들 뿐 잘리지 않는다. 주 창이 이보다 좁으면 주 창 폭까지만 연다.</summary>
    internal const double MaxBodyWidth = 760;

    /// <summary>작업 영역 높이에 대한 설정 창 높이 비율 상한.</summary>
    private const double WorkAreaHeightRatio = 0.85;

    /// <summary>범주를 하나씩 골라 내용 크기를 재고, 본문 크기를 그중 가장 큰 값으로 고정한다. 창은 내용에 맞추므로 그 뒤로 크기가 바뀌지 않는다.
    /// 폭은 <see cref="MaxBodyWidth"/> 와 주 창 폭 중 작은 값을 넘지 않는다(그 폭을 넘는 미리보기·긴 줄은 옆 스크롤, 안내 글은 줄바꿈).
    /// 창은 열 때 한 번만 커진다. 사용자가 창 크기를 직접 바꾸면 고정을 풀어 본문이 창을 따라간다.</summary>
    private void FitLargestCategory()
    {
        if (Content is not Control root)
        {
            return;
        }

        var margin = root.Margin;
        var marginWidth = margin.Left + margin.Right;
        var marginHeight = margin.Top + margin.Bottom;

        // 작업 영역과 주 창보다 크게 열지 않는다(넘치는 범주는 본문만 스크롤). 폭은 설계 상한도 넘지 않는다.
        var limit = Screens.ScreenFromWindow(this) is { } screen
            ? screen.WorkingArea.Size.ToSize(screen.Scaling)
            : Size.Infinity;
        // 상한은 글자가 커진 만큼 함께 커진다: 그대로 두면 큰 글자에서 이름 칸이 폭을 다 써 입력 칸이 창 밖으로 밀린다.
        var textRatio = Math.Max(1, FontSize / Appearance.ThemeService.BaseUiFontSize);
        var limitWidth = Math.Min(limit.Width, (MaxBodyWidth * textRatio) + marginWidth);
        var limitHeight = limit.Height * WorkAreaHeightRatio;
        if (Owner is { } owner)
        {
            limitWidth = Math.Min(limitWidth, owner.Bounds.Width);
            limitHeight = Math.Min(limitHeight, owner.Bounds.Height);
        }

        // 재는 동안은 창이 내용을 따라가지 않게 한다: SizeToContent 그대로면 범주를 고를 때마다 실제 창이 그 범주 크기로 바뀌어
        // 느린 PC 에서 창이 범주 수만큼 출렁여 보인다. 다 잰 뒤 되돌려 한 번만 커지게 한다.
        var sizeToContent = SizeToContent;
        SizeToContent = SizeToContent.Manual;
        var start = Categories.SelectedIndex;
        double width = 0, height = 0;
        for (var i = 0; i < Categories.ItemCount; i++)
        {
            Categories.SelectedIndex = i;
            UpdateLayout();
            // 폭을 상한으로 막고 재야 줄바꿈 글·옆 스크롤 영역이 상한 안에서 자리를 잡는다(무한 폭이면 한 줄 길이가 그대로 폭이 된다).
            root.Measure(new Size(limitWidth, double.PositiveInfinity));
            width = Math.Max(width, root.DesiredSize.Width - marginWidth);
            height = Math.Max(height, root.DesiredSize.Height - marginHeight);
        }

        Categories.SelectedIndex = start;

        width = Math.Min(width, limitWidth - marginWidth);
        height = Math.Min(height, limitHeight - marginHeight);

        root.Width = width;
        root.Height = height;
        SizeToContent = sizeToContent;
        var centered = false;
        Resized += (_, e) =>
        {
            if (e.Reason == WindowResizeReason.User)
            {
                root.Width = double.NaN;
                root.Height = double.NaN;
            }
            else if (!centered && Owner is Window owner && owner.FrameSize is { } ownerFrame && FrameSize is { } frame)
            {
                // 커진 만큼 왼쪽 위가 그대로라 주 창 가운데에서 벗어난다: 한 번 다시 가운데로.
                centered = true;
                var offset = PixelPoint.FromPoint(
                    new Point((ownerFrame.Width - frame.Width) / 2, (ownerFrame.Height - frame.Height) / 2), owner.DesktopScaling);
                Position = owner.Position + offset;
            }
        };
    }
}
