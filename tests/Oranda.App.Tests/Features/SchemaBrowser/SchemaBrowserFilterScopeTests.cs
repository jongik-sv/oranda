using Oranda.App.Features.SchemaBrowser;
using Oranda.Core.Metadata;
using static Oranda.App.Tests.Features.SchemaBrowser.SchemaBrowserTests;

namespace Oranda.App.Tests.Features.SchemaBrowser;

/// <summary>필터 「찾을 곳」: 이름 · 테이블 명(주석) · 컬럼명 · 컬럼 comment 중 하나라도 맞으면 보인다.</summary>
public class SchemaBrowserFilterScopeTests
{
    private static async Task<Harness> ConnectAsync()
    {
        var h = new Harness();
        h.Meta.Comments[("SCOTT", "EMP")] = "사원 마스터";
        h.Meta.Comments[("SCOTT", "V_EMP")] = "사원 보기";
        h.Meta.ColumnTextRows.Add(("SCOTT", new ColumnText("DEPT", "DEPTNO", "부서번호")));
        h.Meta.ColumnTextRows.Add(("SCOTT", new ColumnText("DEPT", "LOC", "Location")));
        h.Meta.ColumnTextRows.Add(("SCOTT", new ColumnText("EMP", "ENAME", "사원명")));
        await h.Vm.SetSessionAsync(h.Session);
        return h;
    }

    private static async Task<List<string>> ShownAsync(Harness h)
    {
        var scott = h.Vm.Roots.Single(r => r.Title == "SCOTT");
        var names = new List<string>();
        foreach (var cat in scott.Children.Where(c => c.Kind == SchemaNodeKind.Category).ToList())
        {
            await h.Vm.ExpandAsync(cat);
            names.AddRange(cat.Children.Where(c => c.Ref is not null).Select(c => c.Ref!.Name));
        }

        return [.. names.Order(StringComparer.Ordinal)];
    }

    private static async Task FilterAsync(Harness h, string text)
    {
        h.Vm.FilterText = text;
        await h.Vm.ApplyFilterAsync();
    }

    [Fact]
    public void Default_scope_is_names_and_table_names()
    {
        var h = new Harness();
        Assert.True(h.Vm.SearchNames);
        Assert.True(h.Vm.SearchTableComments);
        Assert.False(h.Vm.SearchColumnNames);
        Assert.False(h.Vm.SearchColumnComments);
    }

    [Fact]
    public async Task Table_name_finds_the_table_by_its_comment()
    {
        var h = await ConnectAsync();
        await FilterAsync(h, "사원");

        Assert.Equal(["EMP", "V_EMP"], await ShownAsync(h));
        Assert.Null(h.Meta.LastQuery!.NamePattern); // 주석은 서버 이름 조건으로 거를 수 없다: 목록은 유형만으로 받는다
    }

    [Fact]
    public async Task Comment_match_ignores_case_and_keeps_wildcards()
    {
        var h = await ConnectAsync();
        h.Meta.Comments[("SCOTT", "DEPT")] = "Department list";
        await FilterAsync(h, "depart*");

        Assert.Equal(["DEPT"], await ShownAsync(h)); // 와일드카드가 있으면 앞에서부터 맞춘다

        await FilterAsync(h, "list");
        Assert.Equal(["DEPT"], await ShownAsync(h));
    }

    [Fact]
    public async Task Names_and_comments_are_combined()
    {
        var h = await ConnectAsync();
        h.Meta.Comments[("SCOTT", "DEPT")] = "EMP 소속 부서";
        await FilterAsync(h, "emp");

        Assert.Equal(["DEPT", "EMP", "V_EMP"], await ShownAsync(h));
    }

    [Fact]
    public async Task Names_only_keeps_the_name_pattern_in_the_server_query()
    {
        var h = await ConnectAsync();
        h.Vm.SearchTableComments = false;
        await FilterAsync(h, "사원");

        Assert.Equal("%사원%", h.Meta.LastQuery!.NamePattern);
        Assert.Empty(await ShownAsync(h));
    }

    [Fact]
    public async Task Turning_names_off_hides_name_matches_and_objects_without_comments()
    {
        var h = await ConnectAsync();
        h.Vm.SearchNames = false;
        await FilterAsync(h, "emp");

        Assert.Empty(await ShownAsync(h)); // EMP·V_EMP 는 이름만 맞고, PROC1 은 표·뷰가 아니다
    }

