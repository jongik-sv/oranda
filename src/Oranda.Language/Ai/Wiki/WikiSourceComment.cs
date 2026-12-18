using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Oranda.Language.Lexing;

namespace Oranda.Language.Ai.Wiki;

/// <summary>
/// 위키 답의 SQL 에 출처 주석이 없을 때 Oranda 가 대신 붙이는 출처 주석(사용자 결정 2026-12-18). 재료는 이번 차례에 위키 AI 가 Read 도구로 읽은 파일이다.
/// <para>
/// 경로는 늘 위키 폴더 기준 상대 경로로 적는다: 주 위키(실행 폴더)의 파일은 그대로, 개인 SQL 위키·참고 위키의 파일은 「이름:경로」.
/// 어느 위키 폴더에도 없는 파일·숨은 폴더(<c>.claude</c>·<c>.oranda</c> 등)·안내 파일(index.md 등)·md·sql 이 아닌 파일(스킬의 스크립트)은 쓰지 않는다.
/// 그래서 절대 경로가 SQL 에 남지 않는다.
/// </para>
/// </summary>
public static partial class WikiSourceComment
{
    /// <summary>출처 주석의 첫머리(AI 지시 <see cref="WikiPrompt.SourcesInstruction"/> 와 같다).</summary>
    public const string Head = "/* 출처";

    /// <summary>Oranda 가 채운 출처 주석의 첫 줄(AI 가 쓴 것과 가른다).</summary>
    public const string FilledHead = Head + " (위키가 읽은 파일 · Oranda 가 채움)";

    /// <summary>파일 줄의 최대 수. 넘으면 「그 밖에 n개」 한 줄로 줄인다.</summary>
    public const int MaxFiles = 8;

    private static readonly string[] SkippedNames = ["index.md", "log.md", "claude.md", "agents.md", "readme.md"];

    /// <summary>SQL 앞머리(첫 문장 글 앞)의 주석 가운데 출처 주석(<c>/* 출처</c> 로 시작)이 있는가.</summary>
    public static bool HasSources(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return false;
        }

        foreach (var token in SqlLexer.Tokenize(sql))
        {
            if (token.Kind != TokenKind.Comment)
            {
                return false;
            }

            if (sql.AsSpan(token.Start, token.Length).TrimStart().StartsWith(Head, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Read 도구 호출의 인자(입력 JSON, 길면 잘린 글)에서 파일 경로. Read 가 아니거나 경로가 없으면 null.</summary>
    public static string? ReadPath(string toolName, string? arguments)
    {
        if (!string.Equals(toolName, "Read", StringComparison.Ordinal) || string.IsNullOrEmpty(arguments)
            || FilePathPattern().Match(arguments) is not { Success: true } match)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<string>("\"" + match.Groups[1].Value + "\"");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 읽은 파일로 출처 주석을 만든다. 쓸 파일이 하나도 없으면 null(주석을 붙이지 않는다).
    /// 줄은 원본 쿼리(<c>queries/</c>) → 테이블 설명(<c>tables/</c>) → 용어 설명(<c>concepts/</c>) → 그 밖의 위키 페이지 차례이고, 같은 무리 안에서는 읽은 차례다.
    /// </summary>
    /// <param name="readFiles">읽은 파일의 경로(읽은 차례, 같은 파일이 여러 번 있어도 된다).</param>
    /// <param name="mainFolder">주 위키(실행 폴더). 그 안의 파일은 이름 없이 적는다.</param>
    /// <param name="others">개인 SQL 위키·참고 위키(이름과 폴더). 그 안의 파일은 「이름:경로」. 주 위키와 같은 폴더는 주 위키로 본다.</param>
    public static string? Build(IEnumerable<string> readFiles, string mainFolder, IReadOnlyList<WikiPromptWiki> others)
    {
        ArgumentNullException.ThrowIfNull(readFiles);
        ArgumentNullException.ThrowIfNull(mainFolder);
        ArgumentNullException.ThrowIfNull(others);

        var lines = new List<(int Group, string Text)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in readFiles)
        {
            if (Locate(file, mainFolder, others) is not { } located || !seen.Add(located.Shown))
            {
                continue;
            }

            lines.Add(located.Group switch
            {
                0 => (0, " - 원본 쿼리: " + located.Shown),
                1 => (1, " - 테이블 설명: " + located.Shown),
                2 => (2, " - 용어 설명: " + located.Shown),
                _ => (3, " - 위키 페이지: " + located.Shown),
            });
        }

        if (lines.Count == 0)
        {
            return null;
        }

        var ordered = lines.Select((line, index) => (line, index)).OrderBy(x => x.line.Group).ThenBy(x => x.index).Select(x => x.line.Text).ToList();
        var text = new StringBuilder(FilledHead).Append('\n');
        foreach (var line in ordered.Take(MaxFiles))
        {
            text.Append(line).Append('\n');
        }

        if (ordered.Count > MaxFiles)
        {
            text.Append(" - 그 밖에 ").Append(ordered.Count - MaxFiles).Append("개\n");
        }

        return text.Append("*/").ToString();
    }

    /// <summary>SQL 맨 앞에 출처 주석을 붙인다.</summary>
    public static string Prepend(string sql, string comment)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(comment);
        return comment + "\n" + sql.TrimStart('\r', '\n');
    }

    /// <summary>파일이 어느 위키의 어떤 페이지인가. 쓰지 않을 파일이면 null.</summary>
    private static (int Group, string Shown)? Locate(string file, string mainFolder, IReadOnlyList<WikiPromptWiki> others)
    {
        if (string.IsNullOrWhiteSpace(file))
        {
            return null;
        }

        string? relative;
        string? owner = null;
        if ((relative = Relative(file, mainFolder)) is null)
        {
            foreach (var wiki in others)
            {
                if ((relative = Relative(file, wiki.Folder)) is not null)
                {
                    owner = wiki.Name;
                    break;
                }
            }
        }

        if (relative is null)
        {
            return null;
        }

        var parts = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var name = parts.Length == 0 ? string.Empty : parts[^1];
        var extension = Path.GetExtension(name);
        if (parts.Length == 0 || parts.Any(p => p.StartsWith('.'))
            || SkippedNames.Contains(name.ToLowerInvariant())
            || !(extension.Equals(".md", StringComparison.OrdinalIgnoreCase) || extension.Equals(".sql", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var folders = parts[..^1];
        var group = folders.Contains("queries", StringComparer.OrdinalIgnoreCase) ? 0
            : folders.Contains("tables", StringComparer.OrdinalIgnoreCase) ? 1
            : folders.Contains("concepts", StringComparer.OrdinalIgnoreCase) ? 2
            : 3;
        var shown = string.Join('/', parts);
        return (group, owner is null ? shown : owner + ":" + shown);
    }

    /// <summary>폴더 안의 파일이면 그 폴더 기준 상대 경로(<c>/</c> 로 이음). 아니면 null. 한글의 풀어 쓴 꼴(macOS)을 맞추고 Linux 밖에서는 대소문자를 무시한다.</summary>
    private static string? Relative(string file, string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return null;
        }

        var root = Comparable(folder);
        var path = Comparable(file);
        if (!root.EndsWith('/'))
        {
            root += "/";
        }

        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return path.Length > root.Length && path.StartsWith(root, comparison) ? path[root.Length..] : null;

        static string Comparable(string path) => path.Trim().Replace('\\', '/').Normalize(NormalizationForm.FormC);
    }

    /// <summary>Read 도구 입력의 <c>"file_path": "…"</c>.</summary>
    [GeneratedRegex("\"file_path\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.CultureInvariant)]
    private static partial Regex FilePathPattern();
}
