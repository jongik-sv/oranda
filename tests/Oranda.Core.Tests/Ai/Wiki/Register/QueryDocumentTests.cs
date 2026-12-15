using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.Core.Tests.Ai.Wiki.Register;

/// <summary>등록 파일(앞머리 + 본문) 읽기·쓰기.</summary>
public class QueryDocumentTests
{
    private static QueryDocument Sample() => new(
        "지난달 공장별 반품 건수", "반품 확정(STS='C')만 센다. 취소 건 제외.", "m26",
        ["TB_RTN_HDR", "TB_PLANT"], [new QueryBind("FROM_DT", "DATE"), new QueryBind("TO_DT", "DATE")],
        [], "홍길동", new DateOnly(2026, 12, 15), "editor", "oracle", QueryStatus.Personal,
        "SELECT *\n  FROM TB_RTN_HDR\n WHERE RTN_DT BETWEEN :FROM_DT AND :TO_DT");

    [Fact]
    public void Write_matches_spec_example()
    {
        var expected = string.Join("\n",
            "---",
            "question: 지난달 공장별 반품 건수",
            "module: m26",
            "tables: [TB_RTN_HDR, TB_PLANT]",
            "binds:",
            "  - { name: FROM_DT, type: DATE }",
            "  - { name: TO_DT, type: DATE }",
            "author: 홍길동",
            "created: 2026-12-15",
            "source: editor",
            "db: oracle",
            "status: personal",
            "---",
            "",
            "# 지난달 공장별 반품 건수",
            "",
            "반품 확정(STS='C')만 센다. 취소 건 제외.",
            "",
            "```sql",
            "SELECT *",
            "  FROM TB_RTN_HDR",
            " WHERE RTN_DT BETWEEN :FROM_DT AND :TO_DT",
            "```",
            "");
        Assert.Equal(expected, QueryDocumentFormat.Write(Sample()));
    }

    [Fact]
    public void Write_quotes_yaml_specials()
    {
        var text = QueryDocumentFormat.Write(Sample() with { Question = "a: b #c" });
        Assert.Contains("question: \"a: b #c\"\n", text);
        text = QueryDocumentFormat.Write(Sample() with { Question = "say \"hi\"" });
        Assert.Contains("question: \"say \\\"hi\\\"\"\n", text);
    }

    [Fact]
    public void Write_adds_concept_links()
    {
        var text = QueryDocumentFormat.Write(Sample() with { Concepts = ["미출하", "월말 마감"] });
        Assert.Contains("concepts: [미출하, 월말 마감]\n", text);
        Assert.Contains("관련: [[미출하]] · [[월말 마감]]", text);
        Assert.DoesNotContain("concepts:", QueryDocumentFormat.Write(Sample()));
    }

    [Fact]
    public void Read_round_trips()
    {
        AssertSame(Sample(), QueryDocumentFormat.Read(QueryDocumentFormat.Write(Sample())));
        var tricky = Sample() with
        {
            Question = "a: b #c \"q\" [x], y", Description = null, Concepts = ["미출하", "a, b"],
            Tables = [], Binds = [], Status = QueryStatus.PendingReview, Source = "wiki", Db = "tibero",
        };
        AssertSame(tricky, QueryDocumentFormat.Read(QueryDocumentFormat.Write(tricky)));
        var withDesc = Sample() with { Concepts = ["미출하"] };
        AssertSame(withDesc, QueryDocumentFormat.Read(QueryDocumentFormat.Write(withDesc)));
    }

    [Theory]
    [InlineData("- 목록처럼 보이는 질문")]
    [InlineData("?물음표로 시작")]
    [InlineData("@골뱅이")]
    [InlineData("`역따옴표`")]
    [InlineData("!느낌표")]
    [InlineData("&앵커")]
    [InlineData("*별칭")]
    [InlineData("|블록")]
    [InlineData(">접기")]
    [InlineData("%지시")]
    [InlineData("true")]
    [InlineData("False")]
    [InlineData("NULL")]
    [InlineData("yes")]
    [InlineData("No")]
    [InlineData("on")]
    [InlineData("OFF")]
    [InlineData("~")]
    [InlineData("01")]
    [InlineData("1.5")]
    [InlineData("-3")]
    [InlineData("1e5")]
    [InlineData("0x1F")]
    [InlineData(".inf")]
    public void Write_quotes_values_yaml_would_read_as_something_else(string value)
    {
        var doc = Sample() with { Question = value, Module = value, Author = value, Tables = [value], Concepts = [value], Binds = [new QueryBind("A", "VARCHAR2")] };
        var text = QueryDocumentFormat.Write(doc);

        Assert.Contains("question: \"" + value + "\"\n", text);
        Assert.Contains("module: \"" + value + "\"\n", text);
        Assert.Contains("author: \"" + value + "\"\n", text);
        Assert.Contains("tables: [\"" + value + "\"]\n", text);
        AssertSame(doc, QueryDocumentFormat.Read(text));
    }

