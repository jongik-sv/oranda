using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Oranda.App.Features.Ai.Wiki;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Wiki;

namespace Oranda.App.Features.Ai.Chat;

public partial class AiChatView : UserControl
{
    private static readonly FilePickerFileType ImageFiles = new("이미지") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.gif", "*.webp", "*.bmp"] };

    /// <summary>파일 선택 창의 기본 거르개: 이미지와 붙일 수 있는 파일(사용자 요청 2026-12-11).</summary>
    private static readonly FilePickerFileType AttachableFiles = new("이미지·SQL·텍스트·PDF")
    {
        Patterns =
        [
            "*.png", "*.jpg", "*.jpeg", "*.gif", "*.webp", "*.bmp", "*.sql", "*.pls", "*.pks", "*.pkb", "*.pck", "*.prc", "*.fnc", "*.trg", "*.vw", "*.txt", "*.md", "*.csv",
            "*.tsv", "*.json", "*.xml", "*.yaml", "*.yml", "*.log", "*.ini", "*.properties", "*.java", "*.cs", "*.py", "*.js", "*.ts", "*.html", "*.css", "*.sh", "*.ps1",
            "*.bat", "*.pdf",
        ],
    };

    private static readonly FilePickerFileType AnyFiles = new("모든 파일") { Patterns = ["*"] };

    public AiChatView()
    {
        InitializeComponent();
        DragDrop.SetAllowDrop(this, true);

        // 입력칸(TextBox)은 Ctrl/Cmd+V 를 자기가 처리해 이미지만 있는 클립보드는 삼킨다: 터널 단계에서 먼저 받아 이미지가 있는지 본다.
        DraftBox.AddHandler(KeyDownEvent, OnDraftKeyDown, RoutingStrategies.Tunnel);

        // 끌어 놓기: 입력칸은 글 끌어 놓기를 받으므로 터널 단계에서 이미지·파일일 때만 가로챈다(글 끌어 놓기는 그대로).
        AddHandler(DragDrop.DragOverEvent, OnDragOver, RoutingStrategies.Tunnel);
        AddHandler(DragDrop.DropEvent, OnDrop, RoutingStrategies.Tunnel);
        AttachButton.Click += async (_, _) => await PickFilesAsync();
        WikiChip.Click += (_, _) => OpenWikiMenu();
        ModelChip.Click += (_, _) => OpenModelMenu();
        ProblemReportButton.Click += async (_, _) => await OpenProblemReportAsync();
        AttachedToVisualTree += (_, _) =>
        {
            ConnectAi();
            SyncProgressTimer();
            ResumeScrollPlace();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _progressTimer.Stop();
            if (_observed is { } left)
            {
                left.ScrollPlace = _followEnd ? double.PositiveInfinity : ConversationScroll.Offset.Y;
            }
        };
        DataContextChanged += (_, _) =>
        {
            ConnectAi();
            ObserveViewModel();
        };
        _progressTimer.Tick += (_, _) => Vm?.RefreshProgress();
        ConversationScroll.ScrollChanged += OnConversationScrollChanged;
        _selection = new ChatTextSelection(ConversationScroll, ConversationContent);
        InputResizer = new ChatInputResizer(this, TitleRow, InputResizeHandle, InputPanel, DraftBox, ConversationScroll, () => InputSettings());
    }

    private readonly ChatTextSelection _selection;

    /// <summary>입력칸 높이 조절(시험용으로 열어 둔다).</summary>
    internal ChatInputResizer InputResizer { get; }

    /// <summary>고른 입력칸 높이를 기억할 설정 서비스. 시험이 바꿔 낀다.</summary>
    internal Func<SettingsService?> InputSettings { get; init; } = () => ServicesProvider()?.GetService(typeof(SettingsService)) as SettingsService;

    /// <summary>대화 창의 여러 문단 선택(시험용).</summary>
    internal ChatTextSelection Selection => _selection;

    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private AiChatViewModel? _observed;
    private bool _followEnd = true;

