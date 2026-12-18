using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Oranda.App.Tests.Shell.Headless;

/// <summary>
/// 글을 칠 수 있는 콤보 상자(IsEditable)의 글자가 고르기만 하는 콤보 상자와 같은 높이에 앉는가(사용자 요청 2026-12-18: 2~3 DIP 위에 앉았다).
/// 안의 글 칸(PART_EditableTextBox)이 높이를 다 채워 글자가 위로 붙었다. 앱 스타일이 그 칸의 글을 가운데에 둔다(<c>App.axaml</c>).
/// </summary>
public sealed class EditableComboTextTests
{
    private const string Sample = "가나다 ABC";

    [Theory]
    [InlineData(null)]
    [InlineData("compact")]
    public Task Typed_text_sits_where_picked_text_sits(string? style) => HeadlessHost.Run(() =>
    {
        var picked = new ComboBox { ItemsSource = new[] { Sample }, SelectedIndex = 0, Width = 220 };
        var typed = new ComboBox { IsEditable = true, ItemsSource = new[] { Sample }, Text = Sample, Width = 220 };
        if (style is not null)
        {
            picked.Classes.Add(style);
            typed.Classes.Add(style);
        }

        var window = new Window { Width = 400, Height = 140, Content = new StackPanel { Margin = new Thickness(16), Spacing = 12, Children = { picked, typed } } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        try
        {
            Render(window, style ?? "default");
            var pickedTop = TextOf(picked).TranslatePoint(default, picked)!.Value.Y;
            var typedTop = TextOf(typed).TranslatePoint(default, typed)!.Value.Y;
            Assert.Equal(picked.Bounds.Height, typed.Bounds.Height);
            Assert.InRange(typedTop - pickedTop, -1, 1);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>글이 그려지는 요소: 칠 수 있는 상자는 글 칸의 TextPresenter, 고르기만 하는 상자는 고른 글의 TextBlock.</summary>
    private static Visual TextOf(Control control) =>
        control.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() as Visual
        ?? control.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == Sample);

    /// <summary>ORANDA_RENDER_DIR 가 있으면 두 상자를 <c>editable-combo-{name}.png</c> 로 그린다.</summary>
    private static void Render(Window window, string name)
    {
        var dir = Environment.GetEnvironmentVariable("ORANDA_RENDER_DIR");
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }

        Directory.CreateDirectory(dir);
        using var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height));
        bmp.Render(window);
#pragma warning disable CS0618 // 렌더 확인용: 새 오버로드가 없는 헤드리스 비트맵
        bmp.Save(Path.Combine(dir, $"editable-combo-{name}.png"));
#pragma warning restore CS0618
    }
}
