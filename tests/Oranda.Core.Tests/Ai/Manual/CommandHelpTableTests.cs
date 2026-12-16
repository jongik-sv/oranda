using Oranda.Core.Ai.Manual;

namespace Oranda.Core.Tests.Ai.Manual;

/// <summary>명령 설명표(<c>site/command-help/*.json</c>): 견본 줄을 읽고, 빈 칸·겹친 id 는 예외로 알린다.</summary>
public sealed class CommandHelpTableTests
{
    [Fact]
    public void Sample_lines_of_view_area_are_read()
    {
        var all = CommandHelpTable.All;
        var viewLines = all.Where(h => h.Id.StartsWith("oranda.view.", StringComparison.Ordinal)).ToList();
        Assert.True(viewLines.Count >= 3);
        foreach (var line in viewLines)
        {
            Assert.False(string.IsNullOrWhiteSpace(line.What));
            Assert.False(string.IsNullOrWhiteSpace(line.When));
            Assert.False(string.IsNullOrWhiteSpace(line.Page));
            Assert.False(string.IsNullOrWhiteSpace(line.Section));
        }

        var dark = CommandHelpTable.Find("oranda.view.themeDark");
        Assert.NotNull(dark);
        Assert.Equal("settings/options", dark.Page);
        Assert.NotEmpty(dark.Words);
        Assert.Null(CommandHelpTable.Find("oranda.nope.x"));
    }

    [Fact]
    public void Sample_lines_point_at_real_sections()
    {
        foreach (var line in CommandHelpTable.All)
        {
            Assert.NotNull(ManualLibrary.FindSection(line.Page, line.Section));
        }
    }

    private const string Good = """[{"id":"oranda.view.a","page":"p","section":"s","what":"w","when":"t","words":["x"]}]""";

    [Fact]
    public void Parse_reads_fields()
    {
        var line = Assert.Single(CommandHelpTable.Parse("view", Good));
        Assert.Equal(new CommandHelp("oranda.view.a", "p", "s", "w", "t", ["x"]).Id, line.Id);
        Assert.Equal(["x"], line.Words);
    }

    [Theory]
    [InlineData("""[{"id":"oranda.view.a","page":"p","section":"s","what":"","when":"t","words":[]}]""")]
    [InlineData("""[{"id":"oranda.view.a","page":"p","section":"s","what":"w","when":"  ","words":[]}]""")]
    [InlineData("""[{"id":"oranda.view.a","page":"p","section":"s","words":[]}]""")]
    [InlineData("""[{"id":"oranda.edit.a","page":"p","section":"s","what":"w","when":"t","words":[]}]""")]
    [InlineData("""{"not":"an array"}""")]
    public void Parse_rejects_bad_lines(string json)
    {
        Assert.Throws<InvalidOperationException>(() => CommandHelpTable.Parse("view", json));
    }

    [Theory]
    [InlineData("[null]")]
    [InlineData("""[{"id":"oranda.view.a","page":"p","section":"s","what":"w","when":"t","words":["x"]},null]""")]
    public void A_null_element_is_reported_with_the_file_name_not_as_a_null_reference(string json)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => CommandHelpTable.Parse("view", json));
        Assert.Contains("view.json", ex.Message, StringComparison.Ordinal);
    }

    private const string GoodEdit = """[{"id":"oranda.edit.b","page":"p","section":"s","what":"w","when":"t","words":[]}]""";

    [Fact]
    public void Files_of_two_areas_load_into_one_list_in_file_order()
    {
        var all = CommandHelpTable.Load([("view", Good), ("edit", GoodEdit)]);

        Assert.Equal(["oranda.view.a", "oranda.edit.b"], all.Select(h => h.Id));
    }

    [Fact]
    public void A_line_in_the_file_of_another_area_is_reported_with_that_file_name()
    {
        // id 의 둘째 마디가 파일의 영역이어야 하므로 서로 다른 영역의 두 파일은 id 가 겹칠 수 없다: 겹침은 같은 영역 파일 둘에서만 생긴다.
        var ex = Assert.Throws<InvalidOperationException>(() => CommandHelpTable.Load([("edit", Good)]));
        Assert.Contains("edit.json", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_ids_in_two_files_of_one_area_are_reported()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => CommandHelpTable.Load([("view", Good), ("view", Good)]));
        Assert.Contains("oranda.view.a", ex.Message, StringComparison.Ordinal);
    }
}
