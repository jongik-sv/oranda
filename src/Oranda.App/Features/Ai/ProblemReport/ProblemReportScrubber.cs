using System.Text.RegularExpressions;
using Oranda.Core.Connection;

namespace Oranda.App.Features.Ai.ProblemReport;

/// <summary>
/// 문제 보고서에 들어갈 글에서 접속 정보와 비밀을 <see cref="ProblemReportText.Masked"/> 로 바꾼다(설계: 보고서에는 접속 호스트·포트·서비스 이름·사용자·비밀번호·연결 문자열·API 키를 넣지 않는다).
/// <list type="bullet">
/// <item>모양으로 찾는 것: 연결 기술자(<c>(DESCRIPTION=…)</c>)·jdbc 주소·<c>user/pass@host</c>·<c>password=</c>·<c>pwd=</c>·API 키·토큰·<c>host:port[/service]</c>·IPv4 주소.</item>
/// <item>글자 그대로 찾는 것: 저장한 접속 프로필의 사용자·프록시 사용자·데이터 원본(통째와 호스트·서비스 조각)·TNS_ADMIN·지갑 경로(<see cref="SecretsOf"/>).</item>
/// </list>
/// 바꾼 곳 수를 <see cref="Count"/> 에 모은다(보고서 맨 위 한 줄에 쓴다).
/// </summary>
public sealed partial class ProblemReportScrubber
{
    /// <summary>데이터 원본을 조각낼 때 버리는 낱말(연결 기술자의 키워드 등).</summary>
    private static readonly HashSet<string> DataSourceKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "DESCRIPTION", "DESCRIPTION_LIST", "ADDRESS", "ADDRESS_LIST", "PROTOCOL", "TCP", "TCPS", "IPC", "HOST", "PORT", "CONNECT_DATA", "SERVICE_NAME",
        "SID", "SERVER", "DEDICATED", "SHARED", "POOLED", "FAILOVER", "LOAD_BALANCE", "ON", "OFF", "YES", "NO", "TRUE", "FALSE", "INSTANCE_NAME",
        "SECURITY", "SSL_SERVER_CERT_DN", "RETRY_COUNT", "RETRY_DELAY", "CONNECT_TIMEOUT", "TRANSPORT_CONNECT_TIMEOUT", "JDBC", "ORACLE", "THIN",
        "TIBERO", "TIBERO6", "TIBERO7", "LOCALHOST", "FAILOVER_MODE", "TYPE", "METHOD", "SELECT", "BASIC",
    };

    private readonly Regex? _secrets;

    /// <param name="secrets">글자 그대로 가릴 값(대소문자 무시, 낱말 경계). 두 자보다 짧은 값은 버린다.</param>
    public ProblemReportScrubber(IEnumerable<string>? secrets = null)
    {
        var list = (secrets ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Where(s => s.Length >= 2 && s != ProblemReportText.Masked)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(s => s.Length)
            .Select(Regex.Escape)
            .ToList();
        if (list.Count > 0)
        {
            _secrets = new Regex(@"(?<![\w$#])(?:" + string.Join('|', list) + @")(?![\w$#])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        }
    }

    /// <summary>지금까지 바꾼 곳 수.</summary>
    public int Count { get; private set; }

    /// <summary>모양과 글자 그대로 둘 다 가린다.</summary>
    public string Scrub(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var masked = ProblemReportText.L(ProblemReportText.Masked);
        var result = Descriptor().Replace(text, _ => Hit(masked));
        result = Jdbc().Replace(result, _ => Hit(masked));
        result = UserPassAtHost().Replace(result, _ => Hit(masked));
        result = PasswordPair().Replace(result, m => m.Groups["key"].Value + "=" + Hit(masked));
        result = KeyPair().Replace(result, m => m.Groups["key"].Value + "=" + Hit(masked));
        result = DescriptorPart().Replace(result, m => "(" + m.Groups["key"].Value + "=" + Hit(masked) + ")");
        result = ApiKey().Replace(result, _ => Hit(masked));
        result = Bearer().Replace(result, _ => "Bearer " + Hit(masked));
        result = HostPort().Replace(result, _ => Hit(masked));
        result = Ipv4().Replace(result, _ => Hit(masked));
        return ScrubSecrets(result);
    }

    /// <summary>글자 그대로의 값만 가린다(앱이 만든 환경 요약처럼 모양 검사가 버전 번호를 IP 로 볼 수 있는 글).</summary>
    public string ScrubSecrets(string? text)
    {
        if (string.IsNullOrEmpty(text) || _secrets is null)
        {
            return text ?? string.Empty;
        }

        var masked = ProblemReportText.L(ProblemReportText.Masked);
        return _secrets.Replace(text, _ => Hit(masked));
    }

    /// <summary>
    /// 접속 프로필에서 글자 그대로 가릴 값: 사용자·프록시 사용자·데이터 원본 통째와 그 조각(호스트·서비스 이름, 숫자만인 조각과 기술자 키워드는 뺀다)·TNS_ADMIN·지갑 경로.
    /// </summary>
    public static IEnumerable<string> SecretsOf(ConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        yield return profile.User;
        if (profile.ProxyUser is { } proxy)
        {
            yield return proxy;
        }

        if (profile.TnsAdmin is { } tnsAdmin)
        {
            yield return tnsAdmin;
        }

        if (profile.WalletLocation is { } wallet)
        {
            yield return wallet;
        }

        if (string.IsNullOrWhiteSpace(profile.DataSource))
        {
            yield break;
        }

        yield return profile.DataSource;
        foreach (var piece in DataSourceSplit().Split(profile.DataSource))
        {
            if (piece.Length >= 2 && !piece.All(char.IsDigit) && !DataSourceKeywords.Contains(piece))
            {
                yield return piece;
            }
        }
    }

    private string Hit(string masked)
    {
        Count++;
        return masked;
    }

    /// <summary>괄호 짝을 맞춘 연결 기술자 <c>(DESCRIPTION=…)</c>, 괄호 없이 쓴 <c>DESCRIPTION=…</c> 는 공백까지.</summary>
    [GeneratedRegex(@"\(\s*DESCRIPTION(?:_LIST)?\s*=(?>[^()]+|\((?<d>)|\)(?<-d>))*(?(d)(?!))\)|\bDESCRIPTION(?:_LIST)?\s*=\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Descriptor();

    /// <summary>기술자 밖에 따로 적힌 <c>(HOST=…)</c>·<c>(PORT=…)</c>·<c>(SERVICE_NAME=…)</c>·<c>(SID=…)</c>.</summary>
    [GeneratedRegex(@"\(\s*(?<key>HOST|PORT|SERVICE_NAME|SID|INSTANCE_NAME)\s*=\s*[^)]*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DescriptorPart();

    [GeneratedRegex(@"\bjdbc:[a-z0-9]+:[^\s""'<>`]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Jdbc();

    /// <summary>sqlplus 꼴 <c>user/password@host[:port][/service]</c>.</summary>
    [GeneratedRegex(@"(?<![\w/.-])[\w$#]+/[^\s/@""'`]+@(?://)?[\w.-]+(?::\d+)?(?:/[\w.$#-]+)?", RegexOptions.CultureInvariant)]
    private static partial Regex UserPassAtHost();

    [GeneratedRegex(@"\b(?<key>password|passwd|pwd)\s*[=:]\s*(?:""[^""]*""|'[^']*'|[^\s;,&""')]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PasswordPair();

    [GeneratedRegex(@"\b(?<key>api[_-]?key|x-api-key|access[_-]?token|auth[_-]?token|token|secret|client[_-]?secret)\s*[=:]\s*(?:""[^""]*""|'[^']*'|[^\s;,&""')]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeyPair();

    /// <summary>흔한 API 키 꼴(sk-…, sk-ant-…, AIza…, ghp_…).</summary>
    [GeneratedRegex(@"\b(?:sk-[A-Za-z0-9_-]{16,}|AIza[0-9A-Za-z_-]{30,}|gh[pousr]_[A-Za-z0-9]{20,})")]
    private static partial Regex ApiKey();

    [GeneratedRegex(@"\bBearer\s+[A-Za-z0-9._~+/=-]{10,}", RegexOptions.CultureInvariant)]
    private static partial Regex Bearer();

    /// <summary>
    /// <c>host:port[/service]</c>: 호스트는 localhost·IPv4·점이 하나 이상이고 글자가 섞인 이름만 본다(시각 <c>03:04:05</c> 같은 글에 걸리지 않게).
    /// </summary>
    [GeneratedRegex(@"(?<![\w.-])(?:localhost|(?:\d{1,3}\.){3}\d{1,3}|(?=[\w.-]*[A-Za-z])[\w-]+(?:\.[\w-]+)+):\d{2,5}(?!\d)(?:/[\w.$#-]+)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HostPort();

    [GeneratedRegex(@"(?<![\w.])(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?![\w.]*\d)", RegexOptions.CultureInvariant)]
    private static partial Regex Ipv4();

    [GeneratedRegex(@"[\s:/@()=,;]+")]
    private static partial Regex DataSourceSplit();
}
