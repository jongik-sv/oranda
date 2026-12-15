using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.Core.Tests.Ai.Wiki.Register;

/// <summary>새 개인 SQL 위키 뼈대 만들기.</summary>
public class SqlWikiScaffoldTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 12, 15);
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oranda-scaffold-" + Guid.NewGuid().ToString("N"));

    public SqlWikiScaffoldTests() => Directory.CreateDirectory(_home);

    public void Dispose()
    {
        try { Directory.Delete(_home, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private string Sql => Path.Combine(_home, SqlWikiLayout.FolderName);

    private SqlWikiSetup Setup() => new(
        "원자재", _home, WikiAgentKind.ClaudeCode, WikiMode.Skill, "oracle", ["m26", "m27"], null, 300, "날짜 컬럼은 YYYYMMDD 문자열");

    [Fact]
    public void Create_writes_every_planned_file()
    {
        var created = SqlWikiScaffold.Create(Setup(), Today);
        Assert.Equal(SqlWikiScaffold.PlannedFiles(Setup()).Order(StringComparer.Ordinal), created.Order(StringComparer.Ordinal));
        foreach (var rel in created) Assert.True(File.Exists(Path.Combine(Sql, rel)), rel);
    }

    [Fact]
    public void Create_fills_placeholders()
    {
        SqlWikiScaffold.Create(Setup(), Today);
        var claude = File.ReadAllText(Path.Combine(Sql, "CLAUDE.md"));
        Assert.Contains("원자재", claude);
        Assert.Contains("날짜 컬럼은 YYYYMMDD 문자열", claude);
        foreach (var file in Directory.EnumerateFiles(Sql, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("{{", File.ReadAllText(file));
    }

    [Fact]
    public void Empty_rules_become_none()
    {
        SqlWikiScaffold.Create(Setup() with { Rules = null }, Today);
        Assert.Contains("(없음)", File.ReadAllText(Path.Combine(Sql, "CLAUDE.md")));
    }

    [Fact]
    public void Claude_and_agents_md_are_identical()
    {
        SqlWikiScaffold.Create(Setup(), Today);
        Assert.Equal(File.ReadAllText(Path.Combine(Sql, "CLAUDE.md")), File.ReadAllText(Path.Combine(Sql, "AGENTS.md")));
    }

    [Theory]
    [InlineData("sql")]
    [InlineData("sql-ingest")]
    [InlineData("sql-lint")]
    public void Skills_exist_in_both_agent_folders(string skill)
    {
        SqlWikiScaffold.Create(Setup(), Today);
        var a = File.ReadAllText(Path.Combine(Sql, ".claude", "skills", skill, "SKILL.md"));
        var b = File.ReadAllText(Path.Combine(Sql, ".agents", "skills", skill, "SKILL.md"));
        Assert.Equal(a, b);
        Assert.StartsWith("---\nname: " + skill + "\n", a);
    }

    [Theory]
    [InlineData(".claude")]
    [InlineData(".agents")]
    public void Ingest_skill_links_to_query_files_without_editing_them(string agentFolder)
    {
        SqlWikiScaffold.Create(Setup(), Today);
        var text = File.ReadAllText(Path.Combine(Sql, agentFolder, "skills", "sql-ingest", "SKILL.md"));
        Assert.Contains("3. 페이지끼리 `[[링크]]` 를 잇고, 페이지에서 쿼리 파일로 링크한다 (쿼리 파일은 고치지 않는다).", text);
        Assert.DoesNotContain("쿼리 파일로도 링크한다", text);
    }

    [Fact]
    public void Files_are_lf_without_bom()
    {
        SqlWikiScaffold.Create(Setup(), Today);
        foreach (var file in Directory.EnumerateFiles(Sql, "*", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(file);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, file);
            Assert.DoesNotContain((byte)'\r', bytes);
        }
    }

    [Fact]
    public void Config_reads_back()
    {
        SqlWikiScaffold.Create(Setup(), Today);
        var config = SqlWikiConfig.Read(File.ReadAllText(Path.Combine(Sql, SqlWikiLayout.ConfigFile)));
        Assert.NotNull(config);
        Assert.Equal("원자재", config.Area);
        Assert.Equal(["m26", "m27"], config.Modules);
        Assert.Equal("oracle", config.Db);
        Assert.Equal("karpathy", config.Kind);
        Assert.Equal(300, config.TimeoutSeconds);
    }

    [Fact]
    public void Gitignore_is_not_empty()
    {
        SqlWikiScaffold.Create(Setup(), Today);
        Assert.Contains(".DS_Store", File.ReadAllText(Path.Combine(Sql, ".gitignore")));
    }

    [Fact]
    public void Create_refuses_non_empty_sql_folder()
    {
        Directory.CreateDirectory(Sql);
        var x = Path.Combine(Sql, "x.md");
        File.WriteAllText(x, "keep");
        var ex = Assert.Throws<SqlWikiScaffoldException>(() => SqlWikiScaffold.Create(Setup(), Today));
        Assert.Contains("이미 SQL 위키가 있습니다", ex.Message);
        Assert.Equal("keep", File.ReadAllText(x));
    }

    [Fact]
    public void Create_accepts_empty_sql_folder()
    {
        Directory.CreateDirectory(Sql);
        SqlWikiScaffold.Create(Setup(), Today);
        Assert.True(File.Exists(Path.Combine(Sql, "CLAUDE.md")));
    }

    [Fact]
    public void CreateMissing_never_overwrites()
    {
        SqlWikiScaffold.Create(Setup(), Today);
        File.WriteAllText(Path.Combine(Sql, "CLAUDE.md"), "내가 고침");
        File.Delete(Path.Combine(Sql, ".claude", "skills", "sql-ingest", "SKILL.md"));
        var created = SqlWikiScaffold.CreateMissing(Sql, Setup(), Today);
        Assert.Equal("내가 고침", File.ReadAllText(Path.Combine(Sql, "CLAUDE.md")));
        Assert.Equal([".claude/skills/sql-ingest/SKILL.md"], created);
        Assert.True(File.Exists(Path.Combine(Sql, ".claude", "skills", "sql-ingest", "SKILL.md")));
    }

    [Fact]
    public void Scanner_finds_sql_skill()
    {
        SqlWikiScaffold.Create(Setup(), Today);
        var scan = new WikiFolderScanner().Scan(Sql);
        Assert.Contains(scan.Skills, s => s.Name == "sql");
        Assert.Equal("sql", scan.Skills[0].Name);
        Assert.Equal(WikiMode.Skill, scan.DefaultMode);
    }
}
