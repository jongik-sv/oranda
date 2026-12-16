using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Features.Templates;
using Oranda.App.Shell.Appearance;
using Oranda.App.Shell.Docking;
using Oranda.App.Shell.Settings;
using Oranda.App.Styles;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Settings;

namespace Oranda.App.Tests.Features.MyBatisWorkspace.Flow;

/// <summary>
/// 글자 크기는 묶음으로 움직인다: 제목 묶음(메뉴·탭·도구 창 제목·경로·칩)은 한 비율로, 편집기 본문은 편집기 크기로, 표는 머리글까지 표 크기로.
/// 하나라도 빠지면 작은 글자가 제목보다 커지거나 머리글이 줄보다 커진다.
/// </summary>
[Collection("EditorAppearance")]
public class FontGroupTests
{
    private const string Mapper = """
        <?xml version="1.0" encoding="UTF-8"?>
        <mapper namespace="EmpMapper">
          <select id="selectEmp">
            SELECT EMPNO FROM EMP
          </select>
          <update id="updateEmp">
            UPDATE EMP SET SAL = 1
          </update>
        </mapper>
        """;

    private static void Settle(Window window)
    {
        for (var i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    // 편집기와 결과 그리드·표는 제 크기를 따로 가진다.
    private static bool IsBody(Visual text) =>
        text.GetVisualAncestors().Any(a => a is TextEditor or ResultGridControl || a is ListBox list && (list.Classes.Contains("table") || list.Classes.Contains("grid-c"))
            || a is Border border && (border.Classes.Contains("grid-header") || border.Classes.Contains("grid-c-header")));

    private static List<(TextBlock Text, double Size)> Titles(Window window) =>
        [.. window.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text ?? t.Inlines?.Text) && !IsBody(t))
            .Select(t => (t, t.FontSize))];

    [Theory]
    [InlineData(1.0, 24.0)] // 크기를 정하면 12 → 24: 모두 두 배
    [InlineData(2.0, null)] // 배율 200 %: 같은 모습
    public Task Every_title_in_the_window_grows_by_the_same_ratio(double scale, double? panel) => HeadlessHost.Run(async () =>
    {
        using var rig = MyBatisFlowRig.Create();
        var window = rig.Harness.Window;
        var settings = rig.Harness.Get<SettingsService>();
        var original = settings.Current;
        try
        {
            window.Width = 1500;
            window.Height = 900;

            // 시작 화면(문서 없음) → 매퍼 문서. 둘 다 창 전체를 본다.
            await CheckAsync();
            var (ws, _) = await rig.OpenAsync(rig.Write("EmpMapper.xml", Mapper));
            rig.Harness.Get<DockWorkspace>().OpenDocument("oranda.panel.sqlEditor", ws, "EmpMapper");
            Settle(window);
            await HeadlessHost.WaitUntil(() => Titles(window).Any(t => t.Text.Text == "SEL")); // 안쪽 SQL 탭의 문장 표시
            Settle(window);
            var editors = window.GetVisualDescendants().OfType<TextEditor>().Where(e => e.IsEffectivelyVisible).ToList();
            Assert.True(editors.Count >= 2); // 원문 + 펼친 SQL
            await CheckAsync();
            Assert.All(editors, e => Assert.Equal(settings.Current.Editor.FontSize, e.FontSize));

            // 원문 칸과 펼친 SQL 칸의 머리 줄은 커져도 같은 높이이고, 경로 글자가 잘리지 않는다.
            var bars = window.GetVisualDescendants().OfType<Border>().Where(b => b.IsEffectivelyVisible && b.Classes.Contains("panel-toolbar") && b.Bounds.Height == ThemeService.PaneHeaderHeight * 2).ToList();
            Assert.Equal(2, bars.Count);
        }
        finally
        {
            await settings.UpdateAsync(_ => original);
            Dispatcher.UIThread.RunJobs();
        }

        async Task CheckAsync()
        {
            await settings.UpdateAsync(s => s with { Ui = s.Ui with { UiScale = 1, PanelFontSize = null } });
            Settle(window);
            var before = Titles(window);
            Assert.Contains(before, t => t.Text.FindAncestorOfType<Dock.Avalonia.Controls.ToolChromeControl>() is not null);

            await settings.UpdateAsync(s => s with { Ui = s.Ui with { UiScale = scale, PanelFontSize = panel } });
            Settle(window);
            var left = before.Where(t => t.Text.IsEffectivelyVisible && Math.Abs(t.Text.FontSize - t.Size * 2) > 0.01)
                .Select(t => $"「{t.Text.Text ?? t.Text.Inlines?.Text}」 {t.Size} → {t.Text.FontSize}").ToList();
            Assert.True(left.Count == 0, "글자가 함께 커지지 않았다: " + string.Join(", ", left));
        }
    });

