using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.Core.Tests.Ai.Wiki.Register;

public class TeamWikiConfigTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "oranda-teamcfg-" + Guid.NewGuid().ToString("N"));

    public TeamWikiConfigTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Directory.Delete(_dir, true);
        GC.SuppressFinalize(this);
    }

    private void Config(string json) => File.WriteAllText(Path.Combine(_dir, "oranda-wiki.json"), json);

    [Fact]
    public void Full_file_is_read()
    {
        Config("""
        { "version": 1, "kind": "graphify", "contrib": { "folder": "queries/docs/contrib/{author}" },
          "register": { "command": ["nl2sql/bin/py", "queries/scripts/register.py"] }, "afterMerge": "머지 뒤 재빌드" }
        """);
        var c = TeamWikiConfig.Load(_dir);
        Assert.True(c.FromFile);
        Assert.Equal("graphify", c.Kind);
        Assert.Equal("queries/docs/contrib/{author}", c.ContribFolder);
        Assert.Equal(["nl2sql/bin/py", "queries/scripts/register.py"], c.RegisterCommand);
        Assert.Equal("머지 뒤 재빌드", c.AfterMerge);
        Assert.Equal("queries/docs/contrib/홍-길동", c.ContribFolderFor("홍 길동"));
    }

    [Fact]
    public void No_file_gives_defaults_karpathy()
    {
        var c = TeamWikiConfig.Load(_dir);
        Assert.False(c.FromFile);
        Assert.Equal("karpathy", c.Kind);
        Assert.Equal("contrib/{author}", c.ContribFolder);
        Assert.Null(c.RegisterCommand);
        Assert.Null(c.AfterMerge);
        Assert.Equal("contrib/kim", c.ContribFolderFor("kim"));
    }

    [Fact]
    public void Broken_file_counts_as_missing()
    {
        Config("{ not json");
        var c = TeamWikiConfig.Load(_dir);
        Assert.False(c.FromFile);
        Assert.Equal("karpathy", c.Kind);
    }

    [Fact]
    public void Graphify_out_within_depth_three_detected()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "a", "b", "graphify-out"));
        Assert.Equal("graphify", TeamWikiConfig.Load(_dir).Kind);
    }

    [Fact]
    public void Graphify_out_too_deep_not_detected()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "a", "b", "c", "graphify-out"));
        Assert.Equal("karpathy", TeamWikiConfig.Load(_dir).Kind);
    }

    [Fact]
    public void File_without_kind_still_detects()
    {
        Config("""{ "version": 1 }""");
        Directory.CreateDirectory(Path.Combine(_dir, "graphify-out"));
        var c = TeamWikiConfig.Load(_dir);
        Assert.True(c.FromFile);
        Assert.Equal("graphify", c.Kind);
    }

    [Theory]
    [InlineData("../x/{author}")]
    [InlineData("a/../b")]
    [InlineData("/abs/{author}")]
    [InlineData("C:/abs")]
    [InlineData("")]
    public void Unsafe_contrib_folder_falls_back(string folder)
    {
        Config("{ \"contrib\": { \"folder\": \"" + folder + "\" } }");
        Assert.Equal("contrib/{author}", TeamWikiConfig.Load(_dir).ContribFolder);
    }
}
