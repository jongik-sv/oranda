using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Oranda.App.Features.HistoryScripts;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.HistoryScripts;

// 소유: 스크립트 창 트리 끝줄 가림 버그. 긴 파일 이름으로 가로 스크롤바가 생기면 Fluent 자동 숨김 스크롤바가
// 내용 위에 겹쳐 그려져, 세로로 끝까지 내려도 마지막 줄이 가로 바 아래에 가려졌다(Headless).
public sealed class ScriptsTreeScrollTests : IDisposable
{
    private readonly TempDirectory _dir = new("oranda-sstree-");

    public void Dispose()
    {
        try
        {
            _dir.Dispose();
        }
        catch (IOException)
        {
            // 임시 폴더 정리 실패는 무시한다.
        }
    }

    [Fact]
    public async Task Last_row_is_not_hidden_under_the_horizontal_scrollbar_when_scrolled_to_the_end()
    {
        Directory.CreateDirectory(_dir);
        for (var i = 0; i < 40; i++)
        {
            File.WriteAllText(Path.Combine(_dir, $"f{i:00}_전수검사 작업지시 생성(모코일 작업지시 없을때) 아주 긴 이름.sql"), "x", new UTF8Encoding(false));
        }

        var vm = new ScriptsViewModel(new ScriptFolderList()) { SearchDebounceMilliseconds = 0 };
        Assert.True(vm.AddFolder(_dir));
        vm.Roots[0].IsExpanded = true;

        await HeadlessHost.Run(() =>
        {
            var view = new ScriptsView { DataContext = vm };
            var window = new Window { Content = view, Width = 380, Height = 400 };
            window.Show();
            try
            {
                HeadlessHost.Pump(4);
                window.UpdateLayout();
                var tree = view.FindControl<TreeView>("Tree")!;
                var sv = tree.GetVisualDescendants().OfType<ScrollViewer>().First();
                Assert.False(sv.AllowAutoHide);

                sv.Offset = new Vector(0, sv.Extent.Height);
                HeadlessHost.Pump(4);
                window.UpdateLayout();

                var hbar = sv.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Orientation == Orientation.Horizontal);
                Assert.True(hbar.IsVisible); // 긴 이름 때문에 가로 바가 있어야 이 상황이 재현된다.
                var barTop = hbar.TranslatePoint(new Point(0, 0), sv)!.Value.Y;

                var last = tree.GetVisualDescendants().OfType<TreeViewItem>().Last(i => i.IsVisible);
                Assert.Equal("f39", ((ScriptNode)last.DataContext!).Name[..3]);
                var bottom = last.TranslatePoint(new Point(0, last.Bounds.Height), sv)!.Value.Y;
                Assert.True(bottom <= barTop + 0.5, $"마지막 줄 아래 {bottom} 이 가로 스크롤바 위 {barTop} 아래로 가려졌다");
            }
            finally
            {
                window.Close();
            }
        });
    }
}
