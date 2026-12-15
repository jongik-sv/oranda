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

    [Fact]
    public void Duplicate_ids_across_files_are_reported()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => CommandHelpTable.Load([("view", Good + ""), ("view", Good)]));
        Assert.Contains("oranda.view.a", ex.Message);
    }
}
