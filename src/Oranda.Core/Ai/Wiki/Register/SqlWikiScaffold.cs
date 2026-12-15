using System.Text;

namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>새 개인 SQL 위키를 만들 때 고른 값(준비 창 2단계).</summary>
/// <param name="AreaName">업무 이름.</param>
/// <param name="Home">업무 홈. 이 아래 <c>SQL</c> 폴더를 만든다.</param>
/// <param name="Agent">실행 AI.</param>
/// <param name="Mode">질문 방식.</param>
/// <param name="Db">DB 종류(<c>oracle</c> 또는 <c>tibero</c>).</param>
/// <param name="Modules">모듈 이름들. 비면 <see cref="SqlWikiLayout.DefaultModule"/>.</param>
/// <param name="MainWikiFolder">참고할 팀 위키 폴더. 없으면 null.</param>
/// <param name="TimeoutSeconds">AI 실행 제한 시간(초).</param>
/// <param name="Rules">업무 규칙(자유 글). 없으면 null.</param>
public sealed record SqlWikiSetup(
    string AreaName, string Home, WikiAgentKind Agent, WikiMode Mode, string Db,
    IReadOnlyList<string> Modules, string? MainWikiFolder, int TimeoutSeconds, string? Rules);

/// <summary>이미 있는 SQL 위키를 새로 만들려 할 때.</summary>
public sealed class SqlWikiScaffoldException(string message) : Exception(message);

/// <summary>새 개인 SQL 위키의 뼈대(규칙 파일·스킬·색인·설정)를 만든다. 틀은 어셈블리에 든 리소스다.</summary>
public static class SqlWikiScaffold
{
    private static readonly string[] SkillNames = ["sql", "sql-ingest", "sql-lint"];

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>만들 상대 경로(<c>/</c> 구분). 준비 창의 미리 보기 트리용.</summary>
    public static IReadOnlyList<string> PlannedFiles(SqlWikiSetup setup)
    {
        List<string> files =
        [
            "CLAUDE.md", "AGENTS.md", SqlWikiLayout.ConfigFile, SqlWikiLayout.IndexFile, SqlWikiLayout.LogFile,
            $"{SqlWikiLayout.QueriesFolder}/.gitkeep", $"{SqlWikiLayout.ConceptsFolder}/.gitkeep", $"{SqlWikiLayout.TablesFolder}/.gitkeep",
            ".gitignore",
        ];
        foreach (var agentFolder in new[] { ".claude", ".agents" })
            foreach (var skill in SkillNames)
                files.Add($"{agentFolder}/skills/{skill}/SKILL.md");
        return files;
    }

    /// <summary><c>&lt;Home&gt;/SQL</c> 을 만들고 모두 쓴다. 이미 있고 비어 있지 않으면 예외.</summary>
    public static IReadOnlyList<string> Create(SqlWikiSetup setup) => Create(setup, DateOnly.FromDateTime(DateTime.Now));

    /// <inheritdoc cref="Create(SqlWikiSetup)"/>
    public static IReadOnlyList<string> Create(SqlWikiSetup setup, DateOnly today)
    {
        var sql = Path.Combine(setup.Home, SqlWikiLayout.FolderName);
        if (Directory.Exists(sql) && Directory.EnumerateFileSystemEntries(sql).Any())
            throw new SqlWikiScaffoldException("이미 SQL 위키가 있습니다. 「있는 위키 연결」을 고르세요.");
        return CreateMissing(sql, setup, today);
    }

    /// <summary>없는 파일만 만든다. 있는 파일은 덮지 않는다. 만든 상대 경로를 돌려준다.</summary>
    public static IReadOnlyList<string> CreateMissing(string sqlFolder, SqlWikiSetup setup) =>
        CreateMissing(sqlFolder, setup, DateOnly.FromDateTime(DateTime.Now));

    /// <inheritdoc cref="CreateMissing(string, SqlWikiSetup)"/>
    public static IReadOnlyList<string> CreateMissing(string sqlFolder, SqlWikiSetup setup, DateOnly today)
    {
        Directory.CreateDirectory(sqlFolder);
        var created = new List<string>();
        foreach (var rel in PlannedFiles(setup))
        {
            var path = Path.Combine(sqlFolder, rel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, Content(rel, setup, today), Utf8NoBom);
            created.Add(rel);
        }

        return created;
    }

    /// <summary>틀 리소스 글(자리표시 그대로). 이름은 <c>sql.SKILL.md</c> 처럼 <c>Templates</c> 폴더 안 파일 이름.</summary>
    public static string ReadTemplate(string name)
    {
        var assembly = typeof(SqlWikiScaffold).Assembly;
        var resource = $"{typeof(SqlWikiScaffold).Namespace}.Templates.{name}";
        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"틀 리소스가 없다: {resource}");
        using var reader = new StreamReader(stream, Utf8NoBom);
        return reader.ReadToEnd().Replace("\r\n", "\n");
    }

    private static string Content(string rel, SqlWikiSetup setup, DateOnly today)
    {
        if (rel.EndsWith(".gitkeep", StringComparison.Ordinal)) return string.Empty;
        if (rel == ".gitignore") return ".DS_Store\n";
        if (rel == SqlWikiLayout.ConfigFile)
        {
            var modules = setup.Modules.Count > 0 ? setup.Modules : [SqlWikiLayout.DefaultModule];
            return SqlWikiConfig.Write(new SqlWikiConfig(1, "karpathy", setup.AreaName, modules, setup.Db, setup.MainWikiFolder, setup.TimeoutSeconds));
        }

        var template = rel switch
        {
            "CLAUDE.md" or "AGENTS.md" => "CLAUDE.md",
            SqlWikiLayout.IndexFile => "index.md",
            SqlWikiLayout.LogFile => "log.md",
            _ => $"{rel.Split('/')[^2]}.SKILL.md",
        };
        return Fill(ReadTemplate(template), setup, today);
    }

    private static string Fill(string text, SqlWikiSetup setup, DateOnly today)
    {
        var modules = setup.Modules.Count > 0 ? string.Join(", ", setup.Modules) : SqlWikiLayout.DefaultModule;
        var rules = string.IsNullOrWhiteSpace(setup.Rules) ? "(없음)" : setup.Rules.Trim().Replace("\r\n", "\n");
        return text
            .Replace("{{AREA}}", setup.AreaName, StringComparison.Ordinal)
            .Replace("{{DB}}", setup.Db, StringComparison.Ordinal)
            .Replace("{{MODULES}}", modules, StringComparison.Ordinal)
            .Replace("{{TODAY}}", today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{{RULES}}", rules, StringComparison.Ordinal);
    }
}
