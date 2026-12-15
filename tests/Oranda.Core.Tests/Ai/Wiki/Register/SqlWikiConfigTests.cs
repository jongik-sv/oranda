using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.Core.Tests.Ai.Wiki.Register;

/// <summary><c>oranda-wiki.json</c>.</summary>
public class SqlWikiConfigTests
{
    [Fact]
    public void Round_trip_and_kind_karpathy()
    {
        var c = new SqlWikiConfig(1, "karpathy", "원자재", ["m26", "common"], "oracle", "/example/wiki/main", 300);
        var json = SqlWikiConfig.Write(c);
        Assert.Contains("\"kind\": \"karpathy\"", json);
        Assert.Contains("\"mainWikiFolder\"", json);
        Assert.Contains("\n", json);
        var back = SqlWikiConfig.Read(json);
        Assert.NotNull(back);
        Assert.Equal(c.Version, back.Version);
        Assert.Equal(c.Kind, back.Kind);
        Assert.Equal(c.Area, back.Area);
        Assert.True(c.Modules.SequenceEqual(back.Modules));
        Assert.Equal(c.Db, back.Db);
        Assert.Equal(c.MainWikiFolder, back.MainWikiFolder);
        Assert.Equal(300, back.TimeoutSeconds);

        var noMain = SqlWikiConfig.Read(SqlWikiConfig.Write(c with { MainWikiFolder = null }));
        Assert.Null(noMain!.MainWikiFolder);
    }

    [Fact]
    public void Timeout_missing_or_out_of_range_falls_back_to_default()
    {
        var json = "{\"version\":1,\"kind\":\"karpathy\",\"area\":\"a\",\"modules\":[],\"db\":\"oracle\"}";
        Assert.Equal(AiWikiSettings.DefaultTimeoutSeconds, SqlWikiConfig.Read(json)!.TimeoutSeconds);
        var bad = json.Replace("}", ",\"timeoutSeconds\":99999999}");
        Assert.Equal(AiWikiSettings.DefaultTimeoutSeconds, SqlWikiConfig.Read(bad)!.TimeoutSeconds);
    }

    [Fact]
    public void Read_bad_json_returns_null()
    {
        Assert.Null(SqlWikiConfig.Read("{ not json"));
        Assert.Null(SqlWikiConfig.Read(""));
        Assert.Null(SqlWikiConfig.Read("[1,2]"));
        Assert.Null(SqlWikiConfig.Read("{\"version\":\"x\"}"));
    }

    [Fact]
    public void Read_drops_module_names_that_are_not_plain_folder_names_and_keeps_order()
    {
        var json = "{\"version\":1,\"kind\":\"karpathy\",\"area\":\"a\",\"modules\":[\"m26\",\"../x\",\"주문\",\"a b\",\"..\",\"order_01\",\"\",\"x/y\",\"m_2-b\"],\"db\":\"oracle\"}";
        Assert.Equal(["m26", "주문", "order_01", "m_2-b"], SqlWikiConfig.Read(json)!.Modules);
    }

    [Theory]
    [InlineData("m26", true)]
    [InlineData("m_2-b", true)]
    [InlineData("../x", false)]
    [InlineData("a b", false)]
    [InlineData("", false)]
    [InlineData("x/y", false)]
    [InlineData("주문", true)]
    [InlineData("order_01", true)]
    [InlineData("반품-m26", true)]
    [InlineData("..", false)]
    [InlineData(".", false)]
    [InlineData("a.b", false)]
    [InlineData("x\\y", false)]
    [InlineData("a\tb", false)]
    [InlineData("1234567890123456789012345678901234567890", true)]
    [InlineData("12345678901234567890123456789012345678901", false)]
    public void Module_name_rule(string name, bool ok) => Assert.Equal(ok, SqlWikiLayout.IsModuleName(name));
}
