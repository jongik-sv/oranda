using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>팀 올리기에 쓰는 이름(작성자 폴더·브랜치)과 머지 요청 주소.</summary>
public static class TeamShareNames
{
    private const string Prefix = "contrib/";
    private const string BadRefChars = "~^:?*[\\";

    /// <summary>git 브랜치·폴더에 쓸 수 있는 작성자 이름: 공백 → <c>-</c>, <c>/ \ : ~ ^ ? * [</c>·제어문자 제거, 비면 <c>user</c>. 한글은 그대로.</summary>
    public static string AuthorSegment(string author) => Clean(author) is { Length: > 0 } s ? s : "user";

    /// <summary><c>contrib/&lt;작성자&gt;/&lt;yyyyMMdd&gt;-&lt;질문 슬러그&gt;</c>.</summary>
    public static string Branch(string author, DateOnly date, string firstQuestion)
    {
        var slug = Clean(QuerySlug.Make(firstQuestion, 30));
        if (slug.Length == 0) slug = "query";
        return $"{Prefix}{AuthorSegment(author)}/{date.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}-{slug}";
    }

    /// <summary>git 브랜치 이름 규칙(<c>check-ref-format</c>)에 맞고 <c>contrib/</c> 로 시작하는가.</summary>
    public static bool IsValidBranch(string name)
    {
        if (string.IsNullOrEmpty(name) || !name.StartsWith(Prefix, StringComparison.Ordinal) || name.Length == Prefix.Length) return false;
        if (name.EndsWith('/') || name.EndsWith('.') || name.EndsWith(".lock", StringComparison.Ordinal)) return false;
        if (name.Contains("..", StringComparison.Ordinal) || name.Contains("@{", StringComparison.Ordinal) || name.Contains("//", StringComparison.Ordinal)) return false;
        if (name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || BadRefChars.Contains(c))) return false;
        return name.Split('/').All(p => !p.StartsWith('.') && !p.EndsWith(".lock", StringComparison.Ordinal));
    }

    /// <summary>GitLab 「새 머지 요청」 주소. 알 수 없는 원격 형식이면 null.</summary>
    public static string? MergeRequestUrl(string remoteUrl, string sourceBranch, string targetBranch, string title, string description)
    {
        var baseUrl = ProjectUrl(remoteUrl);
        if (baseUrl is null) return null;
        string E(string v) => Uri.EscapeDataString(v ?? "");
        return $"{baseUrl}/-/merge_requests/new?merge_request[source_branch]={E(sourceBranch)}&merge_request[target_branch]={E(targetBranch)}&merge_request[title]={E(title)}&merge_request[description]={E(description)}";
    }

    /// <summary>화면·기록에 보일 원격 주소: <c>scheme://user:pw@host</c> → <c>scheme://host</c>.</summary>
    public static string Redact(string remoteUrl) =>
        remoteUrl is null ? "" : Regex.Replace(remoteUrl.Trim(), @"^([A-Za-z][A-Za-z0-9+.\-]*://)[^/]*@", "$1");

    /// <summary>
    /// 글 가운데 모든 주소의 <c>사용자:비밀번호@</c> 를 지운다(<see cref="Redact"/> 와 같은 규칙: 주소 부분의 마지막 <c>@</c> 까지, 비밀번호에 <c>@</c> 가 있어도 다 지운다).
    /// 명령 출력·오류 글을 화면에 보일 때 쓴다. 주소(<c>scheme://</c>)가 아닌 <c>kim@example.com</c> 같은 글은 그대로 둔다.
    /// </summary>
    public static string ScrubText(string text) =>
        text is null ? "" : Regex.Replace(text, @"([A-Za-z][A-Za-z0-9+.\-]*://)[^/\s]*@", "$1");

    private static string? ProjectUrl(string remote)
    {
        remote = (remote ?? "").Trim();
        string scheme, host, path;
        var m = Regex.Match(remote, @"^(?<s>https?|ssh)://(?:[^/@]*@)?(?<h>[^/:@]+)(?::(?<p>\d+))?/(?<path>.+)$", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var s = m.Groups["s"].Value.ToLowerInvariant();
            scheme = s == "http" ? "http" : "https";
            host = m.Groups["h"].Value + (s == "ssh" || !m.Groups["p"].Success ? "" : ":" + m.Groups["p"].Value);
            path = m.Groups["path"].Value;
        }
        else if ((m = Regex.Match(remote, @"^(?:[^/@:\s]+@)?(?<h>[^/:@\s]+):(?<path>[^/].*)$")).Success && !remote.Contains("://", StringComparison.Ordinal))
        {
            scheme = "https";
            host = m.Groups["h"].Value;
            path = m.Groups["path"].Value;
        }
        else
        {
            return null;
        }

        path = path.Trim('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
        path = path.Trim('/');
        return path.Split('/').Length >= 2 && path.Split('/').All(p => p.Length > 0) ? $"{scheme}://{host}/{path}" : null;
    }

    /// <summary>브랜치·폴더 한 마디로 쓸 수 있게 다듬는다.</summary>
    private static string Clean(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s ?? "")
        {
            if (char.IsWhiteSpace(ch)) sb.Append('-');
            else if (char.IsControl(ch) || ch is '/' or '\\' or ':' or '~' or '^' or '?' or '*' or '[') continue;
            else sb.Append(ch);
        }

        var t = sb.ToString().Replace("@{", "@", StringComparison.Ordinal);
        while (t.Contains("..", StringComparison.Ordinal)) t = t.Replace("..", ".", StringComparison.Ordinal);
        t = t.Trim('.', '-');
        while (t.EndsWith(".lock", StringComparison.Ordinal)) t = t[..^5].TrimEnd('.', '-');
        return t;
    }
}