    // 12 는 글자 크기의 프레임워크 기본값이다: 거기서 처음 바뀔 때 AvaloniaEdit 의 안쪽 글자 면이 바뀐 줄 모르고 옛 크기로 남았다.
    [Theory]
    [InlineData(12.0, 14.0)]
    [InlineData(13.0, 14.0)]
    [InlineData(14.0, 12.0)]
    public Task Editor_text_is_drawn_again_when_the_size_changes(double from, double to) => HeadlessHost.Run(() =>
    {
        var resources = Application.Current!.Resources;
        var original = resources[ThemeService.EditorFontSizeKey];
        var windows = new List<Window>();
        try
        {
            (TextView[] Views, Window[] Shown) Open()
            {
                const string sql = "SELECT EMPNO\nFROM EMP\n";
                var code = new SqlCodeView { Text = sql };
                var main = new SqlEditorView { DataContext = new SqlEditorViewModel(Guid.NewGuid(), sql) };
                var host = new Window { Width = 600, Height = 500, Content = new StackPanel { Children = { new Border { Height = 200, Child = main }, new Border { Height = 200, Child = code } } } };
                var snippet = new SnippetEditWindow();
                Window[] shown = [host, snippet];
                foreach (var window in shown)
                {
                    windows.Add(window);
                    window.Show();
                    Settle(window);
                }

                var body = snippet.GetVisualDescendants().OfType<TextEditor>().Single();
                return ([main.TextEditorControl.TextArea.TextView, code.TextEditorControl.TextArea.TextView, body.TextArea.TextView], shown);
            }

            resources[ThemeService.EditorFontSizeKey] = from;
            var changed = Open();
            resources[ThemeService.EditorFontSizeKey] = to;
            foreach (var window in changed.Shown)
            {
                Settle(window);
            }

            var fresh = Open(); // 새 크기에서 처음 연 편집기와 같은 모습이어야 한다
            for (var i = 0; i < fresh.Views.Length; i++)
            {
                Assert.Equal(fresh.Views[i].DefaultLineHeight, changed.Views[i].DefaultLineHeight, 3);
                Assert.Equal(fresh.Views[i].VisualLines.Select(l => Math.Round(l.Height, 3)), changed.Views[i].VisualLines.Select(l => Math.Round(l.Height, 3)));
            }
        }
        finally
        {
            windows.ForEach(w => w.Close());
            resources[ThemeService.EditorFontSizeKey] = original;
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public Task A_table_header_follows_the_rows_not_the_titles() => HeadlessHost.Run(async () =>
    {
        using var h = new ShellHarness();
        var settings = h.Get<SettingsService>();
        var original = settings.Current;
        var header = new TextBlock { Text = "열" };
        var title = new TextBlock { Text = "제목" };
        var row = new TextBlock { Text = "값" };
        var window = new Window
        {
            Width = 300,
            Height = 200,
            Content = new StackPanel
            {
                Children =
                {
                    new Border { Classes = { "grid-header", "title" }, Child = title },
                    new Border { Classes = { "grid-header" }, Child = header },
                    new ListBox { Classes = { "table" }, ItemsSource = new[] { new ListBoxItem { Content = row } } },
                },
            },
        };
        try
        {
            window.Show();
            Settle(window);
            Assert.Equal((12.0, 13.0), (header.FontSize, row.FontSize));

            await settings.UpdateAsync(s => s with { Ui = s.Ui with { PanelFontSize = 24 } });
            Settle(window);
            Assert.Equal((12.0, 13.0, 24.0), (header.FontSize, row.FontSize, title.FontSize));

            await settings.UpdateAsync(s => s with { Grid = s.Grid with { FontSize = 26 } });
            Settle(window);
            Assert.Equal((24.0, 26.0), (header.FontSize, row.FontSize));
        }
        finally
        {
            window.Close();
            await settings.UpdateAsync(_ => original);
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void Title_ratio_uses_the_size_when_it_is_set_and_the_scale_when_it_is_not()
    {
        var ui = new AppSettings().Ui;
        Assert.Equal(1.0, ThemeService.TitleRatio(new AppSettings()));
        Assert.Equal(1.5, ThemeService.TitleRatio(new AppSettings { Ui = ui with { UiScale = 1.5 } }));
        Assert.Equal(2.0, ThemeService.TitleRatio(new AppSettings { Ui = ui with { UiScale = 1.5, PanelFontSize = 24 } }));
    }

    [Fact]
    public Task App_resources_have_every_step_so_nothing_is_unsized_before_the_settings_are_read() => HeadlessHost.Run(() =>
    {
        foreach (var size in UiFont.Steps)
        {
            Assert.True(Application.Current!.Resources.ContainsKey(UiFont.Key(size)), UiFont.Key(size));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => UiFont.Key(13.7));
    });
}
