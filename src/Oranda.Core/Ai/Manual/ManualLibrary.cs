using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Oranda.Core.Ai.Manual;

/// <summary>매뉴얼 한 절(h2 또는 h3). h2 절의 <see cref="Text"/> 에는 그 아래 h3 글도 든다.</summary>
/// <param name="Page">쪽 키(<c>settings/options</c>).</param>
/// <param name="PageTitle">쪽 제목.</param>
/// <param name="Heading">절 제목. h2 앞의 글은 쪽 제목.</param>
/// <param name="Level">1 = h2 앞의 글, 2 = h2, 3 = h3.</param>
/// <param name="Anchor">사이트의 앵커: <see cref="OrandaManual.Anchor"/> 로 만들고, 쪽에 같은 제목이 또 나오면 <c>-1</c>, <c>-2</c> 를 붙인다. 레벨 1 은 빈 글.</param>
/// <param name="Url">절 주소(레벨 1 은 쪽 주소).</param>
/// <param name="Text">그림 줄·머리말을 뺀 글. 상대 링크는 공개 주소로 바꿨다.</param>
public sealed record ManualSection(string Page, string PageTitle, string Heading, int Level, string Anchor, string Url, string Text)
{
    /// <summary>h3 가 든 h2 의 제목. h2 이거나 앞에 h2 가 없으면 null.</summary>
    public string? Parent { get; init; }
}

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

    /// <summary>쪽 안에서 제목이 같은 첫 절을 찾는다(정확히 같은 글 먼저, 없으면 대소문자·앞뒤 공백 무시). 같은 제목이 또 있는지는 <see cref="FindSections"/> 가 안다.</summary>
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

    /// <summary>
    /// 쪽 안에서 절을 찾는다: 제목(같은 제목이 여럿이면 모두), <see cref="NameOf"/> 의 이름(「Lock 모니터 &gt; 오른쪽 탭」), 앵커(<c>오른쪽-탭-1</c>, 주소에서 옮긴 것도) 순.
    /// <c>#</c> 으로 시작하면 앵커로만 본다. 없으면 빈 목록.
    /// </summary>
    public static IReadOnlyList<ManualSection> FindSections(ManualPage page, string asked)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(asked);

        var name = asked.Trim();
        if (!name.StartsWith('#'))
        {
            foreach (var comparison in new[] { StringComparison.Ordinal, StringComparison.OrdinalIgnoreCase })
            {
                if (page.Sections.Where(s => string.Equals(s.Heading, name, comparison)).ToList() is { Count: > 0 } titled)
                {
                    return titled;
                }
            }

            if (page.Sections.Where(s => s.Parent is { } parent && string.Equals(PathOf(parent, s.Heading), name, StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } placed)
            {
                return placed;
            }
        }

        var anchor = OrandaManual.Anchor(Uri.UnescapeDataString(name.TrimStart('#')));
        return anchor.Length == 0 ? [] : [.. page.Sections.Where(s => string.Equals(s.Anchor, anchor, StringComparison.Ordinal))];
    }

    /// <summary>이 쪽에서 이 절 하나만 가리키는 이름: 하나뿐인 제목은 그대로, 되풀이되면 위 h2 를 붙이고(「Lock 모니터 &gt; 오른쪽 탭」), 그래도 겹치면 <c>#앵커</c>.</summary>
    public static string NameOf(ManualPage page, ManualSection section)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(section);

        var same = page.Sections.Where(s => string.Equals(s.Heading, section.Heading, StringComparison.OrdinalIgnoreCase)).ToList();
        if (same.Count <= 1)
        {
            return section.Heading;
        }

        return section.Parent is { } parent && same.Count(s => string.Equals(s.Parent, parent, StringComparison.OrdinalIgnoreCase)) == 1
            ? PathOf(parent, section.Heading)
            : "#" + section.Anchor;
    }

    private static string PathOf(string parent, string heading) => parent + " > " + heading;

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
        var slugs = new Dictionary<string, int>(StringComparer.Ordinal);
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
                    current = currentH2 = new Pending(line[3..].Trim(), 2) { Anchor = Slug(line[3..]) };
                    sections.Add(current);
                    continue;
                }

                if (line.StartsWith("### ", StringComparison.Ordinal))
                {
                    currentH2?.Lines.Add(line);
                    current = new Pending(line[4..].Trim(), 3) { Anchor = Slug(line[4..]), Parent = currentH2?.Heading };
                    sections.Add(current);
                    continue;
                }

                if (OtherHeadingRegex().Match(line) is { Success: true } other)
                {
                    Slug(other.Groups[1].Value); // 절로 나누지는 않지만 사이트는 이 제목도 세어 번호를 붙인다
                }

                if (ImageLineRegex().IsMatch(line) || ImportLineRegex().IsMatch(line) || ComponentLineRegex().IsMatch(line))
                {
                    continue;
                }

                line = RewriteLinks(StripInlinePictures(line), pageUrl);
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

            result.Add(new ManualSection(page, title, s.Heading, s.Level, s.Anchor, pageUrl + "#" + s.Anchor, text) { Parent = s.Parent });
        }

        return new ManualPage(page, title, description, pageUrl, result);

        // 사이트가 쓰는 github-slugger 와 같은 번호 붙이기: 이미 쓴 앵커면 안 쓴 것이 나올 때까지 수를 올린다.
        string Slug(string heading)
        {
            var first = OrandaManual.Anchor(heading);
            var anchor = first;
            while (slugs.ContainsKey(anchor))
            {
                slugs[first]++;
                anchor = first + "-" + slugs[first].ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            slugs[anchor] = 0;
            return anchor;
        }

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

        public string Anchor { get; init; } = "";

        public string? Parent { get; init; }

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
                if (target.Contains("://", StringComparison.Ordinal) || target.StartsWith("mailto:", StringComparison.Ordinal))
                {
                    return m.Value;
                }

                return Uri.TryCreate(new Uri(pageUrl), target, out var abs) ? "](" + KeepKorean(abs.AbsoluteUri) + m.Groups[2].Value + ")" : m.Value;
            })
            : line;

    /// <summary>줄 가운데 그림 <c>![설명](rel.png)</c> 은 괄호 안 글만 남긴다(그림은 AI 에 쓸모없다).</summary>
    private static string StripInlinePictures(string line) =>
        line.Contains("![", StringComparison.Ordinal) ? PictureRegex().Replace(line, m => m.Groups[1].Value) : line;

    /// <summary>AbsoluteUri 는 한글도 %XX 로 쓴다. 절 주소(<see cref="ManualSection.Url"/>)는 한글 그대로이므로, 한글 부분만 되돌리고 %20 같은 나머지는 둔다.</summary>
    private static string KeepKorean(string uri) =>
        EscapedNonAsciiRegex().Replace(uri, m => Uri.UnescapeDataString(m.Value));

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

    [GeneratedRegex(@"^(?:#|#{4,6}) (.*)$")]
    private static partial Regex OtherHeadingRegex();

    [GeneratedRegex(@"^([A-Za-z_]+):\s*(.*)$")]
    private static partial Regex MetaRegex();

    [GeneratedRegex(@"^\s*!\[[^\]]*\]\([^)]*\)\s*$")]
    private static partial Regex ImageLineRegex();

    [GeneratedRegex(@"^(?:import\s+(?:[\w$*{][^'""]*?\s+from\s+)?['""][^'""]+['""]\s*;?|export\s+(?:const|let|var|function|default)\b.*)\s*$")]
    private static partial Regex ImportLineRegex();

    /// <summary>mdx 부품만 있는 줄: <c>&lt;Card /&gt;</c>, 그리고 마크다운을 감싸는 <c>&lt;Band alt&gt;</c>·<c>&lt;/Band&gt;</c>. 감싼 마크다운은 남긴다.</summary>
    [GeneratedRegex(@"^\s*</?[A-Z][\w.]*(?:\s[^>]*)?/?>\s*$")]
    private static partial Regex ComponentLineRegex();

    [GeneratedRegex(@"\]\(([^)\s]+)((?:\s+""[^""]*"")?)\)")]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"!\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex PictureRegex();

    [GeneratedRegex("(?:%[89A-Fa-f][0-9A-Fa-f])+")]
    private static partial Regex EscapedNonAsciiRegex();
}