    private void ObserveViewModel()
    {
        if (_observed is not null)
        {
            _observed.PropertyChanged -= OnViewModelPropertyChanged;
            _observed.Entries.CollectionChanged -= OnEntriesChanged;
            _observed.ProblemReportRequested -= OnProblemReportRequested;
        }

        _observed = Vm;
        _selection.Reset(); // 다른 대화로 바뀌면 이전 선택은 의미가 없다
        if (_observed is not null)
        {
            _observed.PropertyChanged += OnViewModelPropertyChanged;
            _observed.Entries.CollectionChanged += OnEntriesChanged;
            _observed.ProblemReportRequested += OnProblemReportRequested;
        }

        SyncProgressTimer();
    }

    // 새 대화(Reset)면 선택을 지운다. 항목이 지워지거나 바뀔 때(스트리밍은 마지막 항목을 토큰마다 바꾼다)는 화면이 새로 그려진 뒤
    // 선택한 글 칸이 떨어졌는지만 보고 지운다. 항목이 덧붙는 것은 선택에 영향이 없다.
    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            _selection.Reset();
        }
        else if (e.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace)
        {
            Dispatcher.UIThread.Post(_selection.DropIfDetached, DispatcherPriority.Background);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AiChatViewModel.IsRunning))
        {
            SyncProgressTimer();
            if (Vm is { IsRunning: true })
            {
                _followEnd = true; // 새로 보내면 진행 줄이 보이게 맨 아래로 돌아간다
                Dispatcher.UIThread.Post(() => ConversationScroll.ScrollToEnd(), DispatcherPriority.Background);
            }
        }
    }

    // 화면에 붙어 있고 실행 중일 때만 초를 센다.
    private void SyncProgressTimer() => _progressTimer.IsEnabled = this.IsAttachedToVisualTree() && Vm is { IsRunning: true };

    // 실행 중 대화가 늘면 맨 아래를 따라간다. 사용자가 위로 올리면 따라가지 않고, 맨 아래로 돌아오면 다시 따라간다.
    private void OnConversationScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        var grew = e.ExtentDelta.Y > 0;
        if (grew && _followEnd && Vm is { IsRunning: true } && !_selection.IsDragging) // 드래그 중에는 화면이 저절로 움직이지 않게 한다
        {
            ConversationScroll.ScrollToEnd();
        }
        else if (!grew)
        {
            var scroll = ConversationScroll;
            _followEnd = scroll.Offset.Y + scroll.Viewport.Height >= scroll.Extent.Height - 24;
        }
    }

    // 배치를 다시 지으면(「기본 배치로」) 화면이 새로 만들어져 맨 위에서 시작한다: 옛 화면이 보던 자리를 한 번 그린 뒤 이어받는다.
    private void ResumeScrollPlace()
    {
        if (Vm is { ScrollPlace: { } place } vm)
        {
            vm.ScrollPlace = null;
            Dispatcher.UIThread.Post(() => ConversationScroll.Offset = ConversationScroll.Offset.WithY(place), DispatcherPriority.Background);
        }
    }

    /// <summary>
    /// 대화 창이 앱에 붙으면 AI 에 잇는다: 튜닝을 시작하기 전에도 입력칸이 열려 있고 보낸 글이 AI 로 간다.
    /// 앱 서비스가 없는 곳(모델만 만들어 쓰는 시험)에서는 아무것도 하지 않는다.
    /// </summary>
    private void ConnectAi()
    {
        if (Vm is { } vm && ServicesProvider() is { } services)
        {
            Oranda.App.Features.Ai.Tuning.AiTuningLauncher.For(services).EnsureChat(vm);
            vm.Wiki ??= ResolveWiki(services);
            vm.WikiLint ??= ResolveWikiLint(services);
            if (ResolveRegisterFlow(services) is { } register)
            {
                vm.AddWikiArea ??= register.AddAreaAsync;
                vm.CreateWikiFromFolder ??= (connection, folder, ct) => register.AddAreaAsync(connection, folder, ct);
            }

            vm.OpenMyQueries ??= ct => Oranda.App.Features.Ai.Wiki.Library.MyWikiQueriesCommands.ShowAsync(services, ct);
            vm.OpenWikiAreas ??= async ct => await Oranda.App.Features.Ai.Wiki.Areas.WikiAreasCommands.ShowAsync(services, ct).ConfigureAwait(true);
            ConnectWikiConnection(vm, services);
        }
    }

    private Oranda.App.Features.Execution.ExecutionState? _wikiState;
    private Oranda.App.Features.ConnectionManager.SessionRouter? _wikiRouter;

    /// <summary>
    /// 위키 칩이 보이는 세션의 접속을 따르게 한다(위키는 접속마다 고른다). 일반 대화가 쓰는 접속(<c>ExecutionState.ShownProfile</c>)과 같은 값을 쓰고,
    /// 보이는 세션이 없으면 활성 SQL 탭이 묶인 접속하지 않은 접속(<c>SessionRouter.ShownMissing</c>, 위키로 보내기가 쓰는 접속과 같다, 사용자 문제 제보 2026-12-11)을 쓴다.
    /// 보이는 세션이나 묶인 접속이 바뀌면(<c>Shown*</c>·라우터 알림) 칩을 다시 그린다.
    /// </summary>
    private void ConnectWikiConnection(AiChatViewModel vm, IServiceProvider services)
    {
        if (services.GetService(typeof(Oranda.Core.Events.IEventBus)) is not Oranda.Core.Events.IEventBus bus)
        {
            return;
        }

        var state = Oranda.App.Features.Execution.ExecutionState.For(bus);
        var router = Oranda.App.Features.ConnectionManager.SessionRouter.Find(services);
        vm.ConnectionIdProvider = () => state.ShownProfile?.Id ?? router?.ShownMissing;
        if (!ReferenceEquals(_wikiRouter, router))
        {
            if (_wikiRouter is not null)
            {
                _wikiRouter.Changed -= OnRouterChanged;
            }

            _wikiRouter = router;
            if (router is not null)
            {
                router.Changed += OnRouterChanged;
            }
        }

        if (!ReferenceEquals(_wikiState, state))
        {
            if (_wikiState is not null)
            {
                _wikiState.PropertyChanged -= OnExecutionStateChanged;
            }

            _wikiState = state;
            state.PropertyChanged += OnExecutionStateChanged;
        }

        vm.OnConnectionMaybeChanged();
    }

    private void OnExecutionStateChanged(object? sender, PropertyChangedEventArgs e) =>
        Dispatcher.UIThread.Post(() => Vm?.OnConnectionMaybeChanged());

    private void OnRouterChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => Vm?.OnConnectionMaybeChanged());

    /// <summary>위키 붙이기 흐름을 앱 서비스에서 꺼낸다. 위키 폴더 살피기(<see cref="IWikiFolderScanner"/>)가 없는 빌드면 null(칩이 꺼진다).</summary>
    private static WikiAttachFlow? ResolveWiki(IServiceProvider services)
    {
        try
        {
            return services.GetService(typeof(WikiAttachFlow)) as WikiAttachFlow;
        }
        catch (InvalidOperationException ex)
        {
            System.Diagnostics.Trace.TraceWarning("위키 연결을 만들지 못했습니다: {0}", ex.Message);
            return null;
        }
    }

    /// <summary>위키 점검 흐름을 앱 서비스에서 꺼낸다. 없으면 null(메뉴에 「위키 점검」 이 없다).</summary>
    private static WikiLintFlow? ResolveWikiLint(IServiceProvider services)
    {
        try
        {
            return services.GetService(typeof(WikiLintFlow)) as WikiLintFlow;
        }
        catch (InvalidOperationException ex)
        {
            System.Diagnostics.Trace.TraceWarning("위키 점검을 만들지 못했습니다: {0}", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// 칩 메뉴의 「업무 추가…」 가 쓸 레벨 1 업무 준비(<see cref="Oranda.App.Features.Ai.Wiki.Register.WikiRegisterFlow.AddAreaAsync"/>). 없는 빌드면 null(그 줄을 누를 수 없다).
    /// </summary>
    private static Oranda.App.Features.Ai.Wiki.Register.WikiRegisterFlow? ResolveRegisterFlow(IServiceProvider services)
    {
        try
        {
            return services.GetService(typeof(Oranda.App.Features.Ai.Wiki.Register.WikiRegisterFlow)) as Oranda.App.Features.Ai.Wiki.Register.WikiRegisterFlow;
        }
        catch (InvalidOperationException ex)
        {
            System.Diagnostics.Trace.TraceWarning("업무 준비를 만들지 못했습니다: {0}", ex.Message);
            return null;
        }
    }

    /// <summary>작업 모델 칩 메뉴를 연다.</summary>
    private void OpenModelMenu()
    {
        if (Vm is not { ModelChipEnabled: true } vm)
        {
            return;
        }

        BuildModelFlyout(vm).ShowAt(ModelChip);
    }

    /// <summary>작업 모델 칩 메뉴: 모델의 줄(<see cref="AiChatViewModel.BuildModelMenu"/>)을 라디오처럼 체크한 메뉴 항목으로 옮긴다.</summary>
    internal static MenuFlyout BuildModelFlyout(AiChatViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(vm);
        var flyout = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedLeft };
        foreach (var choice in vm.BuildModelMenu())
        {
            var item = new MenuItem
            {
                Header = choice.Label,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = choice.IsChecked,
                IsEnabled = choice.IsEnabled,
            };
            if (choice.Tip is { } tip)
            {
                ToolTip.SetTip(item, tip);
                ToolTip.SetShowOnDisabled(item, true);
            }

            item.Click += async (_, _) => await vm.ChooseModelAsync(choice);
            flyout.Items.Add(item);
        }

        return flyout;
    }

    /// <summary>위키 칩 메뉴를 연다: 모델이 만든 줄을 메뉴 항목으로 옮긴다.</summary>
    private void OpenWikiMenu()
    {
        if (Vm is not { WikiChipEnabled: true } vm)
        {
            return;
        }

        BuildWikiFlyout(vm).ShowAt(WikiChip);
    }

    /// <summary>
    /// 칩 메뉴: 모델의 줄(<see cref="AiChatViewModel.BuildWikiMenu"/>)을 메뉴 항목으로 옮긴다. 절 머리는 누를 수 없는 줄로,
    /// 누를 수 없는 줄(기본 업무·찾을 수 없는 폴더)도 툴팁(폴더)은 보인다.
    /// </summary>
    internal static MenuFlyout BuildWikiFlyout(AiChatViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(vm);
        var flyout = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedLeft };
        foreach (var choice in vm.BuildWikiMenu())
        {
            if (choice.Action == WikiMenuAction.Separator)
            {
                flyout.Items.Add(new Separator());
                continue;
            }

            var item = new MenuItem
            {
                Header = WikiMenuHeader(choice),
                ToggleType = choice.IsCheckable ? MenuItemToggleType.CheckBox : MenuItemToggleType.None,
                IsChecked = choice.IsChecked,
                IsEnabled = choice.IsEnabled,
            };
            if (choice.Action == WikiMenuAction.Header)
            {
                item.FontWeight = FontWeight.SemiBold;
                item.Focusable = false;
                flyout.Items.Add(item);
                continue;
            }

            if (choice.Tip is { } tip)
            {
                ToolTip.SetTip(item, tip);
                ToolTip.SetShowOnDisabled(item, true);
            }

            item.Click += async (_, _) => await vm.RunWikiMenuAsync(choice);
            flyout.Items.Add(item);
        }

        return flyout;
    }

    /// <summary>메뉴 줄 머리: 이름, 같은 폴더를 쓰는 위키면 그 옆에 방식을 작게(설계 결정 16).</summary>
    private static object WikiMenuHeader(WikiMenuChoice choice)
    {
        if (choice.Hint is not { } hint)
        {
            return choice.Header;
        }

        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = choice.Header, VerticalAlignment = VerticalAlignment.Center });
        var small = new TextBlock { Text = hint, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center };
        small.Bind(TextBlock.FontSizeProperty, small.GetResourceObservable("OrandaFontSizeSmall"));

        panel.Children.Add(small);
        return panel;
    }

    /// <summary>끌어 놓은 것이 폴더면 그 로컬 경로(첫 폴더). 폴더가 없으면 null.</summary>
    internal static string? DroppedFolder(IDataTransfer data)
    {
        if (!data.Contains(DataFormat.File) || data.TryGetFiles() is not { Length: > 0 } items)
        {
            return null;
        }

        return items.OfType<IStorageFolder>().Select(f => f.TryGetLocalPath()).FirstOrDefault(p => p is not null)
            ?? items.Select(i => i.TryGetLocalPath()).FirstOrDefault(p => p is not null && System.IO.Directory.Exists(p));
    }

    /// <summary>대화 창을 AI 에 이을 때 쓰는 앱 서비스 모음을 찾는 쪽. 기본은 앱의 서비스이고 시험에서 바꾼다.</summary>
    internal static Func<IServiceProvider?> ServicesProvider { get; set; } = () => (Avalonia.Application.Current as App)?.Services;

    private AiChatViewModel? Vm => DataContext as AiChatViewModel;

    /// <summary>대화 창 안의 카드(위키 진단 카드)가 보고서 창을 열어 달라고 했다.</summary>
    private async void OnProblemReportRequested(object? sender, EventArgs e) => await OpenProblemReportAsync();

    /// <summary>「문제 보고서 저장…」: 지금 대화의 재료로 보고서 창을 모달로 띄운다(주 창이 없으면 아무것도 하지 않는다).</summary>
    private async Task OpenProblemReportAsync()
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        var model = await vm.CreateProblemReportAsync().ConfigureAwait(true);
        await Oranda.App.Features.Ai.ProblemReport.ProblemReportDialog.ShowAsync(owner, model).ConfigureAwait(true);
    }

    /// <summary>
    /// 붙여 넣기: 클립보드를 읽어 이미지만 있으면 첨부하고, 글이 있거나 이미지가 없으면 원래 붙여 넣기(<see cref="TextBox.Paste"/>)를 한다.
    /// 클립보드 읽기는 비동기라 키를 먼저 처리한 것으로 표시하고, 글 붙여 넣기는 읽은 뒤에 직접 실행한다.
    /// </summary>
    private async void OnDraftKeyDown(object? sender, KeyEventArgs e)
    {
        // 플랫폼의 붙여 넣기 단축키(Windows Ctrl+V·Shift+Insert, macOS Cmd+V)만 가로챈다. 그 밖의 키 조합은 입력칸이 그대로 처리한다.
        var paste = this.GetPlatformSettings()?.HotkeyConfiguration.Paste.Any(g => g.Matches(e)) == true;
        if (!paste || Vm is not { CanType: true } vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        e.Handled = true;
        try
        {
            // 탐색기·Finder 에서 복사한 파일 목록이 먼저다: 이미지 파일은 이미지로, 그 밖의 파일은 파일 첨부로 나눈다(파일 아이콘 그림을 이미지로 붙이지 않게).
            var copied = await AiFileSources.ClipboardFilesAsync(clipboard);
            if (copied.Any(i => i is IStorageFile))
            {
                await AttachItemsAsync(vm, copied);
                return;
            }

            var read = await AiImageSources.ReadClipboardAsync(clipboard, vm.RemainingSlots);
            if (read.PreferImages)
            {
                await vm.AddImagesAsync(read.Images);
                return;
            }
        }
#pragma warning disable CA1031 // 클립보드를 읽지 못하면 이미지가 없는 것으로 보고 글 붙여 넣기로 넘어간다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
        }

        DraftBox.Paste();
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        try
        {
            if (AiImageSources.HasImage(e.DataTransfer) || AiFileSources.HasFile(e.DataTransfer))
            {
                e.DragEffects = Vm is { CanType: true } ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            }
            else if (DroppedFolder(e.DataTransfer) is not null)
            {
                // 폴더 = 위키 붙이기(설계 §4 1단계). 칩을 누를 수 없으면(Claude Code 아님·실행 중) 받지 않는다.
                e.DragEffects = Vm is { WikiChipEnabled: true } ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            }
        }
#pragma warning disable CA1031 // 플랫폼이 끌어 놓기 데이터를 못 읽어도 입력칸의 기본 처리로 넘긴다(동기 처리기라 예외를 내면 미처리 예외가 된다).
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
        }
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        bool hasImage;
        bool hasFile;
        string? folder;
        try
        {
            hasImage = AiImageSources.HasImage(e.DataTransfer);
            hasFile = AiFileSources.HasFile(e.DataTransfer);
            folder = hasImage || hasFile ? null : DroppedFolder(e.DataTransfer);
        }
