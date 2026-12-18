using Oranda.Language.Ai.Wiki;

namespace Oranda.Language.Tests.Ai.Wiki;

/// <summary>사용자 결정 2026-12-18: 위키 답의 SQL 에 출처 주석이 없으면 위키가 읽은 파일로 Oranda 가 채운다.</summary>
public sealed class WikiSourceCommentTests
{
    private const string Team = "/w/team";
    private static readonly WikiPromptWiki Raw = new("원자재", "/w/원자재/SQL", true);
    private static readonly WikiPromptWiki Notes = new("메모", "/w/notes");

    [Theory]
    [InlineData("/* 출처\n - 원본 쿼리: queries/a.md\n*/\nSELECT 1 FROM dual", true)]
    [InlineData("-- 월별\n/* 출처 (위키가 읽은 파일 · Oranda 가 채움)\n*/\nSELECT 1 FROM dual", true)]
    [InlineData("SELECT /*+ INDEX(e) */ 1 FROM EMP e", false)]
    [InlineData("SELECT 1 FROM dual /* 출처\n*/", false)]
    [InlineData("/* 월별 반품 */\nSELECT 1 FROM dual", false)]
    [InlineData("", false)]
    public void Only_a_leading_source_comment_counts(string sql, bool expected) => Assert.Equal(expected, WikiSourceComment.HasSources(sql));

    [Fact]
    public void Read_paths_come_from_the_read_tool_only()
    {
        Assert.Equal("/w/team/queries/a b.md", WikiSourceComment.ReadPath("Read", "{\"file_path\":\"/w/team/queries/a b.md\",\"limit\":40}"));
        Assert.Equal("C:\\w\\team\\tables\\EMP.md", WikiSourceComment.ReadPath("Read", "{\"file_path\": \"C:\\\\w\\\\team\\\\tables\\\\EMP.md\"}"));
        Assert.Null(WikiSourceComment.ReadPath("Grep", "{\"file_path\":\"/w/team/queries/a.md\"}"));
        Assert.Null(WikiSourceComment.ReadPath("Read", "{\"pattern\":\"EMP\"}"));
        Assert.Null(WikiSourceComment.ReadPath("Read", null));
    }

    [Fact]
    public void Files_are_grouped_and_written_relative_to_their_wiki()
    {
        var comment = WikiSourceComment.Build(
            [
                "/w/team/tables/EMP.md",
                "/w/원자재/SQL/queries/m26/반품.md",
                "/w/team/queries/r01.sql",
                "/w/team/concepts/반품.md",
                "/w/team/wiki/업무.md",
                "/w/notes/용어.md",
                "/w/team/tables/EMP.md",
            ],
            Team,
            [Raw, Notes]);

        Assert.Equal(
            "/* 출처 (위키가 읽은 파일 · Oranda 가 채움)\n"
            + " - 원본 쿼리: 원자재:queries/m26/반품.md\n"
            + " - 원본 쿼리: queries/r01.sql\n"
            + " - 테이블 설명: tables/EMP.md\n"
            + " - 용어 설명: concepts/반품.md\n"
            + " - 위키 페이지: wiki/업무.md\n"
            + " - 위키 페이지: 메모:용어.md\n"
            + "*/",
            comment);
        Assert.True(WikiSourceComment.HasSources(WikiSourceComment.Prepend("SELECT 1 FROM dual", comment!)));
    }

    [Fact]
    public void Files_outside_the_wikis_and_guide_or_tool_files_are_left_out()
    {
        var comment = WikiSourceComment.Build(
            [
                "/Users/me/secret/plan.md",
                "/w/team/index.md",
                "/w/team/CLAUDE.md",
                "/w/team/.claude/skills/nl2sql/SKILL.md",
                "/w/원자재/SQL/.oranda/origins.json",
                "/w/team/nl2sql/cli/curate.py",
                "/w/teammate/queries/x.md",
            ],
            Team,
            [Raw]);

        Assert.Null(comment);
    }

    [Fact]
    public void Decomposed_hangul_still_matches_the_folder()
    {
        var decomposed = "/w/원자재/SQL/queries/반품.md".Normalize(System.Text.NormalizationForm.FormD);
        var comment = WikiSourceComment.Build([decomposed], Team, [Raw]);
        Assert.Contains(" - 원본 쿼리: 원자재:queries/반품.md", comment, StringComparison.Ordinal);
    }

    [Fact]
    public void Many_files_are_cut_to_eight_lines()
    {
        var files = Enumerable.Range(1, 11).Select(i => "/w/team/queries/q" + i + ".md").ToList();
        var comment = WikiSourceComment.Build(files, Team, []);
        Assert.Equal(WikiSourceComment.MaxFiles, comment!.Split('\n').Count(l => l.StartsWith(" - 원본 쿼리", StringComparison.Ordinal)));
        Assert.Contains(" - 그 밖에 3개\n*/", comment, StringComparison.Ordinal);
    }
}
