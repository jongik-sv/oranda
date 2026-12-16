using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Oranda.App.Shell.Settings;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>
/// AI 대화 입력칸의 높이 조절(사용자 요청 2026-12-16). 입력 영역 위 경계의 손잡이를 끌면 그 높이로 고정하고, 두 번 누르면 글에 맞춰 늘어나는 자동으로 돌아간다.
/// 고른 높이는 설정 <c>ai.chatInputHeight</c> 에 기억한다(<c>ai</c> 섹션은 바뀌어도 알림이 나가지 않아 대화나 AI 연결에 영향이 없다).
/// 대화 목록이 <see cref="MinConversation"/> 아래로 줄지 않게 화면에서는 더 낮게 보일 수 있지만, 기억한 높이는 그대로라 창이 커지면 돌아온다.
/// </summary>
internal sealed class ChatInputResizer
{
    /// <summary>입력칸의 가장 작은 높이(DIP). 자동 높이의 처음 크기와 같다.</summary>
    public const double MinHeight = 48;

    /// <summary>자동일 때 글에 맞춰 늘어나는 상한(DIP).</summary>
    public const double AutoMaxHeight = 120;

    /// <summary>입력칸을 아무리 키워도 남기는 대화 목록의 높이(DIP).</summary>
    public const double MinConversation = 80;

    /// <summary>입력 영역 위의 경계선 두께.</summary>
    private const double BorderLine = 1;

    private readonly AiChatView _view;
    private readonly Control _title;
    private readonly Control _handle;
    private readonly StackPanel _panel;
    private readonly TextBox _box;
    private readonly ScrollViewer _conversation;
    private readonly Func<SettingsService?> _settings;

    /// <summary>고른 높이. null = 자동.</summary>
    private double? _height;

    /// <summary>끌기의 시작: 포인터 자리, 입력칸 높이, 자동이었고 이미 가장 작았나.</summary>
    private (double Y, double Height, bool SmallestAuto)? _drag;
    private bool _moved;

    /// <param name="view">대화 창. 전체 높이와 포인터 자리의 기준이다(손잡이는 끄는 동안 따라 움직인다).</param>
    /// <param name="title">제목 줄.</param>
    /// <param name="handle">입력 영역 위 경계의 손잡이.</param>
    /// <param name="panel">입력 영역의 줄들(안내·첨부·입력칸·단추).</param>
    /// <param name="box">입력칸.</param>
    /// <param name="conversation">대화 목록.</param>
    /// <param name="settings">설정 서비스. 없으면 이 화면에서만 기억한다.</param>
    public ChatInputResizer(AiChatView view, Control title, Control handle, StackPanel panel, TextBox box, ScrollViewer conversation, Func<SettingsService?> settings)
    {
        (_view, _title, _handle, _panel, _box, _conversation, _settings) = (view, title, handle, panel, box, conversation, settings);
        handle.PointerPressed += OnPressed;
        handle.PointerMoved += OnMoved;
        handle.PointerReleased += (_, e) => e.Pointer.Capture(null);
        handle.PointerCaptureLost += (_, _) => Finish();
        view.AttachedToVisualTree += (_, _) => Load();
        view.SizeChanged += (_, _) => Apply();
        panel.SizeChanged += (_, _) => Apply(); // 첨부·안내 줄이 생기면 그만큼 양보한다
    }

    /// <summary>마지막 설정 저장(시험용). 저장하지 않았으면 완료된 Task.</summary>
    internal Task LastSave { get; private set; } = Task.CompletedTask;

    private void Load()
    {
        if (_settings() is { } settings)
        {
            _height = settings.Current.Ai.ChatInputHeight is { } saved && double.IsFinite(saved) ? Math.Max(MinHeight, saved) : null;
        }

        Apply();
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_handle).Properties.IsLeftButtonPressed)
        {
            return;
        }

        e.Handled = true;
        if (e.ClickCount == 2)
        {
            Choose(null);
            Save();
            return;
        }

        _drag = (e.GetPosition(_view).Y, _box.Bounds.Height, _height is null && _box.Bounds.Height < MinHeight + 1);
        _moved = false;
        _handle.Classes.Set("dragging", true);
        e.Pointer.Capture(_handle);
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_drag is not { } start)
        {
            return;
        }

        var dy = e.GetPosition(_view).Y - start.Y;
        if (!_moved && Math.Abs(dy) < 2)
        {
            return; // 누르기만 한 손의 떨림으로 자동 높이를 고정하지 않는다
        }

        _moved = true;
        var height = Math.Clamp(start.Height - dy, MinHeight, Room());

        // 더 줄일 수 없는 자동 높이를 아래로 끌면 그대로 둔다: 크기는 같은데 글에 맞춰 늘어나던 것만 멈추지 않게
        Choose(start.SmallestAuto && height <= MinHeight ? null : height);
    }

    private void Finish()
    {
        if (_drag is null)
        {
            return;
        }

        _drag = null;
        _handle.Classes.Set("dragging", false);
        if (_moved)
        {
            Save();
        }
    }

    private void Choose(double? height)
    {
        var atEnd = _conversation.Offset.Y + _conversation.Viewport.Height >= _conversation.Extent.Height - 24;
        _height = height;
        Apply();
        if (atEnd)
        {
            Dispatcher.UIThread.Post(_conversation.ScrollToEnd, DispatcherPriority.Background); // 맨 아래를 보고 있었으면 계속 보인다
        }
    }

    private void Apply()
    {
        _box.MaxHeight = _height is null ? AutoMaxHeight : double.PositiveInfinity;
        _box.Height = _height is { } height ? Math.Min(height, Room()) : double.NaN;
    }

    /// <summary>대화 목록을 <see cref="MinConversation"/> 만큼 남기고 입력칸이 쓸 수 있는 높이. 아직 배치 전이면 제한이 없다.</summary>
    private double Room()
    {
        if (_view.Bounds.Height <= 0)
        {
            return double.PositiveInfinity;
        }

        // 입력 영역이 잘렸을 때도 맞도록 배치된 크기가 아니라 줄마다 원하는 크기를 더한다.
        var others = _panel.Children.Where(c => c.IsVisible && c != _box).ToList();
        var rest = others.Sum(c => c.DesiredSize.Height) + (_panel.Spacing * others.Count) + _panel.Margin.Top + _panel.Margin.Bottom + BorderLine;
        return Math.Max(MinHeight, _view.Bounds.Height - _title.DesiredSize.Height - rest - MinConversation);
    }

    private void Save()
    {
        if (_settings() is { } settings)
        {
            LastSave = SaveAsync(settings, _height);
        }
    }

    private static async Task SaveAsync(SettingsService settings, double? height)
    {
        try
        {
            await settings.UpdateAsync(s => s with { Ai = s.Ai with { ChatInputHeight = height } }).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Trace.TraceWarning("AI 대화 입력칸의 높이를 저장하지 못했다: {0}", ex.Message); // 이 화면은 고른 대로 둔다
        }
    }
}