#pragma warning disable CA1031 // 위 DragOver 와 같다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return;
        }

        if (folder is not null && Vm is { WikiChipEnabled: true } wikiVm)
        {
            e.Handled = true;
            await wikiVm.AttachWikiFolderAsync(folder);
            return;
        }

        if (!hasImage && !hasFile || Vm is not { } vm)
        {
            return;
        }

        e.Handled = true;
        if (hasFile || e.DataTransfer.TryGetFiles() is { Length: > 0 })
        {
            // 파일 목록: 이미지 파일은 이미지로, 그 밖의 파일은 파일 첨부로(사용자 요청 2026-12-11).
            await AttachItemsAsync(vm, e.DataTransfer.TryGetFiles() ?? []);
            return;
        }

        var images = await AiImageSources.ReadDroppedAsync(e.DataTransfer, vm.RemainingSlots);
        if (images.Count > 0)
        {
            await vm.AddImagesAsync(images);
        }
    }

    private async Task PickFilesAsync()
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        try
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "이미지·파일 첨부",
                AllowMultiple = true,
                FileTypeFilter = vm.CanAttach ? [AttachableFiles, ImageFiles, AnyFiles] : [AttachableFiles, AnyFiles],
            });
            if (files.Count > 0)
            {
                await AttachItemsAsync(vm, files);
            }
        }
