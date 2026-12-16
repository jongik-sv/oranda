using System.Text;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.Core.Tests.Ai.Wiki.Register;

/// <summary>폴더에서 SQL 파일 찾기, 모듈 이름, 마크다운 SQL 블록.</summary>
public sealed class SqlSourceScanTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "oranda-scan-" + Guid.NewGuid().ToString("N"));

    public SqlSourceScanTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Put(string relative, string text = "SELECT 1 FROM DUAL;")
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Finds_sql_sqd_and_markdown_with_sql_blocks_in_subfolders()
    {
        Put("top.sql");
        Put("입고/현황.SQL");
        Put("입고/깊은/검사.sqd", "[WORKSPACE]");
        Put("메모.md", "# 메모\n\n```sql\nSELECT * FROM EMP\n```\n");
        Put("회의록.md", "# 회의록\n\n```json\n{}\n```\n글만 있다");
        Put("data.csv");

        var found = SqlSourceScan.Scan(_root);

        Assert.Equal(["top.sql", "메모.md", "입고/깊은/검사.sqd", "입고/현황.SQL"], found.Files.Select(f => f.RelativePath).Order(StringComparer.Ordinal));
        Assert.Null(found.Files.Single(f => f.RelativePath == "top.sql").TopFolder);
        Assert.Equal("입고", found.Files.Single(f => f.RelativePath.EndsWith(".sqd", StringComparison.Ordinal)).TopFolder);
        Assert.Equal((0, 0), (found.TooLarge, found.Unreadable));
    }

    [Fact]
    public void Skips_hidden_node_modules_wikis_links_and_large_files()
    {
        Put(".git/a.sql");
        Put(".hidden.sql");
        Put("node_modules/p/a.sql");
        Put("SQL/oranda-wiki.json", "{}");
        Put("SQL/queries/common/a.md", "```sql\nSELECT 1\n```");
        Put("ok/a.sql");
        File.WriteAllBytes(Path.Combine(_root, "big.sql"), new byte[SqlSourceScan.MaxFileBytes + 1]);
        try { Directory.CreateSymbolicLink(Path.Combine(_root, "loop"), _root); } catch (IOException) { /* 링크를 만들 수 없는 환경 */ } catch (UnauthorizedAccessException) { }

        var found = SqlSourceScan.Scan(_root);

        Assert.Equal(["ok/a.sql"], found.Files.Select(f => f.RelativePath));
        Assert.Equal(1, found.TooLarge);
    }

    [Fact]
    public void Missing_folder_is_empty_and_cancel_throws()
    {
        Assert.Empty(SqlSourceScan.Scan(Path.Combine(_root, "none")).Files);
        Put("a.sql");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => SqlSourceScan.Scan(_root, cts.Token));
    }

    [Theory]
    [InlineData("MES 개선", "MES-개선")]
    [InlineData("40. MES,APS 속도", "40-MES-APS-속도")]
    [InlineData("stock_in", "stock_in")]
    [InlineData("...", null)]
    [InlineData(null, null)]
    public void Folder_names_become_module_names(string? folder, string? expected) => Assert.Equal(expected, SqlSourceScan.ModuleName(folder));

    [Fact]
    public void Decomposed_hangul_folder_names_are_composed()
    {
        var decomposed = "입고".Normalize(NormalizationForm.FormD);
        Assert.Equal("입고", SqlSourceScan.ModuleName(decomposed));
    }

    [Fact]
    public void Modules_keep_the_busiest_folders_up_to_the_limit()
    {
        var files = Enumerable.Range(1, 25).SelectMany(n => Enumerable.Range(0, n == 25 ? 3 : 1).Select(k => new SqlSourceFile("/x", $"m{n:00}/{k}.sql")))
            .Append(new SqlSourceFile("/x", "top.sql")).ToList();

        var modules = SqlSourceScan.Modules(files);

        Assert.Equal(SqlSourceScan.MaxModules, modules.Count);
        Assert.Contains("m25", modules);
        Assert.Equal(modules.Order(StringComparer.Ordinal), modules);
    }

    [Fact]
    public void Markdown_gives_every_sql_block_with_heading_and_note()
    {
        const string Text = """
            # 반품

            공장별로 본다.

            ```sql
            SELECT 1 FROM DUAL
            ```

            둘째 쿼리
            ~~~SQL
            SELECT 2 FROM DUAL
            ~~~

            ## 설정
            ```json
            { "a": 1 }
            ```
            ````sql oranda
            SELECT '```' FROM DUAL
            ````
            """;

        var blocks = MarkdownSqlBlocks.Read(Text);

        Assert.Equal(3, blocks.Count);
        Assert.Equal(new MarkdownSqlBlock("반품", "공장별로 본다.", "SELECT 1 FROM DUAL"), blocks[0]);
        Assert.Equal(new MarkdownSqlBlock("반품", "둘째 쿼리", "SELECT 2 FROM DUAL"), blocks[1]);
        Assert.Equal(new MarkdownSqlBlock("설정", null, "SELECT '```' FROM DUAL"), blocks[2]);
        Assert.Empty(MarkdownSqlBlocks.Read("글만 있다"));
    }

    [Fact]
    public void Pending_list_keeps_order_ignores_missing_files_and_is_deleted_when_empty()
    {
        Put("queries/m/a.md");
        Put("queries/m/b.md");
        Put("x.md");
        Put("queries/m/..\\..\\x.md"); // Windows 에서는 폴더 밖, 다른 OS 에서는 이런 이름의 파일
        PendingIngest.Add(_root, "queries/m/b.md");
        PendingIngest.Add(_root, "queries/m/a.md");
        PendingIngest.Add(_root, "queries/m/b.md");
        File.AppendAllText(Path.Combine(_root, PendingIngest.RelativePath), "queries/m/gone.md\nqueries/../x.md\nqueries/m/..\\..\\x.md\n");

        Assert.Equal(["queries/m/b.md", "queries/m/a.md"], PendingIngest.Read(_root));

        PendingIngest.Remove(_root, ["queries/m/b.md"]);
        Assert.Equal(["queries/m/a.md"], PendingIngest.Read(_root));
        PendingIngest.Remove(_root, ["queries/m/a.md"]);
        Assert.False(File.Exists(Path.Combine(_root, PendingIngest.RelativePath)));
        Assert.Empty(PendingIngest.Read(_root));
    }

    [Fact]
    public void Pending_list_takes_names_with_dots_lines_written_before_the_file_and_a_missing_last_newline()
    {
        PendingIngest.Add(_root, "queries/m/2024..2025 실적.md");
        Assert.Empty(PendingIngest.Read(_root)); // 쿼리 파일은 아직 없다
        Put("queries/m/2024..2025 실적.md");
        Put("queries/m/b.md");
        Put("queries/m/c.md");
        File.AppendAllText(Path.Combine(_root, PendingIngest.RelativePath), "queries/m/b.md");
        PendingIngest.Add(_root, "queries/m/c.md");

        Assert.Equal(["queries/m/2024..2025 실적.md", "queries/m/b.md", "queries/m/c.md"], PendingIngest.Read(_root));
        PendingIngest.MoveToEnd(_root, ["queries/m/2024..2025 실적.md", "queries/m/none.md"]);
        Assert.Equal(["queries/m/b.md", "queries/m/c.md", "queries/m/2024..2025 실적.md"], PendingIngest.Read(_root));
    }

    [Fact]
    public void Pending_list_that_cannot_be_read_is_an_error_not_an_empty_list()
    {
        Directory.CreateDirectory(Path.Combine(_root, PendingIngest.RelativePath)); // 파일 자리에 폴더: 읽기·쓰기가 실패한다
        Put("queries/m/a.md");
        Assert.ThrowsAny<Exception>(() => PendingIngest.Add(_root, "queries/m/a.md"));
    }

    [Fact]
    public void HasAny_stops_at_the_first_file()
    {
        Assert.False(SqlSourceScan.HasAny(_root));
        Put("깊은/폴더/a.sql");
        Assert.True(SqlSourceScan.HasAny(_root));
        Assert.True(SqlSourceScan.HasAny(Path.Combine(_root, "깊은")));
    }
}
