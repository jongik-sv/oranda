using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Oranda.Core.Ai.Manual;

/// <summary>매뉴얼 한 절(h2 또는 h3). h2 절의 <see cref="Text"/> 에는 그 아래 h3 글도 든다.</summary>
/// <param name="Page">쪽 키(<c>settings/options</c>).</param>
/// <param name="PageTitle">쪽 제목.</param>
/// <param name="Heading">절 제목. h2 앞의 글은 쪽 제목.</param>
/// <param name="Level">1 = h2 앞의 글, 2 = h2, 3 = h3.</param>
/// <param name="Anchor"><see cref="OrandaManual.Anchor"/> 로 만든 앵커. 레벨 1 은 빈 글.</param>
/// <param name="Url">절 주소(레벨 1 은 쪽 주소).</param>
/// <param name="Text">그림 줄·머리말을 뺀 글. 상대 링크는 공개 주소로 바꿨다.</param>
public sealed record ManualSection(string Page, string PageTitle, string Heading, int Level, string Anchor, string Url, string Text);

/// <summary>매뉴얼 쪽 하나.</summary>
public sealed record ManualPage(string Page, string Title, string Description, string Url, IReadOnlyList<ManualSection> Sections);

/// <summary>
/// 앱에 포함 리소스(<c>manual/…</c>)로 넣은 매뉴얼 본문(<c>site/src/content/docs</c>). 앱 안 AI 가 답할 때 읽는다.
/// 처음 쓸 때 한 번 읽고(앱 시작에는 아무것도 읽지 않는다) 스레드에 안전하다. 쪽 집합·주소 규칙은 <c>tools/manual-index/gen.py</c> 와 같다:
/// <c>draft: true</c> 쪽은 빼고, <c>index</c> 쪽은 폴더 이름, 코드 블록 안의 <c>##</c> 은 제목이 아니다.
/// </summary>
public static partial class ManualLibrary
{
    private const string ResourcePrefix = "manual/";