#pragma warning disable CA1031 // 단추 처리기(async void)라 예외를 밖으로 내면 앱 전역 미처리 예외가 된다: 알려 주고 끝낸다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            vm.AttachNotice = "이미지 파일을 읽지 못했습니다: " + ex.Message;
        }
    }

    /// <summary>
    /// 파일 목록을 붙인다: 이미지 파일은 이미지 입구로(<see cref="AiChatViewModel.AddImagesAsync"/>), 그 밖의 파일은 파일 첨부로(<see cref="AiChatViewModel.AddFiles"/>).
    /// 두 쪽의 안내(장수 초과·형식 거절 등)는 합쳐서 보인다.
    /// </summary>
    internal static async Task AttachItemsAsync(AiChatViewModel vm, IReadOnlyList<IStorageItem> items)
    {
        string? imageNotice = null;
        if (items.OfType<IStorageFile>().Any(f => AiImageSources.IsImageFileName(f.Name)))
        {
            await vm.AddImagesAsync(await AiImageSources.ReadFilesAsync(items, vm.RemainingSlots));
            imageNotice = vm.AttachNotice;
        }

        if (items.Any(AiFileSources.IsAttachableFile))
        {
            vm.AddFiles(await AiFileSources.ReadAsync(items, vm.RemainingFileSlots));
            vm.AttachNotice = string.Join(' ', new[] { imageNotice, vm.AttachNotice }.Where(t => !string.IsNullOrEmpty(t))) is { Length: > 0 } both ? both : null;
        }
    }
}