    [Theory]
    [InlineData("m26")]
    [InlineData("반품 건수")]
    [InlineData("a-b")]
    [InlineData("truely")]
    [InlineData("1월 반품")]
    public void Write_leaves_plain_values_unquoted(string value)
    {
        var text = QueryDocumentFormat.Write(Sample() with { Question = value });
        Assert.Contains("question: " + value + "\n", text);
    }

    private static void AssertSame(QueryDocument e, QueryDocument? a)
    {
        Assert.NotNull(a);
        Assert.Equal(e.Question, a.Question);
        Assert.Equal(e.Description, a.Description);
        Assert.Equal(e.Module, a.Module);
        Assert.True(e.Tables.SequenceEqual(a.Tables));
        Assert.True(e.Binds.SequenceEqual(a.Binds));
        Assert.True(e.Concepts.SequenceEqual(a.Concepts));
        Assert.Equal(e.Author, a.Author);
        Assert.Equal(e.Created, a.Created);
        Assert.Equal(e.Source, a.Source);
        Assert.Equal(e.Db, a.Db);
        Assert.Equal(e.Status, a.Status);
        Assert.Equal(e.Sql, a.Sql);
    }

    [Fact]
    public void Read_returns_null_without_frontmatter_or_sql()
    {
        Assert.Null(QueryDocumentFormat.Read("# 제목\n\n```sql\nSELECT 1\n```\n"));
        Assert.Null(QueryDocumentFormat.Read("---\nquestion: x\nmodule: m\n---\n\n# x\n"));
        Assert.Null(QueryDocumentFormat.Read(""));
    }

    [Fact]
    public void SqlKey_ignores_spacing_and_case_outside_quotes()
    {
        var a = QueryDocumentFormat.SqlKey("select a\n from t where x='Ab';");
        Assert.Equal(a, QueryDocumentFormat.SqlKey("SELECT A FROM T WHERE X='Ab'"));
        Assert.NotEqual(a, QueryDocumentFormat.SqlKey("SELECT A FROM T WHERE X='ab'"));
    }

    [Theory]
    [InlineData(QueryStatus.Shared, "shared")]
    [InlineData(QueryStatus.Merged, "merged")]
    public void Status_shared_and_merged_round_trip(QueryStatus status, string text)
    {
        var d = Sample() with { Status = status };
        var written = QueryDocumentFormat.Write(d);
        Assert.Contains("status: " + text + "\n", written);
        Assert.Equal(written, QueryDocumentFormat.Write(QueryDocumentFormat.Read(written)!));
        Assert.Equal(d.TeamPath, QueryDocumentFormat.Read(written)!.TeamPath);
        Assert.Equal(d.Status, QueryDocumentFormat.Read(written)!.Status);
    }

    [Fact]
    public void Team_path_round_trips_with_korean_and_spaces_and_follows_status()
    {
        var d = Sample() with { Status = QueryStatus.Shared, TeamPath = "queries/docs/contrib/홍 길동/반품 건수.md" };
        var written = QueryDocumentFormat.Write(d);
        Assert.Contains("status: shared\nteam: queries/docs/contrib/홍 길동/반품 건수.md\n---", written);
        Assert.Equal(written, QueryDocumentFormat.Write(QueryDocumentFormat.Read(written)!));
        Assert.Equal(d.TeamPath, QueryDocumentFormat.Read(written)!.TeamPath);
        Assert.Equal(d.Status, QueryDocumentFormat.Read(written)!.Status);
        var quoted = Sample() with { Status = QueryStatus.Shared, TeamPath = "a: b/#c.md" };
        Assert.Contains("team: \"a: b/#c.md\"\n", QueryDocumentFormat.Write(quoted));
        Assert.Equal("a: b/#c.md", QueryDocumentFormat.Read(QueryDocumentFormat.Write(quoted))!.TeamPath);
    }

    [Fact]
    public void Old_file_without_team_reads_with_null_team_and_writes_no_team_line()
    {
        var written = QueryDocumentFormat.Write(Sample());
        Assert.DoesNotContain("team:", written);
        Assert.Null(QueryDocumentFormat.Read(written)!.TeamPath);
    }
}