    private static readonly Lazy<IReadOnlyList<ManualPage>> Loaded = new(() => Load(), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>draft 를 뺀 쪽 전부(<see cref="OrandaManual.All"/> 과 같은 쪽 집합, 쪽 키 순).</summary>
    public static IReadOnlyList<ManualPage> Pages => Loaded.Value;

    /// <summary>쪽 키(<c>settings/options</c>)로 쪽을 찾는다.</summary>
    public static ManualPage? FindPage(string page) =>
        Pages.FirstOrDefault(p => string.Equals(p.Page, page, StringComparison.Ordinal));

    /// <summary>쪽 안에서 제목이 같은 절을 찾는다(정확히 같은 글 먼저, 없으면 대소문자·앞뒤 공백 무시).</summary>
    public static ManualSection? FindSection(string page, string heading)
    {
        var sections = FindPage(page)?.Sections;
        if (sections is null)
        {
            return null;
        }

        return sections.FirstOrDefault(s => string.Equals(s.Heading, heading, StringComparison.Ordinal))
            ?? sections.FirstOrDefault(s => string.Equals(s.Heading, heading?.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>글 하나를 쪽으로 읽는다(시험도 쓴다). <paramref name="page"/> 는 쪽 키.</summary>
    public static ManualPage Parse(string page, string markdown)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(markdown);

        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var (meta, bodyStart) = ReadFrontMatter(lines);
        var title = meta.GetValueOrDefault("title") is { Length: > 0 } t ? t : page;
        var description = meta.GetValueOrDefault("description") ?? "";
        var pageUrl = PageUrl(page);

        var sections = new List<Pending>();
        var current = new Pending(title, 1);
        sections.Add(current);
        Pending? currentH2 = null;
        string? fence = null;

        for (var i = bodyStart; i < lines.Length; i++)
        {
            var line = lines[i];
            var m = FenceRegex().Match(line);
            if (m.Success)
            {
                var run = m.Groups[1].Value;
                if (fence is null)
                {
                    fence = run;
                }
                else if (run[0] == fence[0] && run.Length >= fence.Length && m.Groups[2].Value.Trim().Length == 0)
                {
                    fence = null;
                }

                Append(line);
                continue;
            }

            if (fence is null)
            {
                if (line.StartsWith("## ", StringComparison.Ordinal))
                {
                    current = currentH2 = new Pending(line[3..].Trim(), 2);
                    sections.Add(current);
                    continue;
                }

                if (line.StartsWith("### ", StringComparison.Ordinal))
                {
                    currentH2?.Lines.Add(line);
                    current = new Pending(line[4..].Trim(), 3);
                    sections.Add(current);
                    continue;
                }

                if (ImageLineRegex().IsMatch(line) || ImportLineRegex().IsMatch(line) || ComponentLineRegex().IsMatch(line))
                {
                    continue;
                }

                line = RewriteLinks(line, pageUrl);
            }

            Append(line);
        }

        var result = new List<ManualSection>();
        foreach (var s in sections)
        {
            var text = string.Join("\n", s.Lines).Trim('\n', ' ', '\t');
            if (s.Level == 1)
            {
                if (text.Length > 0)
                {
                    result.Add(new ManualSection(page, title, title, 1, "", pageUrl, text));
                }

                continue;
            }

            var anchor = OrandaManual.Anchor(s.Heading);
            result.Add(new ManualSection(page, title, s.Heading, s.Level, anchor, pageUrl + "#" + anchor, text));
        }

        return new ManualPage(page, title, description, pageUrl, result);

        void Append(string text)
        {
            current.Lines.Add(text);
            // h3 글은 소속 h2 의 글에도 든다.
            if (current.Level == 3)
            {
                currentH2?.Lines.Add(text);
            }
        }
    }

    private sealed class Pending(string heading, int level)
    {
        public string Heading { get; } = heading;

        public int Level { get; } = level;

        public List<string> Lines { get; } = [];
    }

    private static string PageUrl(string page) => OrandaManual.BaseUrl + "/" + (page.Length == 0 ? "" : page + "/");

    private static (Dictionary<string, string> Meta, int BodyStart) ReadFrontMatter(string[] lines)
    {
        var meta = new Dictionary<string, string>(StringComparer.Ordinal);
        if (lines.Length == 0 || lines[0].Trim() != "---")
        {
            return (meta, 0);
        }

        var i = 1;
        for (; i < lines.Length && lines[i].Trim() != "---"; i++)
        {
            var m = MetaRegex().Match(lines[i]);
            if (m.Success)
            {
                meta[m.Groups[1].Value] = Unquote(m.Groups[2].Value);
            }
        }

        return (meta, Math.Min(i + 1, lines.Length));
    }

    private static string Unquote(string value)
    {
        value = value.Trim();
        if (value.Length >= 2 && value[0] == value[^1] && value[0] is '\'' or '"')
        {
            var inner = value[1..^1];
            return value[0] == '\'' ? inner.Replace("''", "'") : inner.Replace("\\\"", "\"");
        }

        return value;
    }

    private static string RewriteLinks(string line, string pageUrl) =>
        line.Contains("](", StringComparison.Ordinal)
            ? LinkRegex().Replace(line, m =>
            {
                var target = m.Groups[1].Value;
                if (target.StartsWith('#') || target.Contains("://", StringComparison.Ordinal) || target.StartsWith("mailto:", StringComparison.Ordinal))
                {
                    return m.Value;
                }

                return Uri.TryCreate(new Uri(pageUrl), target, out var abs) ? "](" + abs.ToString() + m.Groups[2].Value + ")" : m.Value;
            })
            : line;

    private static List<ManualPage> Load()
    {
        var assembly = typeof(ManualLibrary).Assembly;
        var pages = new List<ManualPage>();
        foreach (var raw in assembly.GetManifestResourceNames())
        {
            var name = raw.Replace('\\', '/');
            if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var rel = name[ResourcePrefix.Length..];
            var markdown = ReadResource(assembly, raw);
            var (meta, _) = ReadFrontMatter(markdown.Replace("\r\n", "\n").Split('\n'));
            if (string.Equals(meta.GetValueOrDefault("draft"), "true", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var slug = Regex.Replace(rel, @"\.mdx?$", "");
            slug = Regex.Replace(slug, "(^|/)index$", "");
            pages.Add(Parse(slug, markdown));
        }

        pages.Sort((a, b) => string.CompareOrdinal(a.Page, b.Page));
        return pages;
    }

    internal static string ReadResource(Assembly assembly, string resourceName)
    {
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"포함 리소스를 찾을 수 없다: {resourceName}");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    [GeneratedRegex(@"^ {0,3}(`{3,}|~{3,})(.*)$")]
    private static partial Regex FenceRegex();

    [GeneratedRegex(@"^([A-Za-z_]+):\s*(.*)$")]
    private static partial Regex MetaRegex();

    [GeneratedRegex(@"^\s*!\[[^\]]*\]\([^)]*\)\s*$")]
    private static partial Regex ImageLineRegex();

    [GeneratedRegex(@"^(import|export)\s")]
    private static partial Regex ImportLineRegex();

    [GeneratedRegex(@"^\s*<[A-Z][\w.]*[^>]*/>\s*$")]
    private static partial Regex ComponentLineRegex();

    [GeneratedRegex(@"\]\(([^)\s]+)((?:\s+""[^""]*"")?)\)")]
    private static partial Regex LinkRegex();
}
