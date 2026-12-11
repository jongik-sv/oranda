using System.Security.Cryptography;
using System.Text;
using Oranda.Core.Ai.Wiki;

namespace Oranda.Core.Tests.Ai.Wiki;

/// <summary>위키 폴더 살피기(<see cref="WikiFolderScanner"/>). 임시 폴더에 가짜 위키를 만든다.</summary>
public sealed class WikiFolderScannerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "oranda-wiki-" + Guid.NewGuid().ToString("N"));
    private readonly WikiFolderScanner _scanner = new();

    public WikiFolderScannerTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Skill(string agentFolder, string name, string content, string fileName = "SKILL.md")
    {
        var dir = Path.Combine(_dir, agentFolder, "skills", name);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        File.WriteAllText(path, content);
        return path;
    }

    private static string Front(string name, string description) => $"---\nname: {name}\ndescription: {description}\n---\n\n# body\n";

    [Fact]
    public void One_skill_is_found_with_its_frontmatter_and_hash()
    {
        var path = Skill(".claude", "wiki-sql", "---\nname: wiki-sql\ndescription: Turns a question into SQL\nallowed-tools: Read, Grep, Glob\n---\nbody\n");

        var scan = _scanner.Scan(_dir + Path.DirectorySeparatorChar);

        Assert.Equal(Path.GetFullPath(_dir), scan.Folder);
        var skill = Assert.Single(scan.Skills);
        Assert.Equal("wiki-sql", skill.Name);
        Assert.Equal("Turns a question into SQL", skill.Description);
        Assert.Equal(WikiAgentKind.ClaudeCode, skill.Agent);
        Assert.Equal(["Read", "Grep", "Glob"], skill.AllowedTools);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))), skill.ContentHash);
        Assert.True(File.Exists(skill.SkillFilePath));
        Assert.False(scan.HasIndex);
        Assert.Equal(WikiMode.Skill, scan.DefaultMode);
    }

    [Fact]
    public void Sql_ish_skills_come_first_then_claude_then_name()
    {
        Skill(".claude", "notes", Front("notes", "Keeps meeting notes"));
        Skill(".claude", "alpha", Front("alpha", "Summaries"));
        Skill(".claude", "lookup", Front("lookup", "Writes a 쿼리 for the wiki"));
        Skill(".agents", "builder", Front("builder", "Builds a QUERY"));
        Skill(".claude", "wiki-sql", Front("wiki-sql", "Answers"));
        Skill(".agents", "aaa", Front("aaa", "Plain"));

        var names = _scanner.Scan(_dir).Skills.Select(s => s.Name).ToList();

        Assert.Equal(["lookup", "wiki-sql", "builder", "alpha", "notes", "aaa"], names);
    }

    [Fact]
    public void Codex_skills_come_from_agents_folder()
    {
        Skill(".agents", "wiki-sql", Front("wiki-sql", "sql"));

        var skill = Assert.Single(_scanner.Scan(_dir).Skills);

        Assert.Equal(WikiAgentKind.Codex, skill.Agent);
    }

    [Fact]
    public void Index_only_wiki_defaults_to_index_mode()
    {
        File.WriteAllText(Path.Combine(_dir, "Index.MD"), "# index\n");

        var scan = _scanner.Scan(_dir);

        Assert.Empty(scan.Skills);
        Assert.True(scan.HasIndex);
        Assert.Equal(WikiMode.Index, scan.DefaultMode);
    }

    private void Index(string relative)
    {
        var path = Path.Combine([_dir, .. relative.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "# index\n");
    }

    [Fact]
    public void Index_md_up_to_two_levels_down_is_found_top_level_first_then_by_path()
    {
        Index("modules/b/index.md");
        Index("modules/a/INDEX.md");
        Index("global/index.md");
        Index("index.md");
        Index("modules/a/deep/index.md"); // 세 단계 아래: 보지 않는다
        Index("modules/a/notes.md");

        var scan = _scanner.Scan(_dir);

        Assert.Equal(["index.md", "global/index.md", "modules/a/INDEX.md", "modules/b/index.md"], scan.IndexFiles);
        Assert.True(scan.HasIndex);
        Assert.Equal("modules/a/INDEX.md", scan.FindIndex("modules/a/index.md"));
        Assert.Equal("index.md", scan.FindIndex(null));
        Assert.Null(scan.FindIndex("modules/c/index.md"));
    }

    [Fact]
    public void Nested_index_only_wiki_can_attach_in_index_mode()
    {
        Index("global/vault/index.md");

        var scan = _scanner.Scan(_dir);

        Assert.Equal(["global/vault/index.md"], scan.IndexFiles);
        Assert.True(scan.CanAttach);
        Assert.Equal(WikiMode.Index, scan.DefaultMode);
        Assert.Null(scan.FindIndex(null)); // 맨 위 index.md 는 없다
    }

    [Fact]
    public void Hidden_folders_and_node_modules_are_not_searched()
    {
        Index(".git/index.md");
        Index(".obsidian/x/index.md");
        Index(".claude/skills/index.md");
        Index("node_modules/pkg/index.md");
        Index("pages/index.md");

        Assert.Equal(["pages/index.md"], _scanner.Scan(_dir).IndexFiles);
    }

    [Fact]
    public void Index_list_is_capped()
    {
        for (var i = 0; i < WikiFolderScanner.MaxIndexFiles + 5; i++)
        {
            Index($"m{i:D3}/index.md");
        }

        Index("index.md");

        var files = _scanner.Scan(_dir).IndexFiles;

        Assert.Equal(WikiFolderScanner.MaxIndexFiles, files.Count);
        Assert.Equal("index.md", files[0]);
        Assert.Equal("m000/index.md", files[1]);
    }

    [Fact]
    public void Folder_with_neither_cannot_attach()
    {
        File.WriteAllText(Path.Combine(_dir, "readme.md"), "hello");
        Directory.CreateDirectory(Path.Combine(_dir, ".claude", "skills", "empty"));

        var scan = _scanner.Scan(_dir);

        Assert.False(scan.CanAttach);
        Assert.Null(scan.DefaultMode);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("")]
    [InlineData("   ")]
    public void Missing_folder_gives_an_empty_scan(string sub)
    {
        var folder = sub == "missing" ? Path.Combine(_dir, "nope") : sub;

        var scan = _scanner.Scan(folder);

        Assert.Empty(scan.Skills);
        Assert.False(scan.HasIndex);
    }

    [Fact]
    public void Quoted_values_are_unquoted()
    {
        Skill(".claude", "a", "---\nname: \"wiki-sql\"\ndescription: 'It''s for SQL: yes'\nallowed-tools: \"Read Grep\"\n---\n");

        var skill = Assert.Single(_scanner.Scan(_dir).Skills);

        Assert.Equal("wiki-sql", skill.Name);
        Assert.Equal("It's for SQL: yes", skill.Description);
        Assert.Equal(["Read", "Grep"], skill.AllowedTools);
    }

    [Fact]
    public void Folded_and_literal_blocks_are_read()
    {
        Skill(".claude", "folded", "---\nname: folded\ndescription: >\n  Turns a question\n  into SQL.\nallowed-tools:\n  - Read\n  - Bash(git status:*)\n---\n");
        Skill(".claude", "literal", "---\nname: literal\ndescription: |-\n  line one\n  line two\nallowed-tools: [Read, Glob]\n---\n");

        var skills = _scanner.Scan(_dir).Skills.ToDictionary(s => s.Name);

        Assert.Equal("Turns a question into SQL.", skills["folded"].Description);
        Assert.Equal(["Read", "Bash(git status:*)"], skills["folded"].AllowedTools);
        Assert.Equal("line one\nline two", skills["literal"].Description);
        Assert.Equal(["Read", "Glob"], skills["literal"].AllowedTools);
    }

    [Fact]
    public void List_allowed_tools_at_column_zero_are_read()
    {
        Skill(".claude", "wiki-sql", "---\nname: wiki-sql\nallowed-tools:\n- Read\n- Grep\ndescription: after list\n---\n");

        var skill = Assert.Single(_scanner.Scan(_dir).Skills);

        Assert.Equal(["Read", "Grep"], skill.AllowedTools);
        Assert.Equal("after list", skill.Description);
    }

    [Fact]
    public void Missing_frontmatter_falls_back_to_folder_name()
    {
        Skill(".claude", "notes", "# Notes skill\nNo frontmatter here.\n", fileName: "skill.md");

        var skill = Assert.Single(_scanner.Scan(_dir).Skills);

        Assert.Equal("notes", skill.Name);
        Assert.Equal(string.Empty, skill.Description);
        Assert.Empty(skill.AllowedTools);
    }

    [Fact]
    public void Unclosed_frontmatter_is_treated_as_missing()
    {
        Skill(".claude", "notes", "---\nname: other\ndescription: never closed\n");

        var skill = Assert.Single(_scanner.Scan(_dir).Skills);

        Assert.Equal("notes", skill.Name);
        Assert.Equal(string.Empty, skill.Description);
    }

    [Fact]
    public void Oversized_skill_file_is_skipped()
    {
        Skill(".claude", "big", Front("big", "sql") + new string('x', (int)WikiFolderScanner.MaxSkillFileBytes));
        Skill(".claude", "small", Front("small", "sql"));

        var skill = Assert.Single(_scanner.Scan(_dir).Skills);

        Assert.Equal("small", skill.Name);
    }

    [Fact]
    public void Hash_changes_when_the_file_changes()
    {
        var path = Skill(".claude", "wiki-sql", Front("wiki-sql", "sql"));
        var before = Assert.Single(_scanner.Scan(_dir).Skills).ContentHash;

        File.AppendAllText(path, "more\n", Encoding.UTF8);
        var after = Assert.Single(_scanner.Scan(_dir).Skills).ContentHash;

        Assert.Matches("^[0-9a-f]{64}$", before);
        Assert.NotEqual(before, after);
    }

    [Fact]
    public void Symlinked_skill_inside_the_wiki_is_kept()
    {
        var real = Path.Combine(_dir, "shared", "wiki-sql");
        Directory.CreateDirectory(real);
        File.WriteAllText(Path.Combine(real, "SKILL.md"), Front("wiki-sql", "sql"));
        Directory.CreateDirectory(Path.Combine(_dir, ".claude", "skills"));
        if (!TryLink(Path.Combine(_dir, ".claude", "skills", "wiki-sql"), real))
        {
            return; // 링크를 만들 권한이 없는 환경
        }

        Assert.Equal("wiki-sql", Assert.Single(_scanner.Scan(_dir).Skills).Name);
    }

    [Fact]
    public void Symlinked_skill_outside_the_wiki_is_skipped()
    {
        var outside = Path.Combine(Path.GetTempPath(), "oranda-wiki-out-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "SKILL.md"), Front("escape", "sql"));
            Skill(".claude", "notes", Front("notes", "plain"));
            if (!TryLink(Path.Combine(_dir, ".claude", "skills", "escape"), outside))
            {
                return;
            }

            Assert.Equal("notes", Assert.Single(_scanner.Scan(_dir).Skills).Name);
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    private static bool TryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
