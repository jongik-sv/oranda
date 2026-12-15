using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.Language.Tests.Ai.Wiki.Register;

public class SqlWikiPromptsTests
{
    static readonly string[] Modules = ["m26"];

    static SqlFillInput Input(string? main) => new("SELECT * FROM TB_RTN_HDR", ["TB_RTN_HDR"], Modules, "oracle", main, null);

    [Fact]
    public void Ingest_first_line_is_skill_call()
    {
        var text = SqlWikiPrompts.Ingest(["queries/m26/a.md", "queries/m26/b.md"]);
        Assert.Equal("/sql-ingest \"queries/m26/a.md\" \"queries/m26/b.md\"", text.Split('\n')[0].TrimEnd());
    }

    [Fact]
    public void Ingest_quotes_paths_so_spaces_do_not_split()
    {
        var text = SqlWikiPrompts.Ingest(["queries/m26/공장 반품.md"]);
        Assert.Equal("/sql-ingest \"queries/m26/공장 반품.md\"", text.Split('\n')[0].TrimEnd());
    }

    [Fact]
    public void Fill_mentions_main_wiki_and_fence()
    {
        var text = SqlWikiPrompts.Fill(Input("/w/team"));
        Assert.Contains("/w/team", text);
        Assert.Contains("```json oranda-fill", text);
    }

    [Fact]
    public void Fill_without_main_wiki_uses_own_pages_only()
    {
        var text = SqlWikiPrompts.Fill(Input(null));
        Assert.DoesNotContain("/w/", text);
        Assert.Contains("concepts/", text);
    }

    [Fact]
    public void Read_parses_fenced_json()
    {
        var r = SqlFillAnswer.Read("설명\n```json oranda-fill\n{\"question\":\"반품 목록\",\"description\":\"설명\",\"module\":\"m26\",\"concepts\":[\"반품\"],\"newConcepts\":[\"RMA\"]}\n```\n", Modules);
        Assert.NotNull(r);
        Assert.Equal("반품 목록", r!.Question);
        Assert.Equal("설명", r.Description);
        Assert.Equal("m26", r.Module);
        Assert.Equal(["반품"], r.Concepts);
        Assert.Equal(["RMA"], r.NewConcepts);
    }

    [Fact]
    public void Read_drops_unknown_module()
    {
        var r = SqlFillAnswer.Read("```json oranda-fill\n{\"question\":\"q\",\"module\":\"x99\",\"concepts\":[\"a\"]}\n```", Modules);
        Assert.NotNull(r);
        Assert.Null(r!.Module);
        Assert.Equal("q", r.Question);
        Assert.Equal(["a"], r.Concepts);
        Assert.Empty(r.NewConcepts);
    }

    [Fact]
    public void Read_rejects_garbage()
    {
        Assert.Null(SqlFillAnswer.Read("그냥 글", Modules));
        Assert.Null(SqlFillAnswer.Read("```json oranda-fill\n{not json\n```", Modules));
        Assert.Null(SqlFillAnswer.Read(null, Modules));
    }

    [Fact]
    public void Read_trims_long_question()
    {
        var r = SqlFillAnswer.Read($"```json oranda-fill\n{{\"question\":\"{new string('가', 300)}\"}}\n```", Modules);
        Assert.Equal(200, r!.Question!.Length);
    }

    [Fact]
    public void Read_uses_last_block_and_nulls_empty_strings()
    {
        var r = SqlFillAnswer.Read("```json oranda-fill\n{\"question\":\"first\"}\n```\n```json oranda-fill\n{\"question\":\"  \",\"description\":\" d \"}\n```", Modules);
        Assert.Null(r!.Question);
        Assert.Equal("d", r.Description);
    }
}
