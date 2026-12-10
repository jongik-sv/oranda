using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Oranda.App.Features.SchemaBrowser;
using Oranda.App.Tests.Shell.Headless;

namespace Oranda.App.Tests.Features.SchemaBrowser;

/// <summary>스키마 브라우저 이름 필터(Headless): 필터 칸에 친 글자가 트리에 걸린다.</summary>
public sealed class SchemaBrowserFilterHeadlessTests
{
    [Fact]
    public Task Typing_in_the_filter_box_filters_the_tree() => HeadlessHost.Run(async () =>
    {
        var h = new SchemaBrowserTests.Harness();
        h.Vm.DebounceMilliseconds = 0;
        await h.Vm.SetSessionAsync(h.Session);
        var view = new SchemaBrowserView { DataContext = h.Vm };
        var window = new Window { Width = 400, Height = 600, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var scott = h.Vm.Roots.Single(r => r.Title == "SCOTT");
        Assert.Contains(scott.Children, c => c.CategoryType == "VIEW");

        var box = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "FilterBox");
        box.Focus();
        window.KeyTextInput("DEPT");
        for (var i = 0; i < 20 && scott.Children.Any(c => c.CategoryType == "VIEW"); i++)
        {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.Equal("DEPT", h.Vm.FilterText);
        Assert.Equal(["TABLE"], scott.Children.Select(c => c.CategoryType));
        window.Close();
    });

    [Fact]
    public Task Scope_menu_follows_the_view_model_and_the_last_one_is_locked() => HeadlessHost.Run(async () =>
    {
        var h = new SchemaBrowserTests.Harness();
        h.Vm.DebounceMilliseconds = 0;
        h.Meta.Comments[("SCOTT", "DEPT")] = "부서";
        await h.Vm.SetSessionAsync(h.Session);
        var view = new SchemaBrowserView { DataContext = h.Vm };
        var window = new Window { Width = 400, Height = 600, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        // 찾을 곳은 확인란 줄 없이 필터 칸 오른쪽 ▾ 메뉴에서 고르고, 빈 칸의 안내 글이 지금 찾을 곳을 보인다.
        Assert.Empty(view.GetVisualDescendants().OfType<CheckBox>().Where(c => c.Name?.StartsWith("Scope", StringComparison.Ordinal) == true));
        var box = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "FilterBox");
        Assert.Same(view.ScopeButton, box.InnerRightContent);
        Assert.Equal("이름·테이블 명에서 찾기 (* 와일드카드)", box.PlaceholderText);

        h.Vm.FilterText = "부서"; // 기본 찾을 곳(이름 + 테이블 명)이면 테이블 명으로 찾힌다
        var scott = h.Vm.Roots.Single(r => r.Title == "SCOTT");
        for (var i = 0; i < 50 && scott.Children.Any(c => c.CategoryType != "TABLE"); i++)
        {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.Equal(["TABLE"], scott.Children.Select(c => c.CategoryType));
        h.Vm.FilterText = "";

        view.ScopeButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var flyout = view.ScopeFlyout!;
        Assert.True(flyout.IsOpen);
        MenuItem Item(string header) => flyout.Items.OfType<MenuItem>().Single(m => (string?)m.Header == header);
        Assert.Equal(["이름", "테이블 명", "컬럼명", "컬럼 comment"], flyout.Items.OfType<MenuItem>().Select(m => (string?)m.Header));
        Assert.True(Item("이름").IsChecked);
        Assert.True(Item("테이블 명").IsChecked);
        Assert.False(Item("컬럼명").IsChecked);
        Assert.False(Item("컬럼 comment").IsChecked);

        // 실제 포인터로 누른다: 메뉴가 스스로 체크를 뒤집는 것과 겹쳐 두 번 뒤집히지 않는지, 눌러도 메뉴가 닫히지 않는지 본다.
        void Press(MenuItem item)
        {
            var root = TopLevel.GetTopLevel(item)!;
            var at = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), root)!.Value;
            root.MouseDown(at, Avalonia.Input.MouseButton.Left);
            root.MouseUp(at, Avalonia.Input.MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }

        Press(Item("컬럼명"));
        Assert.True(h.Vm.SearchColumnNames);
        Assert.True(Item("컬럼명").IsChecked);
        Assert.True(flyout.IsOpen);
        Assert.Equal("이름·테이블 명·컬럼명에서 찾기 (* 와일드카드)", box.PlaceholderText);
        if (Environment.GetEnvironmentVariable("ORANDA_RENDER_DIR") is { Length: > 0 } dir) // 찾을 곳 메뉴 배치 확인용
        {
            Directory.CreateDirectory(dir);
            var root = TopLevel.GetTopLevel(Item("이름"))!;
            root.UpdateLayout();
            using var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)root.Bounds.Width, 260));
            bmp.Render(root);
#pragma warning disable CS0618 // 렌더 확인용: 새 오버로드가 없는 헤드리스 비트맵
            bmp.Save(Path.Combine(dir, "schema-filter-scope.png"));
#pragma warning restore CS0618
        }

