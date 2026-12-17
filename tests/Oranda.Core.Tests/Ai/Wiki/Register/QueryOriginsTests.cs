using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.Core.Tests.Ai.Wiki.Register;

/// <summary>등록 쿼리의 원본 기록 파일.</summary>
public sealed class QueryOriginsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("oranda-origins-").FullName;

    private string FilePath => Path.Combine(_folder, ".oranda", "origins.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static Dictionary<string, QueryOrigin?> One(string path, QueryOrigin? origin) => new() { [path] = origin };

    [Fact]
    public void Writes_and_reads_back()
    {
        var origin = QueryOrigin.Of("/work/조업/a.sql", "부서 \"별\" 사원", "SELECT 1 FROM DUAL");

        Assert.True(QueryOrigins.Update(_folder, One("queries/m26/a.md", origin), ["/work/조업"]));

        var book = QueryOrigins.Read(_folder);
        Assert.Equal(origin, book.Queries["queries/m26/a.md"]);
        Assert.Equal(["/work/조업"], book.Folders);
        Assert.Contains("조업", File.ReadAllText(FilePath), StringComparison.Ordinal); // 한글을 그대로 적는다
    }

    [Fact]
    public void Does_not_store_the_sql_text()
    {
        QueryOrigins.Update(_folder, One("queries/m26/a.md", QueryOrigin.Of("/work/a.sql", null, "SELECT * FROM EMP WHERE ENAME = 'SECRET'")));

        Assert.DoesNotContain("SECRET", File.ReadAllText(FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_to_change_does_not_touch_the_file()
    {
        var origin = QueryOrigin.Of("/work/a.sql", null, "X");
        QueryOrigins.Update(_folder, One("queries/m26/a.md", origin), ["/work"]);
        var stamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(FilePath, stamp);

        Assert.False(QueryOrigins.Update(_folder, One("queries/m26/a.md", origin), ["/work"]));
        Assert.False(QueryOrigins.Update(_folder, One("queries/m26/none.md", null)));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(FilePath));
    }

    [Fact]
    public void Removes_one_and_keeps_the_rest()
    {
        var (a, b) = (QueryOrigin.Of("/work/a.sql", null, "A"), QueryOrigin.Of("/work/b.sql", null, "B"));
        QueryOrigins.Update(_folder, new Dictionary<string, QueryOrigin?> { ["queries/m26/a.md"] = a, ["queries/m26/b.md"] = b });

        Assert.True(QueryOrigins.Update(_folder, One("queries/m26/a.md", null)));

        Assert.Equal(["queries/m26/b.md"], QueryOrigins.Read(_folder).Queries.Keys);
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("[]")]
    [InlineData("{\"queries\":{\"queries/m26/a.md\":{\"file\":1}},\"folders\":[1,\"\"]}")]
    public void Broken_file_reads_as_empty_and_can_be_written_again(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, text);

        var book = QueryOrigins.Read(_folder);
        Assert.Empty(book.Queries);
        Assert.Empty(book.Folders);

        Assert.True(QueryOrigins.Update(_folder, One("queries/m26/a.md", QueryOrigin.Of("/work/a.sql", null, "A"))));
        Assert.Single(QueryOrigins.Read(_folder).Queries);
    }

    [Fact]
    public void Remembers_the_latest_folders_only()
    {
        QueryOrigins.Update(_folder, new Dictionary<string, QueryOrigin?>(), [.. Enumerable.Range(0, QueryOrigins.MaxFolders + 3).Select(i => "/work/" + i)]);

        var folders = QueryOrigins.Read(_folder).Folders;
        Assert.Equal(QueryOrigins.MaxFolders, folders.Count);
        Assert.Equal("/work/3", folders[0]);
    }
}
