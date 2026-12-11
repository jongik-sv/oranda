using System.Security.Cryptography;
using System.Text;
using Oranda.Core.Composition;

namespace Oranda.Core.Ai.Wiki;

/// <summary>
/// 위키 폴더를 살핀다(설계 2026-12-10-llm-wiki-connection §2). <c>.claude/skills/&lt;이름&gt;/SKILL.md</c>(Claude Code)·
/// <c>.agents/skills/&lt;이름&gt;/SKILL.md</c>(Codex) 스킬과, 맨 위부터 두 단계 아래 폴더까지의 <c>index.md</c> 를 찾는다
/// (사용자 결정 2026-12-11: 스킬은 맨 위에, index.md 는 <c>modules/&lt;x&gt;/index.md</c> 처럼 하위 폴더에만 있는 위키도 있다).
/// 폴더가 없거나 읽을 수 없으면 빈 결과를 돌려주고 예외를 내지 않는다. 스킬 하나를 읽지 못해도 나머지는 돌려준다.
/// 위키 밖을 가리키는 심볼릭 링크(폴더·SKILL.md)는 따라가지 않는다. 1 MiB 를 넘는 SKILL.md 는 건너뛴다.
/// </summary>
[OrandaService(typeof(IWikiFolderScanner))]
public sealed class WikiFolderScanner : IWikiFolderScanner
{
    /// <summary>SKILL.md 크기 상한(바이트). 넘으면 건너뛴다.</summary>
    public const long MaxSkillFileBytes = 1024 * 1024;

    /// <summary>찾는 index.md 의 최대 개수. 넘으면 앞의 것(맨 위 → 경로 순)만 둔다.</summary>
    public const int MaxIndexFiles = 50;

    /// <summary>index.md 를 찾을 하위 폴더 깊이(맨 위 = 0).</summary>
    public const int MaxIndexDepth = 2;

    private const int MaxLinkDepth = 40;

    private const string IndexFileName = "index.md";

    private static readonly string[] SqlWords = ["sql", "쿼리", "query"];

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    public WikiFolderScan Scan(string folder)
    {
        string root;
        try
        {
            root = Normalize(folder);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException)
        {
            return new WikiFolderScan(folder ?? string.Empty, [], []);
        }

        if (!SafeDirectoryExists(root))
        {
            return new WikiFolderScan(root, [], []);
        }

        var context = new ScanContext(root);
        var skills = new List<WikiSkill>();
        skills.AddRange(ScanSkills(context, [".claude", "skills"], WikiAgentKind.ClaudeCode));
        skills.AddRange(ScanSkills(context, [".agents", "skills"], WikiAgentKind.Codex));

        var ordered = skills
            .OrderBy(s => IsSqlSkill(s) ? 0 : 1)
            .ThenBy(s => s.Agent)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.SkillFilePath, StringComparer.Ordinal)
            .ToList();

