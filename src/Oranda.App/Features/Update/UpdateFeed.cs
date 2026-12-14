namespace Oranda.App.Features.Update;

public enum UpdateFeedKind
{
    /// <summary>http·https 주소(정적 파일 서버).</summary>
    Web,

    /// <summary>로컬·UNC 폴더 경로.</summary>
    Folder,

    /// <summary><c>https://github.com/&lt;owner&gt;/&lt;repo&gt;</c> (시험판 제외).</summary>
    GitHub,
}

/// <summary>해석한 피드. <see cref="Location"/> 은 종류에 맞게 정리한 값(GitHub 은 <c>https://github.com/owner/repo</c>).</summary>
public sealed record UpdateFeed(UpdateFeedKind Kind, string Location)
{
    /// <summary>암호화되지 않은 http 주소인지(설정 화면 경고용).</summary>
    public bool IsPlainHttp => Kind == UpdateFeedKind.Web && Location.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
}

/// <summary>피드 주소를 해석하지 못한 이유. 문구는 <c>Update.feed.error.*</c> 리소스.</summary>
public enum UpdateFeedError
{
    None,
    Empty,
    UnsupportedScheme,
    InvalidUrl,
    InvalidGitHub,
    RelativePath,
}

public readonly record struct UpdateFeedParseResult(UpdateFeed? Feed, UpdateFeedError Error)
{
    public bool IsValid => Feed is not null;
}

/// <summary>
/// 피드 주소 해석. 실행 중인 OS 와 무관하게 글자만 보고 종류를 가른다(시험이 macOS 에서 UNC·드라이브 경로를 그대로 검사한다).
/// </summary>
public static class UpdateFeedParser
{
    public static UpdateFeedParseResult Parse(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return Fail(UpdateFeedError.Empty);
        }

        if (IsFolderPath(text))
        {
            return new UpdateFeedParseResult(new UpdateFeed(UpdateFeedKind.Folder, text), UpdateFeedError.None);
        }

        if (text.Contains("://", StringComparison.Ordinal))
        {
            return ParseUrl(text);
        }

        return Fail(UpdateFeedError.RelativePath);
    }

    private static UpdateFeedParseResult ParseUrl(string text)
    {
        if (!text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return Fail(UpdateFeedError.UnsupportedScheme);
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
        {
            return Fail(UpdateFeedError.InvalidUrl);
        }

        if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase))
        {
            var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (IsReleaseDownload(parts))
            {
                // 릴리스 첨부 파일 주소(…/releases/latest/download, …/releases/download/<태그>)는 정적 웹 피드로 그대로 읽는다.
                return new UpdateFeedParseResult(new UpdateFeed(UpdateFeedKind.Web, text), UpdateFeedError.None);
            }

            if (parts.Length != 2)
            {
                return Fail(UpdateFeedError.InvalidGitHub);
            }

            var repo = parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
            return repo.Length == 0
                ? Fail(UpdateFeedError.InvalidGitHub)
                : new UpdateFeedParseResult(new UpdateFeed(UpdateFeedKind.GitHub, $"https://github.com/{parts[0]}/{repo}"), UpdateFeedError.None);
        }

        return new UpdateFeedParseResult(new UpdateFeed(UpdateFeedKind.Web, text), UpdateFeedError.None);
    }

    /// <summary><c>owner/repo/releases/latest/download</c> 또는 <c>owner/repo/releases/download/태그</c>.</summary>
    private static bool IsReleaseDownload(string[] parts) =>
        parts.Length == 5 && parts[2] == "releases"
        && ((parts[3] == "latest" && parts[4] == "download") || parts[3] == "download");

    /// <summary>UNC(<c>\\서버\공유</c>), 드라이브 경로(<c>C:\</c>·<c>C:/</c>), 유닉스 절대 경로(<c>/</c>)면 폴더로 본다.</summary>
    private static bool IsFolderPath(string text) =>
        text.StartsWith(@"\\", StringComparison.Ordinal)
        || (text.Length >= 3 && char.IsAsciiLetter(text[0]) && text[1] == ':' && (text[2] == '\\' || text[2] == '/'))
        || (text[0] == '/' && !text.StartsWith("//", StringComparison.Ordinal));

    private static UpdateFeedParseResult Fail(UpdateFeedError error) => new(null, error);

    /// <summary>
    /// 「다른 버전 설치」가 읽을, 그 버전 하나만 담은 피드: GitHub 저장소(또는 GitHub 릴리스 첨부 주소)면
    /// <c>https://github.com/&lt;owner&gt;/&lt;repo&gt;/releases/download/v&lt;버전&gt;/</c>. 릴리스마다 채널 파일(<c>releases.{win|osx}.json</c>)에
    /// 그 버전만 들어 있어 Velopack 이 정확히 그 버전을 고른다. 일반 웹 서버·폴더 피드는 한 목록에 여러 버전이 섞여 있어 버전을 고를 수 없으므로 null.
    /// 버전 글이 <c>x.y.z</c> 가 아니어도 null.
    /// </summary>
    public static UpdateFeed? VersionFeed(UpdateFeed feed, string? version)
    {
        ArgumentNullException.ThrowIfNull(feed);
        if (NormalizeVersion(version) is not { } normalized || RepositoryOf(feed) is not { } repository)
        {
            return null;
        }

        return new UpdateFeed(UpdateFeedKind.Web, $"{repository}/releases/download/v{normalized}/");
    }

    /// <summary>사용자가 적은 버전(<c>0.1.38</c>·<c>v0.1.38</c>)을 <c>0.1.38</c> 로. 세 자리 숫자가 아니면 null(시험판 꼬리도 받지 않는다).</summary>
    public static string? NormalizeVersion(string? text)
    {
        var core = text?.Trim() ?? string.Empty;
        if (core.StartsWith('v') || core.StartsWith('V'))
        {
            core = core[1..];
        }

        var parts = core.Split('.');
        if (parts.Length != 3 || parts.Any(p => p.Length == 0 || p.Length > 6 || !p.All(char.IsAsciiDigit)))
        {
            return null;
        }

        return string.Join('.', parts.Select(p => int.Parse(p, System.Globalization.CultureInfo.InvariantCulture).ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    // GitHub 저장소 주소(https://github.com/owner/repo). GitHub 이 아니면 null.
    private static string? RepositoryOf(UpdateFeed feed)
    {
        if (feed.Kind == UpdateFeedKind.GitHub)
        {
            return feed.Location.TrimEnd('/');
        }

        if (feed.Kind != UpdateFeedKind.Web || !Uri.TryCreate(feed.Location, UriKind.Absolute, out var uri)
            || !(uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return IsReleaseDownload(parts) ? $"{uri.Scheme}://{uri.Host}/{parts[0]}/{parts[1]}" : null;
    }

    /// <summary>해석 실패 이유의 리소스 키.</summary>
    public static string ErrorKey(UpdateFeedError error) => "Update.feed.error." + error switch
    {
        UpdateFeedError.Empty => "empty",
        UpdateFeedError.UnsupportedScheme => "scheme",
        UpdateFeedError.InvalidUrl => "url",
        UpdateFeedError.InvalidGitHub => "github",
        _ => "relative",
    };
}
