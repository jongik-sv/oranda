using System.Text.Json;

namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>팀 위키 저장소 뿌리의 <c>oranda-wiki.json</c>(없어도 된다)과 판별 결과.</summary>
/// <param name="Kind"><c>graphify</c> 또는 <c>karpathy</c>.</param>
/// <param name="ContribFolder">기여 폴더 틀(<c>{author}</c> 자리 포함, <c>/</c> 구분).</param>
/// <param name="RegisterCommand">등록 명령(없으면 null).</param>
/// <param name="AfterMerge">머지 뒤 안내 글(없으면 null).</param>
/// <param name="FromFile">올바른 설정 파일을 읽었는가.</param>
public sealed record TeamWikiConfig(string Kind, string ContribFolder, IReadOnlyList<string>? RegisterCommand, string? AfterMerge, bool FromFile)
{
    /// <summary>설정 파일 이름.</summary>
    public const string FileName = "oranda-wiki.json";

    /// <summary>기여 폴더 기본값.</summary>
    public const string DefaultContribFolder = "contrib/{author}";

    private const int DetectDepth = 3;

    /// <summary>저장소 뿌리에서 읽는다. 파일이 없거나 틀리면 없는 것으로 본다.</summary>
    public static TeamWikiConfig Load(string repoRoot)
    {
        string? kind = null;
        var folder = DefaultContribFolder;
        IReadOnlyList<string>? command = null;
        string? afterMerge = null;
        var fromFile = false;
        try
        {
            var path = Path.Combine(repoRoot, FileName);
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    fromFile = true;
                    if (Str(root, "kind") is { } k && k is "graphify" or "karpathy") kind = k;
                    if (root.TryGetProperty("contrib", out var contrib) && contrib.ValueKind == JsonValueKind.Object
                        && Str(contrib, "folder") is { } f && Normalize(f) is { } ok) folder = ok;
                    if (root.TryGetProperty("register", out var reg) && reg.ValueKind == JsonValueKind.Object
                        && reg.TryGetProperty("command", out var cmd) && cmd.ValueKind == JsonValueKind.Array)
                    {
                        var parts = cmd.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).Where(s => s.Length > 0).ToList();
                        if (parts.Count > 0) command = parts;
                    }

                    if (Str(root, "afterMerge") is { Length: > 0 } am) afterMerge = am;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            kind = null;
            folder = DefaultContribFolder;
            command = null;
            afterMerge = null;
            fromFile = false;
        }

        return new TeamWikiConfig(kind ?? (HasGraphifyOut(repoRoot, 0) ? "graphify" : "karpathy"), folder, command, afterMerge, fromFile);
    }

    /// <summary>작성자 이름을 채운 기여 폴더(<c>/</c> 구분).</summary>
    public string ContribFolderFor(string author) => ContribFolder.Replace("{author}", TeamShareNames.AuthorSegment(author), StringComparison.Ordinal);

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary><c>..</c>·절대 경로·빈 값은 null(기본값으로).</summary>
    private static string? Normalize(string folder)
    {
        var f = folder.Trim().Replace('\\', '/').Trim('/');
        if (f.Length == 0 || folder.Trim().StartsWith('/') || folder.Trim().StartsWith('\\') || folder.Trim().StartsWith('~')) return null;
        if (f.Length >= 2 && f[1] == ':') return null;
        var segments = f.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s is ".." or ".")) return null;
        return string.Join('/', segments);
    }

    private static bool HasGraphifyOut(string dir, int depth)
    {
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                if (name == "graphify-out") return true;
                if (depth + 1 < DetectDepth && name is not ".git" and not "node_modules" && HasGraphifyOut(sub, depth + 1)) return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return false;
    }
}
