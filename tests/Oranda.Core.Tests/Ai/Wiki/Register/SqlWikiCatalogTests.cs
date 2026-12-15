using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.Core.Tests.Ai.Wiki.Register;

public class SqlWikiCatalogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "oranda-catalog-" + Guid.NewGuid().ToString("N"));

    public SqlWikiCatalogTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Directory.Delete(_dir, true);
        GC.SuppressFinalize(this);
    }

    private static QueryDocument Doc(string q, string module) => new(q, null, module, ["EMP"], [], [], "홍길동",
        new DateOnly(2026, 12, 15), "editor", "oracle", QueryStatus.Personal, "SELECT 1 FROM DUAL");

    private string Put(string rel, string text)
    {
        var path = Path.Combine(_dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Queries_lists_module_folders_newest_first()
    {
        var a = Put("queries/m26/a.md", QueryDocumentFormat.Write(Doc("가", "m26")));
        var b = Put("queries/common/b.md", QueryDocumentFormat.Write(Doc("나", "common")));
        File.SetLastWriteTime(a, new DateTime(2026, 1, 1));
        File.SetLastWriteTime(b, new DateTime(2026, 6, 1));
        var items = SqlWikiCatalog.Queries(_dir);
        Assert.Equal(["queries/common/b.md", "queries/m26/a.md"], items.Select(i => i.RelativePath));
        Assert.Equal("common", items[0].Module);
        Assert.Equal("나", items[0].Document!.Question);
        Assert.Equal(new DateTime(2026, 6, 1), items[0].Modified);
    }

    [Fact]
    public void Queries_ignores_bad_module_folders_and_loose_files()
    {
        Put("queries/a b/x.md", QueryDocumentFormat.Write(Doc("q", "a b")));
        Put("queries/loose.md", QueryDocumentFormat.Write(Doc("q", "x")));
        Put("queries/ok/x.txt", "no");
        Assert.Empty(SqlWikiCatalog.Queries(_dir));
    }

    [Fact]
    public void Queries_keeps_malformed_file_with_null_document()
    {
        Put("queries/m/bad.md", "not a query");
        var item = Assert.Single(SqlWikiCatalog.Queries(_dir));
        Assert.Null(item.Document);
    }

    [Fact]
    public void Missing_folder_gives_empty_lists()
    {
        var none = Path.Combine(_dir, "nope");
        Assert.Empty(SqlWikiCatalog.Queries(none));
        Assert.Empty(SqlWikiCatalog.Pages(none));
    }

    [Fact]
    public void Pages_summary_skips_front_matter_and_headings_and_truncates()
    {
        Put("concepts/반품.md", "---\ntags: [a]\n---\n\n# 반품\n\n반품 확정은 STS='C' 이다.\n둘째 줄\n");
        Put("tables/EMP.md", "# EMP\n\n" + new string('가', 200) + "\n");
        Put("tables/EMPTY.md", "# only heading\n");
        var pages = SqlWikiCatalog.Pages(_dir);
        Assert.Equal([WikiPageKind.Concept, WikiPageKind.Table, WikiPageKind.Table], pages.Select(p => p.Kind));
        Assert.Equal("반품", pages[0].Name);
        Assert.Equal("concepts/반품.md", pages[0].RelativePath);
        Assert.Equal("반품 확정은 STS='C' 이다.", pages[0].Summary);
        Assert.Equal(120, pages[1].Summary.Length);
        Put("concepts/emoji.md", "# e\n\n" + string.Concat(Enumerable.Repeat("😀", 130)) + "\n");
        var emoji = SqlWikiCatalog.Pages(_dir).First(p => p.Name == "emoji").Summary;
        Assert.Equal(120, new System.Globalization.StringInfo(emoji).LengthInTextElements);
        Assert.Equal("", pages[2].Summary);
    }
}
