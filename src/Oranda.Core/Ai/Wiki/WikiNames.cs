namespace Oranda.Core.Ai.Wiki;

/// <summary>
/// 위키 이름과 같은 위키를 가리는 규칙(사용자 결정 2026-12-11, 설계 결정 16): 한 폴더를 여러 방식으로 붙일 수 있어 항목마다 이름이 있다.
/// 이름은 앞뒤 공백을 자르고, 비지 않고, <see cref="MaxLength"/> 자 이하이며, 다른 항목과 대소문자 없이 겹치지 않아야 한다.
/// 같은 폴더 + 방식 + 스킬(+ 에이전트) + index 파일이면 같은 위키다(다시 붙이면 새로 만들지 않고 그 항목을 고친다).
/// </summary>
public static class WikiNames
{
    /// <summary>이름 최대 길이.</summary>
    public const int MaxLength = 60;

    private const string Separator = " · ";

    /// <summary>
    /// 기본 이름: ① 이면 「폴더 이름 · 스킬」(예: <c>llm-wiki · nl2sql</c>), ② 면 「폴더 이름 · index 의 부모 폴더 index」(예: <c>llm-wiki · m47 index</c>),
    /// 맨 위 index.md(또는 null = 옛 항목)면 「폴더 이름 · index」. <see cref="MaxLength"/> 를 넘으면 자른다.
    /// </summary>
    public static string Default(string folder, WikiMode mode, string? skillName, string? indexPath)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var tail = mode == WikiMode.Skill
            ? skillName ?? string.Empty
            : indexPath is { } path && !WikiIndexPath.IsTopLevel(path) ? ParentName(path) + " index" : "index";
        var text = tail.Length > 0 ? FolderName(folder) + Separator + tail : FolderName(folder);
        return Clip(text);
    }

    /// <summary>앞뒤 공백을 자른 이름. 비었으면 null. 길이는 자르지 않는다(검사는 <see cref="IsValid"/>).</summary>
    public static string? Clean(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();

    /// <summary>쓸 수 있는 이름인가(자른 뒤 비지 않고 <see cref="MaxLength"/> 자 이하).</summary>
    public static bool IsValid(string? name) => Clean(name) is { Length: <= MaxLength };

    /// <summary>
    /// <paramref name="name"/> 이 <paramref name="exceptId"/> 아닌 다른 항목의 이름과 겹치는가(앞뒤 공백 무시, 대소문자 무시).
    /// <paramref name="exceptId"/> 항목이 지금 이름을 그대로 쓰면 겹침이 아니다: 이름 규칙 전의 옛 설정에는 폴더 이름이 같은 위키들이 같은 이름으로 남아 있을 수 있다.
    /// </summary>
    public static bool IsTaken(string? name, IEnumerable<AiWikiEntry> entries, Guid? exceptId)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (Clean(name) is not { } clean)
        {
            return false;
        }

        var list = entries as IReadOnlyCollection<AiWikiEntry> ?? [.. entries];
        if (exceptId is { } id && list.FirstOrDefault(e => e.Id == id) is { } own && string.Equals(own.Name.Trim(), clean, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return list.Any(e => e.Id != exceptId && string.Equals(e.Name.Trim(), clean, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 겹치지 않는 이름: 겹치면 뒤에 「 2」, 「 3」… 을 붙인다(<see cref="MaxLength"/> 안에서). 대화 창 없이 붙일 때의 마지막 안전망이다.
    /// </summary>
    public static string Unique(string name, IEnumerable<AiWikiEntry> entries, Guid? exceptId)
    {
        ArgumentNullException.ThrowIfNull(name);
        var list = entries as IReadOnlyCollection<AiWikiEntry> ?? [.. entries];
        if (!IsTaken(name, list, exceptId))
        {
            return name;
        }

        for (var n = 2; ; n++)
        {
            var suffix = " " + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var candidate = Clip(name, MaxLength - suffix.Length).TrimEnd() + suffix;
            if (!IsTaken(candidate, list, exceptId))
            {
                return candidate;
            }
        }
    }

    /// <summary>
    /// 같은 위키인가: 같은 폴더(<see cref="SameFolder"/>) + 방식 + ① 이면 스킬 이름(대소문자 구분)·에이전트, ② 면 index 파일(null = 맨 위 index.md, 대소문자 무시).
    /// </summary>
    public static bool SameMethod(AiWikiEntry entry, string folder, WikiMode mode, string? skillName, WikiAgentKind agent, string? indexPath)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(folder);
        if (entry.Mode != mode || !SameFolder(entry.Folder, folder))
        {
            return false;
        }

        return mode == WikiMode.Skill
            ? entry.Agent == agent && string.Equals(entry.SkillName, skillName, StringComparison.Ordinal)
            : string.Equals(IndexKey(entry.IndexPath), IndexKey(indexPath), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>같은 폴더인가(끝의 구분자 무시, Linux 밖에서는 대소문자 무시).</summary>
    public static bool SameFolder(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return string.Equals(TrimFolder(a), TrimFolder(b), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>두 폴더가 같거나 한쪽이 다른 쪽 안에 있다. 링크를 풀고, 한글의 풀어 쓴 꼴(macOS)을 맞추고, Linux 밖에서는 대소문자를 무시한다. 아직 없는 폴더도 된다.</summary>
    public static bool Overlaps(string a, string b)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(a);
        ArgumentException.ThrowIfNullOrWhiteSpace(b);
        var (x, y) = (Comparable(a), Comparable(b));
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return x.StartsWith(y, comparison) || y.StartsWith(x, comparison);

        static string Comparable(string folder)
        {
            var full = Path.GetFullPath(folder);
            var real = Path.TrimEndingDirectorySeparator(WikiRealPath.Resolve(full) ?? full).Normalize(System.Text.NormalizationForm.FormC);
            return Path.EndsInDirectorySeparator(real) ? real : real + Path.DirectorySeparatorChar; // 드라이브 맨 위는 구분자가 남는다
        }
    }

    /// <summary>폴더 이름(마지막 마디). 없으면 경로 그대로.</summary>
    public static string FolderName(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return Path.GetFileName(TrimFolder(folder)) is { Length: > 0 } name ? name : folder;
    }

    // null(옛 항목)과 맨 위 index 파일은 같은 것으로 본다.
    private static string IndexKey(string? indexPath) => indexPath is null || WikiIndexPath.IsTopLevel(indexPath) ? "index.md" : indexPath;

    private static string ParentName(string indexPath)
    {
        var parts = indexPath.Split('/');
        return parts.Length >= 2 ? parts[^2] : indexPath;
    }

    private static string TrimFolder(string path) => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static string Clip(string text, int max = MaxLength) => text.Length <= max ? text : text[..max].TrimEnd();
}
