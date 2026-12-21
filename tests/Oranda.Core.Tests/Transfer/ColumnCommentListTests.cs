using System.IO.Compression;
using System.Xml.Linq;
using Oranda.Core.Transfer;

namespace Oranda.Core.Tests.Transfer;

/// <summary>테이블 정의서 「컬럼 주석 목록」(ai-chat-1221 기능 3): 뺄 열·묶기·띄어쓰기 고침·파일.</summary>
public class ColumnCommentListTests
{
    private static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    /// <summary>이번 사용자 요청의 감사 컬럼 패턴.</summary>
    private static readonly string[] Audit = ["CREATION_*", "LAST_UPDATE_*", "DATA_END_*", "ARCHIVE*"];

    private static readonly ColumnCommentSource[] Columns =
    [
        new("APP", "TB_ORDER", "ORDER_NO", "주문번호"),
        new("APP", "TB_ORDER", "PROC_CD", "공정코드"),
        new("APP", "TB_ORDER", "CREATION_DATE", "생성일"),
        new("APP", "TB_ORDER", "LAST_UPDATE_BY", "수정자"),
        new("APP", "TB_LOT", "PROC_CD", "공정코드"),
        new("APP", "TB_LOT", "LOT_NO", "  "),
        new("APP", "TB_LOT", "ARCHIVE_FLAG", "보관"),
        new("APP2", "TB_LOT", "PROC_CD", "공정코드 "),
        new("APP2", "TB_LOT", "DATA_END_DT", "종료일"),
        new("APP2", "TB_PLAN", "PROC_CD", "공정 코드"),
    ];

    [Theory]
    [InlineData("CREATION_DATE", "CREATION_*", true)]
    [InlineData("creation_by", "CREATION_*", true)]
    [InlineData("CREATIONXDATE", "CREATION_*", false)] // _ 는 글자 그대로
    [InlineData("ARCHIVE", "ARCHIVE*", true)]
    [InlineData("AARCHIVE", "ARCHIVE*", false)]
    [InlineData("LAST_UPDATE_BY", "LAST_UPDATE_%", true)]
    [InlineData("ID", "I?", true)]
    [InlineData("IDX", "I?", false)]
    [InlineData("PROC_CD", "PROC_CD", true)]
    public void Patterns_take_star_question_mark_and_percent_and_ignore_case(string name, string pattern, bool expected) =>
        Assert.Equal(expected, ColumnCommentList.Matches(name, pattern));

    [Fact]
    public void Merged_rows_join_the_tables_of_the_same_column_and_comment_and_leave_out_audit_columns()
    {
        var rows = ColumnCommentList.Build(Columns, Audit, merge: true);

        Assert.DoesNotContain(rows, r => r.Column is "CREATION_DATE" or "LAST_UPDATE_BY" or "ARCHIVE_FLAG" or "DATA_END_DT");
        Assert.Equal(["LOT_NO", "ORDER_NO", "PROC_CD", "PROC_CD"], rows.Select(r => r.Column));

        // 두 소유자라 OWNER.TABLE, 끝 공백은 같은 주석으로 본다. 띄어쓰기가 다른 주석은 다른 줄이다(고침은 AI 몫).
        var same = rows.Single(r => r.Comment == "공정코드");
        Assert.Equal(["APP.TB_LOT", "APP.TB_ORDER", "APP2.TB_LOT"], same.Tables);
        Assert.Equal(["APP2.TB_PLAN"], rows.Single(r => r.Comment == "공정 코드").Tables);
        Assert.Null(rows.Single(r => r.Column == "LOT_NO").Comment); // 빈 주석
    }

    [Fact]
    public void Unmerged_rows_keep_one_line_per_column_and_one_owner_writes_bare_table_names()
    {
        var rows = ColumnCommentList.Build(Columns.Where(c => c.Owner == "APP"), Audit, merge: false);

        Assert.Equal(["ORDER_NO", "PROC_CD", "PROC_CD", "LOT_NO"], rows.Select(r => r.Column));
        Assert.All(rows, r => Assert.DoesNotContain(".", Assert.Single(r.Tables), StringComparison.Ordinal));
    }

    [Fact]
    public void Without_columns_or_with_everything_excluded_the_list_is_empty()
    {
        Assert.Empty(ColumnCommentList.Build([], Audit, merge: true));
        Assert.Empty(ColumnCommentList.Build(Columns, ["*"], merge: true));
    }