    [Fact]
    public async Task Column_names_find_the_table_only_when_checked()
    {
        var h = await ConnectAsync();
        await FilterAsync(h, "deptno");
        Assert.Empty(await ShownAsync(h));
        Assert.Equal(0, h.Meta.ColumnTextCalls); // 꺼져 있으면 컬럼을 읽지 않는다

        h.Vm.SearchColumnNames = true;
        await h.Vm.ApplyFilterAsync();
        Assert.Equal(["DEPT"], await ShownAsync(h));
    }

    [Fact]
    public async Task Column_comments_find_the_table_only_when_checked()
    {
        var h = await ConnectAsync();
        await FilterAsync(h, "부서번호");
        Assert.Empty(await ShownAsync(h));

        h.Vm.SearchColumnComments = true;
        await h.Vm.ApplyFilterAsync();
        Assert.Equal(["DEPT"], await ShownAsync(h));

        await FilterAsync(h, "location");
        Assert.Equal(["DEPT"], await ShownAsync(h)); // 대소문자 무시
    }

    [Fact]
    public async Task Column_texts_are_read_once_while_typing_and_again_on_refresh()
    {
        var h = await ConnectAsync();
        h.Vm.SearchColumnNames = true;
        Assert.Equal(0, h.Meta.ColumnTextCalls); // 필터 글이 없으면 읽지 않는다

        await FilterAsync(h, "dept");
        await FilterAsync(h, "deptn");
        Assert.Equal(1, h.Meta.ColumnTextCalls);

        h.Meta.ColumnTextRows.Add(("SCOTT", new ColumnText("EMP", "DEPTNO", null)));
        await h.Vm.LoadAsync();
        await h.Vm.ExpandAsync(h.Vm.Roots.Single(r => r.Title == "SCOTT"));
        Assert.Equal(2, h.Meta.ColumnTextCalls);
        Assert.Equal(["DEPT", "EMP"], await ShownAsync(h));
    }

    [Fact]
    public async Task Tree_still_shows_name_matches_when_columns_cannot_be_read()
    {
        var h = await ConnectAsync();
        h.Meta.FailColumnTexts = true;
        h.Vm.SearchColumnNames = true;
        await FilterAsync(h, "emp");

        Assert.Equal(["EMP", "V_EMP"], await ShownAsync(h));
    }

    [Fact]
    public async Task Table_comments_are_read_for_the_search_even_when_not_shown()
    {
        var h = await ConnectAsync();
        h.Vm.ShowTableComments = false;
        await FilterAsync(h, "마스터");

        Assert.Equal(["EMP"], await ShownAsync(h));
    }

    [Fact]
    public async Task Java_objects_are_still_filtered_by_name_on_the_server()
    {
        var h = await ConnectAsync();
        await FilterAsync(h, "util");

        Assert.Equal("%UTIL%", h.Meta.LastJavaQuery!.NamePattern);
    }

    [Fact]
    public async Task Scope_is_saved_and_read_back_from_settings()
    {
        var h = new Harness();
        h.Vm.SearchColumnNames = true;
        h.Vm.SearchTableComments = false;
        for (var i = 0; i < 200 && h.Settings.Current.SchemaBrowser.FilterScope != "name|columnName"; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal("name|columnName", h.Settings.Current.SchemaBrowser.FilterScope);
        var again = new SchemaBrowserViewModel(new Services(h));
        Assert.True(again.SearchNames);
        Assert.False(again.SearchTableComments);
        Assert.True(again.SearchColumnNames);
        Assert.False(again.SearchColumnComments);
    }

    [Theory]
    [InlineData(null, SchemaSearchScope.Name | SchemaSearchScope.TableComment)]
    [InlineData("", SchemaSearchScope.Name)] // 모두 끈 것은 이름만으로 본다(필터를 쳐도 트리가 비지 않게)
    [InlineData("columnComment|tableComment", SchemaSearchScope.TableComment | SchemaSearchScope.ColumnComment)]
    [InlineData("name|unknown", SchemaSearchScope.Name)]
    public void Scope_text_round_trips(string? text, SchemaSearchScope expected)
    {
        Assert.Equal(expected, SchemaSearchScopes.Parse(text));
        Assert.Equal(expected, SchemaSearchScopes.Parse(SchemaSearchScopes.Format(expected)));
    }
}