        Press(Item("테이블 명"));
        Press(Item("컬럼명"));
        Assert.Equal(Oranda.App.Features.SchemaBrowser.SchemaSearchScope.Name, h.Vm.FilterScope);
        Assert.False(Item("이름").IsEnabled); // 켜진 마지막 하나는 끌 수 없다
        Assert.True(Item("이름").IsChecked);
        Assert.True(Item("테이블 명").IsEnabled);
        h.Vm.SearchNames = false;
        Assert.True(h.Vm.SearchNames);
        Assert.Equal("이름에서 찾기 (* 와일드카드)", box.PlaceholderText);
        flyout.Hide();
        window.Close();
    });

    [Fact]
    public void Placeholder_lists_the_chosen_places_in_english_too()
    {
        var english = new Dictionary<string, string> { ["이름"] = "Name", ["테이블 명"] = "Table name", ["컬럼명"] = "Column name", ["컬럼 comment"] = "Column comment" };
        var scope = Oranda.App.Features.SchemaBrowser.SchemaSearchScope.Name | Oranda.App.Features.SchemaBrowser.SchemaSearchScope.ColumnComment;
        Assert.Equal("이름·컬럼 comment에서 찾기 (* 와일드카드)", SchemaBrowserViewModel.FormatFilterPlaceholder(scope, null));
        Assert.Equal("Search Name, Column comment (* wildcard)", SchemaBrowserViewModel.FormatFilterPlaceholder(scope, english));
    }

    [Fact]
    public Task Typing_slowly_with_an_open_category_and_a_selected_object_filters_the_tree() => HeadlessHost.Run(async () =>
    {
        var h = new SchemaBrowserTests.Harness();
        h.Meta.Objects.AddRange(Enumerable.Range(0, 1200).Select(i => new Oranda.Core.Metadata.DbObjectRef("HR", $"TB_ORD_T{i:D4}", "TABLE")));
        h.Meta.Objects.Add(new Oranda.Core.Metadata.DbObjectRef("HR", "TB_ORD_MASTER_DTL", "TABLE"));
        h.Vm.DebounceMilliseconds = 300;
        await h.Vm.SetSessionAsync(h.Session);
        var view = new SchemaBrowserView { DataContext = h.Vm };
        var window = new Window { Width = 400, Height = 600, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var hr = h.Vm.Roots.Single(r => r.Title == "HR");
        hr.IsExpanded = true;
        await Pump(() => hr.Loaded);
        var tables = hr.Children.Single(c => c.CategoryType == "TABLE");
        tables.IsExpanded = true;
        await Pump(() => tables.Loaded);
        var picked = tables.Children.First(c => c.Title == "TB_ORD_T0003");
        picked.IsExpanded = true;
        h.Vm.SelectedNode = picked;
        await Pump(() => picked.Loaded);

        var box = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "FilterBox");
        box.Focus();
        foreach (var ch in "MASTER_D")
        {
            window.KeyTextInput(ch.ToString());
            await Task.Delay(120);
            Dispatcher.UIThread.RunJobs();
        }

        await Pump(() => hr.Children.SingleOrDefault(c => c.CategoryType == "TABLE")?.Children.Count == 1, 3000);
        Assert.Equal("MASTER_D", h.Vm.FilterText);
        var after = hr.Children.Single(c => c.CategoryType == "TABLE");
        Assert.Equal(["TB_ORD_MASTER_DTL"], after.Children.Select(c => c.Title));
        window.Close();
    });

    [Fact]
    public Task The_loading_bar_shows_while_a_schema_is_read_without_moving_the_tree() => HeadlessHost.Run(async () =>
    {
        var h = new SchemaBrowserTests.Harness();
        await h.Vm.SetSessionAsync(h.Session);
        var view = new SchemaBrowserView { DataContext = h.Vm };
        var window = new Window { Width = 400, Height = 600, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var bar = view.GetVisualDescendants().OfType<ProgressBar>().Single(p => p.Name == "LoadingBar");
        var tree = view.GetVisualDescendants().OfType<TreeView>().Single();
        var treeTop = tree.TranslatePoint(default, view)!.Value.Y;
        Assert.False(bar.IsVisible);

        var gate = new TaskCompletionSource();
        h.Meta.ObjectsGate = gate;
        var expand = h.Vm.ExpandAsync(h.Vm.Roots.Single(r => r.Title == "HR"));
        Dispatcher.UIThread.RunJobs();
        Assert.True(bar.IsVisible);
        Assert.True(bar.IsIndeterminate);
        Assert.Equal(treeTop, tree.TranslatePoint(default, view)!.Value.Y);

        h.Meta.ObjectsGate = null;
        gate.SetResult();
        await expand;
        Dispatcher.UIThread.RunJobs();
        Assert.False(bar.IsVisible);
        window.Close();
    });

    private static async Task Pump(Func<bool> done, int ms = 1000)
    {
        for (var waited = 0; waited < ms && !done(); waited += 20)
        {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }
    }
}