        return new WikiFolderScan(root, ordered, FindIndexFiles(context));
    }

    /// <summary>이름이나 설명에 sql·쿼리·query 가 들었다(대소문자 무시). 이런 스킬을 앞에 둔다.</summary>
    internal static bool IsSqlSkill(WikiSkill skill) =>
        SqlWords.Any(w => skill.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || skill.Description.Contains(w, StringComparison.OrdinalIgnoreCase));

    // 절대 경로로 바꾸고 끝 구분자를 뗀다(루트 "/" 같은 경우는 그대로 둔다).
    private static string Normalize(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            throw new ArgumentException("폴더가 비었다.", nameof(folder));
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    }

    private static bool SafeDirectoryExists(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception ex) when (IsIoFailure(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// 맨 위와 <see cref="MaxIndexDepth"/> 단계 아래 폴더까지의 index.md(대소문자 무시)를 상대 경로로 모은다. 숨은 폴더(<c>.</c> 로 시작)·<c>node_modules</c>·
    /// 위키 밖을 가리키는 링크 폴더는 들어가지 않는다. 맨 위의 것이 먼저, 그다음 경로 순으로 <see cref="MaxIndexFiles"/> 개까지.
    /// 읽지 못하는 폴더는 건너뛴다.
    /// </summary>
    private static List<string> FindIndexFiles(ScanContext context)
    {
        var found = new List<string>();
        Walk([], 0);
        return found
            .OrderBy(p => WikiIndexPath.IsTopLevel(p) ? 0 : 1)
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p, StringComparer.Ordinal)
            .Take(MaxIndexFiles)
            .ToList();

        void Walk(string[] segments, int depth)
        {
            var dir = Path.Combine([context.Root, .. segments]);
            try
            {
                found.AddRange(Directory.EnumerateFiles(dir)
                    .Select(Path.GetFileName)
                    .Where(n => string.Equals(n, IndexFileName, StringComparison.OrdinalIgnoreCase))
                    .Where(n => context.IsInside(Path.Combine(dir, n!), [.. segments, n!]))
                    .Select(n => string.Join('/', [.. segments, n!])));
                if (depth >= MaxIndexDepth)
                {
                    return;
                }

                foreach (var child in Directory.EnumerateDirectories(dir).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToList())
                {
                    if (child.StartsWith('.') || string.Equals(child, "node_modules", StringComparison.OrdinalIgnoreCase)
                        || !context.IsInside(Path.Combine(dir, child), [.. segments, child]))
                    {
                        continue;
                    }

                    Walk([.. segments, child], depth + 1);
                }
            }
            catch (Exception ex) when (IsIoFailure(ex))
            {
                // 이 폴더만 건너뛴다.
            }
        }
    }

    private static List<WikiSkill> ScanSkills(ScanContext context, string[] segments, WikiAgentKind agent)
    {
        var skillsRoot = Path.Combine([context.Root, .. segments]);
        string[] folders;
        try
        {
            if (!Directory.Exists(skillsRoot) || !context.IsInside(skillsRoot, segments))
            {
                return [];
            }

            folders = Directory.GetDirectories(skillsRoot);
        }
        catch (Exception ex) when (IsIoFailure(ex))
        {
            return [];
        }

        var found = new List<WikiSkill>();
        foreach (var dir in folders)
        {
            try
            {
                var name = Path.GetFileName(dir);
                if (!context.IsInside(dir, [.. segments, name]))
                {
                    continue;
                }

                if (ReadSkill(context, dir, [.. segments, name], agent) is { } skill)
                {
                    found.Add(skill);
                }
            }
            catch (Exception ex) when (IsIoFailure(ex))
            {
                // 이 스킬만 건너뛴다.
            }
        }

        return found;
    }

    private static WikiSkill? ReadSkill(ScanContext context, string dir, string[] segments, WikiAgentKind agent)
    {
        // 정확히 SKILL.md 인 것을 먼저, 그다음 대소문자만 다른 것(정렬해 늘 같은 것을 고른다).
        var file = Directory.EnumerateFiles(dir)
            .Where(f => string.Equals(Path.GetFileName(f), "SKILL.md", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => string.Equals(Path.GetFileName(f), "SKILL.md", StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(f => f, StringComparer.Ordinal)
            .FirstOrDefault();
        if (file is null || !context.IsInside(file, [.. segments, Path.GetFileName(file)]))
        {
            return null;
        }

        byte[] bytes;
        using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            if (stream.Length > MaxSkillFileBytes)
            {
                return null;
            }

            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false).GetString(bytes).TrimStart('﻿');
        var front = SkillFrontmatter.Parse(text);
        var name = string.IsNullOrWhiteSpace(front.Name) ? Path.GetFileName(dir) : front.Name.Trim();
        return new WikiSkill(name, front.Description?.Trim() ?? string.Empty, file, agent, front.AllowedTools, hash);
    }

    private static bool IsIoFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException;

    /// <summary>
    /// 링크 검사. 링크가 없는 경로는 만든 방식대로 위키 안이다. 길에 링크가 하나라도 있으면 실제 경로를 풀어 위키의 실제 경로 아래인지 본다
    /// (macOS 의 <c>/var</c> → <c>/private/var</c> 처럼 위키 폴더 자체가 링크 밑에 있어도 맞게 비교한다).
    /// </summary>
    private sealed class ScanContext(string root)
    {
        private string? _realRoot;

        public string Root { get; } = root;

        public bool IsInside(string path, string[] segments)
        {
            if (!HasLink(segments))
            {
                return true;
            }

            _realRoot ??= RealPath(Root, 0);
            var real = RealPath(path, 0);
            if (_realRoot is null || real is null)
            {
                return false;
            }

            var prefix = _realRoot.EndsWith(Path.DirectorySeparatorChar) ? _realRoot : _realRoot + Path.DirectorySeparatorChar;
            return real.StartsWith(prefix, PathComparison);
        }

        private bool HasLink(string[] segments)
        {
            var current = Root;
            foreach (var segment in segments)
            {
                current = Path.Combine(current, segment);
                if (LinkTarget(current) is not null)
                {
                    return true;
                }
            }

            return false;
        }

        private static string? LinkTarget(string path)
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            return info.LinkTarget;
        }

        // 각 단계의 링크를 풀어 실제 절대 경로를 만든다. 풀 수 없거나 너무 깊으면 null.
        private static string? RealPath(string fullPath, int depth)
        {
            if (depth > MaxLinkDepth)
            {
                return null;
            }

            var rootPart = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(rootPart))
            {
                return null;
            }

            var current = rootPart;
            var rest = fullPath[rootPart.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            foreach (var segment in rest)
            {
                var next = Path.Combine(current, segment);
                FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
                if (info.LinkTarget is not null)
                {
                    var target = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (target is null)
                    {
                        return null;
                    }

                    next = RealPath(Path.GetFullPath(target.FullName), depth + 1);
                    if (next is null)
                    {
                        return null;
                    }
                }

                current = next;
            }

            return Path.TrimEndingDirectorySeparator(current);
        }
    }
}

/// <summary>
/// SKILL.md 맨 앞 YAML frontmatter 의 작은 판독기. 첫 줄 <c>---</c> 부터 다음 <c>---</c> 줄까지에서
/// <c>name</c>·<c>description</c>·<c>allowed-tools</c> 만 읽는다. 따옴표(" ')·접기/그대로 블록(<c>&gt;</c>·<c>|</c>)·
/// 목록(<c>- Read</c>)·흐름 목록(<c>[Read, Grep]</c>)·쉼표/공백으로 나눈 글을 받는다. 그 밖의 YAML 은 무시한다.
/// </summary>
internal static class SkillFrontmatter
{
    internal sealed record Result(string? Name, string? Description, IReadOnlyList<string> AllowedTools);

    public static Result Parse(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        if (lines.Length == 0 || lines[0].TrimEnd() != "---")
        {
            return new Result(null, null, []);
        }

        var end = -1;
        for (var i = 1; i < lines.Length; i++)
        {
            if (lines[i].TrimEnd() == "---")
            {
                end = i;
                break;
            }
        }

        if (end < 0)
        {
            return new Result(null, null, []);
        }

        string? name = null;
        string? description = null;
        IReadOnlyList<string> tools = [];
        var index = 1;
        while (index < end)
        {
            var line = lines[index];
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (line.Length == 0 || char.IsWhiteSpace(line[0]) || line[0] == '#' || colon <= 0)
            {
                index++;
                continue;
            }

            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            index++;

            // 이 키에 딸린 들여쓴 줄(블록 글·목록)을 모은다.
            var start = index;
            while (index < end && (lines[index].Length == 0 || char.IsWhiteSpace(lines[index][0]) || IsListItem(lines[index])))
            {
                index++;
            }

            var block = lines[start..index];
            switch (key.ToLowerInvariant())
            {
                case "name":
                    name = Scalar(value, block);
                    break;
                case "description":
                    description = Scalar(value, block);
                    break;
                case "allowed-tools":
                    tools = Tools(value, block);
                    break;
            }
        }

        return new Result(name, description, tools);
    }

    private static bool IsListItem(string line) => line.StartsWith("- ", StringComparison.Ordinal) || line == "-";

    private static string Scalar(string value, string[] block)
    {
        if (value.Length > 0 && (value[0] == '>' || value[0] == '|'))
        {
            return BlockScalar(folded: value[0] == '>', block);
        }

        if (value.Length == 0)
        {
            // 값이 다음 줄로 넘어간 평문: 들여쓴 줄을 공백으로 잇는다.
            return string.Join(' ', block.Select(l => l.Trim()).Where(l => l.Length > 0));
        }

        if (value[0] is '"' or '\'')
        {
            return Unquote(value);
        }

        // 여러 줄 평문(다음 줄이 들여써 이어짐).
        var more = block.Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        return more.Count == 0 ? value : value + " " + string.Join(' ', more);
    }

    private static string BlockScalar(bool folded, string[] block)
    {
        var lines = block.ToList();
        while (lines.Count > 0 && lines[^1].Trim().Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        var indent = lines.Where(l => l.Trim().Length > 0).Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();
        var body = lines.Select(l => l.Length >= indent ? l[indent..] : l.TrimStart()).ToList();
        if (!folded)
        {
            return string.Join('\n', body).TrimEnd();
        }

        // 접기: 이어진 줄은 공백으로, 빈 줄은 줄바꿈으로.
        var sb = new StringBuilder();
        var pendingBreak = false;
        foreach (var line in body)
        {
            if (line.Trim().Length == 0)
            {
                sb.Append('\n');
                pendingBreak = true;
                continue;
            }

            if (sb.Length > 0 && !pendingBreak)
            {
                sb.Append(' ');
            }

            sb.Append(line.TrimEnd());
            pendingBreak = false;
        }

        return sb.ToString().TrimEnd();
    }

    private static string Unquote(string value)
    {
        var quote = value[0];
        var close = value.LastIndexOf(quote);
        var inner = close > 0 ? value[1..close] : value[1..];
        return quote == '\''
            ? inner.Replace("''", "'", StringComparison.Ordinal)
            : inner.Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);
    }

    private static List<string> Tools(string value, string[] block)
    {
        if (value.Length == 0)
        {
            // YAML 목록: "- Read" 줄들(들여써도 된다).
            return block
                .Select(l => l.Trim())
                .Where(l => l.StartsWith('-'))
                .Select(l => Clean(l[1..]))
                .Where(t => t.Length > 0)
                .ToList();
        }

        if (value.StartsWith('[') && value.EndsWith(']'))
        {
            value = value[1..^1];
        }
        else if (value[0] is '"' or '\'')
        {
            value = Unquote(value);
        }

        return Split(value);
    }

    // 쉼표나 공백으로 나눈다. 괄호 안(예: Bash(git status:*))은 나누지 않는다.
    private static List<string> Split(string value)
    {
        var items = new List<string>();
        var sb = new StringBuilder();
        var depth = 0;
        foreach (var c in value)
        {
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')' && depth > 0)
            {
                depth--;
            }

            if (depth == 0 && (c == ',' || char.IsWhiteSpace(c)))
            {
                Add();
                continue;
            }

            sb.Append(c);
        }

        Add();
        return items;

        void Add()
        {
            var item = Clean(sb.ToString());
            if (item.Length > 0)
            {
                items.Add(item);
            }

            sb.Clear();
        }
    }

    private static string Clean(string item)
    {
        item = item.Trim();
        return item.Length >= 2 && item[0] is '"' or '\'' && item[^1] == item[0] ? item[1..^1].Trim() : item;
    }
}