    [Fact]
    public void Distinct_comments_leave_out_empty_ones()
    {
        var rows = ColumnCommentList.Build(Columns, Audit, merge: true);

        Assert.Equal(["공정 코드", "공정코드", "주문번호"], ColumnCommentList.DistinctComments(rows));
    }

    [Fact]
    public void Only_fixes_that_change_spaces_of_a_listed_comment_are_taken()
    {
        string[] known = ["공정코드", "주문번호", "공정 코드"];

        var result = ColumnCommentList.CheckFixes(
        [
            ("공정코드", "공정  코드 "),  // 받음(공백 정리)
            ("주문번호", "주문 순번"),    // 낱말이 바뀜 → 거부
            ("없는주석", "없는 주석"),    // 목록에 없음 → 거부
            ("공정 코드", "공정 코드"),   // 같음 → 버림
        ], known);

        Assert.Equal(new Dictionary<string, string> { ["공정코드"] = "공정 코드" }, result.Accepted);
        Assert.Equal(["주문번호"], result.NotSpacingOnly);
        Assert.Equal(["없는주석"], result.Unknown);
    }

    [Fact]
    public void Applied_fixes_fill_the_fixed_column_only_where_one_was_taken()
    {
        var rows = ColumnCommentList.ApplyFixes(ColumnCommentList.Build(Columns, Audit, merge: true), new Dictionary<string, string> { ["공정코드"] = "공정 코드" });

        Assert.Equal("공정 코드", rows.Single(r => r.Comment == "공정코드").FixedComment);
        Assert.All(rows.Where(r => r.Comment != "공정코드"), r => Assert.Null(r.FixedComment));
    }

    [Fact]
    public async Task The_xlsx_has_one_sheet_with_the_fixed_comment_column_after_the_comment()
    {
        var rows = ColumnCommentList.ApplyFixes(ColumnCommentList.Build(Columns, Audit, merge: true), new Dictionary<string, string> { ["공정코드"] = "공정 코드" });
        using var ms = new MemoryStream();

        await ColumnCommentList.WriteAsync(rows, TableSpecFormat.Xlsx, withFixes: true, "컬럼 주석", ms, default);

        using var zip = new ZipArchive(new MemoryStream(ms.ToArray()));
        Assert.Null(zip.GetEntry("xl/worksheets/sheet2.xml"));
        using var s = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var cells = XDocument.Load(s).Descendants(Ns + "row")
            .Select(r => r.Elements(Ns + "c").Select(c => string.Concat(c.Descendants().Where(e => e.Name == Ns + "t" || e.Name == Ns + "v").Select(e => e.Value))).ToArray())
            .ToArray();
        Assert.Equal(["순번", "열 이름", "주석", "띄어쓰기 고친 주석(AI)", "테이블 수", "테이블"], cells[0]);
        var proc = cells.Single(c => c.Length > 2 && c[2] == "공정코드");
        Assert.Equal(["공정 코드", "3", "APP.TB_LOT, APP.TB_ORDER, APP2.TB_LOT"], proc[3..]);
        Assert.Equal(rows.Count + 1, cells.Length);
    }

    [Fact]
    public async Task Markdown_and_html_escape_cells_and_skip_the_fixed_column_when_there_are_no_fixes()
    {
        ColumnCommentRow[] rows = [new("A_B", "x | <y>", ["T1", "T2"])];
        using var md = new MemoryStream();
        using var html = new MemoryStream();

        await ColumnCommentList.WriteAsync(rows, TableSpecFormat.Markdown, withFixes: false, "목록", md, default);
        await ColumnCommentList.WriteAsync(rows, TableSpecFormat.Html, withFixes: false, "목록", html, default);

        var mdText = System.Text.Encoding.UTF8.GetString(md.ToArray());
        Assert.Contains("| 1 | A\\_B | x \\| &lt;y&gt; | 2 | T1, T2 |", mdText, StringComparison.Ordinal);
        Assert.DoesNotContain("띄어쓰기", mdText, StringComparison.Ordinal);
        var htmlText = System.Text.Encoding.UTF8.GetString(html.ToArray());
        Assert.Contains("<td>x | &lt;y&gt;</td>", htmlText, StringComparison.Ordinal);
    }
}
