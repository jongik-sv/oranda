using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Oranda.App.Shell.Icons;
using Oranda.Core.Ai.A2ui;

namespace Oranda.App.Features.Ai.Chat.A2ui;

/// <summary>
/// AI 가 만든 화면 하나(A2UI 표면). 머리에 늘 「AI가 만든 화면」 을 적어 앱이 띄운 카드와 구분한다.
/// 부품이 바뀌면 다시 그리고, 데이터만 바뀌면 묶인 값만 다시 읽는다(쓰던 글 칸의 초점이 남는다). 닫힌 화면은 누를 수 없다.
/// </summary>
public sealed class A2uiSurfaceView : Border
{
    public static readonly StyledProperty<ChatA2uiScreen?> ScreenProperty = AvaloniaProperty.Register<A2uiSurfaceView, ChatA2uiScreen?>(nameof(Screen));

    private readonly TextBlock _title = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private ChatA2uiScreen? _connected;
    private A2uiRenderer? _renderer;
    private bool _attached;
    private bool _rebuildPosted;

    static A2uiSurfaceView() => ScreenProperty.Changed.AddClassHandler<A2uiSurfaceView>((view, _) => view.Connect());

    public A2uiSurfaceView()
    {
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(12, 8, 12, 12);
        this.Bind(BorderBrushProperty, this.GetResourceObservable("OrandaSeparatorBrush"));

        _title.Bind(TextBlock.FontSizeProperty, _title.GetResourceObservable("OrandaFontSizeSmall"));
        _title.Opacity = 0.72;
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 8) };
        if (ShellIcons.Create("aiTune", 14) is { } icon)
        {
            head.Children.Add(icon);
        }

        head.Children.Add(_title);
        DockPanel.SetDock(head, Avalonia.Controls.Dock.Top);
        Child = new DockPanel { Children = { head, _body } };
    }

    public ChatA2uiScreen? Screen
    {
        get => GetValue(ScreenProperty);
        set => SetValue(ScreenProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        Connect();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        Connect();
    }

    // 화면 상태는 대화가 갖고 오래 살지만 그리는 쪽은 배치를 다시 지을 때마다 새로 생긴다: 붙어 있는 동안만 듣는다.
    private void Connect()
    {
        var screen = _attached ? Screen : null;
        if (ReferenceEquals(screen, _connected))
        {
            return;
        }

        if (_connected is { } left)
        {
            left.Surface.Changed -= OnSurfaceChanged;
            left.Host.PropertyChanged -= OnHostChanged;
            left.Host.RevealRequested -= OnRevealRequested;
        }

        _connected = screen;
        if (screen is null)
        {
            return;
        }

        screen.Surface.Changed += OnSurfaceChanged;
        screen.Host.PropertyChanged += OnHostChanged;
        screen.Host.RevealRequested += OnRevealRequested;
        Rebuild();
    }

    private void Rebuild()
    {
        if (_connected is not { } screen)
        {
            return;
        }

        var renderer = new A2uiRenderer(screen, RequestRebuild);
        _renderer = renderer;
        _body.Content = null;
        Guard(() => _body.Content = renderer.Build());
        ShowClosed(screen.Surface.IsClosed);
    }

    /// <summary>AI 가 쓴 값이 컨트롤을 깨뜨려도 대화 창은 살아 있어야 한다: 그 화면 자리에만 그리지 못했다고 적는다.</summary>
    private void Guard(Action draw)
    {
        try
        {
            draw();
        }
#pragma warning disable CA1031 // 어떤 실패든 화면 하나의 실패로 끝낸다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            System.Diagnostics.Trace.TraceError("AI 가 만든 화면을 그리지 못했다: {0}", ex);
            _renderer = null;
            _body.Content = new TextBlock { Text = A2uiText.L(A2uiText.Failed), TextWrapping = TextWrapping.Wrap };
        }
    }

    /// <summary>다음 차례에 다시 그린다: 값을 바꾼 입력 칸의 이벤트 처리 중에 그 칸을 떼어 내지 않는다.</summary>
    private void RequestRebuild()
    {
        if (_rebuildPosted)
        {
            return;
        }

        _rebuildPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _rebuildPosted = false;
            Rebuild();
        });
    }

    private void OnSurfaceChanged(A2uiChange change)
    {
        switch (change)
        {
            case A2uiChange.Components:
                RequestRebuild();
                break;
            case A2uiChange.Data:
                Guard(() => _renderer?.RefreshValues());
                break;
            case A2uiChange.Closed:
                ShowClosed(closed: true);
                break;
        }
    }

    private void OnHostChanged(object? sender, PropertyChangedEventArgs e) => Guard(() => _renderer?.RefreshButtons());

    private void OnRevealRequested(A2uiSurface surface)
    {
        if (ReferenceEquals(surface, _connected?.Surface))
        {
            this.BringIntoView();
        }
    }

    private void ShowClosed(bool closed)
    {
        _title.Text = A2uiText.L(closed ? A2uiText.ClosedHeader : A2uiText.Header);
        _body.IsEnabled = !closed;
        _body.Opacity = closed ? 0.6 : 1;
    }
}
