using System.Text;
using System.Text.RegularExpressions;

namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>폴더에서 찾은 SQL 파일 하나.</summary>
/// <param name="Path">전체 경로.</param>
/// <param name="RelativePath">고른 폴더 기준 상대 경로(<c>/</c> 구분). AI 힌트와 목록에 쓴다.</param>
public sealed record SqlSourceFile(string Path, string RelativePath)
{
    /// <summary>맨 위 하위 폴더 이름. 고른 폴더 바로 아래 파일이면 null.</summary>
    public string? TopFolder => RelativePath.IndexOf('/', StringComparison.Ordinal) is var i and > 0 ? RelativePath[..i] : null;
}

/// <summary>폴더를 찾은 결과.</summary>
/// <param name="Root">고른 폴더(전체 경로).</param>
/// <param name="Files">대상 파일(상대 경로 순).</param>
/// <param name="TooLarge">너무 커서(<see cref="SqlSourceScan.MaxFileBytes"/>) 뺀 파일 수.</param>
/// <param name="Unreadable">읽지 못한 파일·폴더 수.</param>
public sealed record SqlSourceFolder(string Root, IReadOnlyList<SqlSourceFile> Files, int TooLarge, int Unreadable);

/// <summary>
/// 위키가 아닌 폴더에서 위키로 만들 SQL 파일을 찾는다(설계 2026-12-16): <c>.sql</c>, Orange 작업 공간 <c>.sqd</c>, <c>```sql</c> 블록이 있는 <c>.md</c>.
/// 하위 폴더까지 찾되 숨은 폴더·<c>node_modules</c>·링크 폴더·SQL 위키(<c>oranda-wiki.json</c> 이 있는 폴더)는 들어가지 않는다. 아무것도 쓰지 않는다.
/// </summary>
public static partial class SqlSourceScan
{
    /// <summary>파일 하나의 최대 크기. 넘으면 뺀다(데이터 적재 스크립트 등).</summary>
    public const long MaxFileBytes = 5 * 1024 * 1024;

    /// <summary>폴더 이름에서 만드는 모듈의 최대 수.</summary>
    public const int MaxModules = 20;

    /// <summary>대상 파일이 하나라도 있는가. 첫 파일에서 그친다.</summary>
    public static bool HasAny(string root, CancellationToken ct = default) => Scan(root, firstOnly: true, ct).Files.Count > 0;

    /// <summary>폴더를 찾는다. 폴더가 없으면 빈 결과.</summary>
    public static SqlSourceFolder Scan(string root, CancellationToken ct = default) => Scan(root, firstOnly: false, ct);

    private static SqlSourceFolder Scan(string root, bool firstOnly, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var files = new List<SqlSourceFile>();
        var tooLarge = 0;
        var unreadable = 0;
        Walk(full, "");
        files.Sort((a, b) => string.CompareOrdinal(a.RelativePath, b.RelativePath));
        return new SqlSourceFolder(full, files, tooLarge, unreadable);

        void Walk(string folder, string prefix)
        {
            ct.ThrowIfCancellationRequested();
            List<FileInfo> children;
            List<DirectoryInfo> folders;
            try
            {
                var info = new DirectoryInfo(folder);
                if (!info.Exists || File.Exists(Path.Combine(folder, SqlWikiLayout.ConfigFile)))
                {
                    return;
                }

                children = [.. info.EnumerateFiles()];
                folders = [.. info.EnumerateDirectories()];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unreadable++;
                return;
            }

            foreach (var file in children)
            {
                ct.ThrowIfCancellationRequested();
                if (file.Name.StartsWith('.') || !IsSource(file.Name))
                {
                    continue;
                }

                try
                {
                    if (file.Length > MaxFileBytes)
                    {
                        tooLarge++;
                    }
                    else if (!IsMarkdown(file.Name) || HasSqlBlock(file.FullName))
                    {
                        files.Add(new SqlSourceFile(file.FullName, prefix + file.Name));
                        if (firstOnly)
                        {
                            return;
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    unreadable++;
                }
            }

            foreach (var child in folders)
            {
                if (child.Name.StartsWith('.') || string.Equals(child.Name, "node_modules", StringComparison.OrdinalIgnoreCase) || child.LinkTarget is not null)
                {
                    continue; // 링크 폴더는 따라가지 않는다(순환·폴더 밖)
                }

                Walk(child.FullName, prefix + child.Name + "/");
                if (firstOnly && files.Count > 0)
                {
                    return;
                }
            }
        }
    }

    /// <summary>대상 확장자인가(<c>.sql</c>·<c>.sqd</c>·<c>.md</c>, 대소문자 무시).</summary>
    public static bool IsSource(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".sql" or ".sqd" or ".md";

    /// <summary>마크다운인가.</summary>
    public static bool IsMarkdown(string path) => string.Equals(Path.GetExtension(path), ".md", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 맨 위 하위 폴더 이름들로 만든 모듈(<see cref="MaxModules"/>개까지, 파일이 많은 폴더 먼저 골라 이름 순). 모듈 이름으로 쓸 수 없는 글자는 <c>-</c> 로 바꾼다.
    /// </summary>
    public static IReadOnlyList<string> Modules(IEnumerable<SqlSourceFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return [.. files.Select(f => ModuleName(f.TopFolder)).OfType<string>()
            .GroupBy(m => m, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Take(MaxModules)
            .Select(g => g.First())
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>폴더 이름을 모듈 이름으로(「MES 개선」 → <c>MES-개선</c>). 남는 글자가 없으면 null.</summary>
    public static string? ModuleName(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return null;
        }

        var sb = new StringBuilder();
        foreach (var c in folder.Normalize(NormalizationForm.FormC)) // macOS 는 한글 폴더 이름을 풀어 쓴 꼴로 준다
        {
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                sb.Append(c);
            }
            else if (sb.Length > 0 && sb[^1] != '-')
            {
                sb.Append('-');
            }
        }

        var name = sb.ToString().Trim('-');
        if (name.Length > SqlWikiLayout.MaxModuleNameLength)
        {
            name = name[..SqlWikiLayout.MaxModuleNameLength].Trim('-');
        }

        return SqlWikiLayout.IsModuleName(name) ? name : null;
    }

    private static bool HasSqlBlock(string path) =>
        SqlFence().IsMatch(Encoding.Latin1.GetString(File.ReadAllBytes(path))); // 울타리는 ASCII 라 인코딩을 가리지 않아도 된다

    [GeneratedRegex(@"^[ \t]*(`{3,}|~{3,})[ \t]*sql\b", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex SqlFence();
}
