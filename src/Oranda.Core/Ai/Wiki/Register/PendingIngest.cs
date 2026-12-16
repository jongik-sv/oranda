using System.Text;

namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>
/// 저장했지만 아직 AI 정리(넣기)를 하지 못한 쿼리 목록(<c>SQL/.oranda/ingest-pending.txt</c>, 한 줄에 상대 경로 하나, 설계 2026-12-16 결정 4).
/// 자동 등록을 멈추거나 정리가 실패해도 다음 「시작」 이 이어서 정리하게 한다. 쿼리 파일과 같은 git 기록에 들어가므로 정리를 되돌리면 목록도 되돌아온다.
/// </summary>
public static class PendingIngest
{
    /// <summary>SQL 위키 폴더 기준 상대 경로.</summary>
    public const string RelativePath = ".oranda/ingest-pending.txt";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>목록에 있고 파일도 있는 쿼리 경로(적힌 순서, 중복 없음). 목록이 없으면 빈 목록, 읽지 못하면(잠김 등) null.</summary>
    public static IReadOnlyList<string>? TryRead(string sqlFolder)
    {
        try
        {
            return [.. Lines(sqlFolder).Where(l => IsQuery(sqlFolder, l))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary><see cref="TryRead"/> 와 같고 읽지 못해도 빈 목록.</summary>
    public static IReadOnlyList<string> Read(string sqlFolder) => TryRead(sqlFolder) ?? [];

    /// <summary>한 줄 덧붙인다(읽고 다시 쓰지 않아 앞선 줄을 잃지 않는다). 쿼리 파일보다 먼저 적어도 된다: 파일이 없는 줄은 읽을 때 거른다. 쓰지 못하면 예외.</summary>
    public static void Add(string sqlFolder, string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        var file = PathOf(sqlFolder);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.AppendAllText(file, (EndsMidLine(file) ? "\n" : "") + relativePath + "\n", Utf8NoBom);
    }

    /// <summary>뺀다. 남은 것이 없으면 파일을 지운다. 읽거나 쓰지 못하면 예외(목록은 그대로다).</summary>
    public static void Remove(string sqlFolder, IReadOnlyCollection<string> relativePaths)
    {
        ArgumentNullException.ThrowIfNull(relativePaths);
        if (File.Exists(PathOf(sqlFolder)))
        {
            Write(sqlFolder, [.. Lines(sqlFolder).Where(p => IsQuery(sqlFolder, p) && !relativePaths.Contains(p, StringComparer.Ordinal))]);
        }
    }

    /// <summary>정리하지 못한 것을 맨 뒤로 보낸다: 늘 실패하는 묶음이 뒤의 쿼리를 막지 않게. 목록에 없는 것은 더하지 않는다. 읽거나 쓰지 못하면 예외.</summary>
    public static void MoveToEnd(string sqlFolder, IReadOnlyCollection<string> relativePaths)
    {
        ArgumentNullException.ThrowIfNull(relativePaths);
        var lines = Lines(sqlFolder).Where(p => IsQuery(sqlFolder, p)).ToLookup(p => relativePaths.Contains(p, StringComparer.Ordinal));
        if (lines[true].Any() && lines[false].Any())
        {
            Write(sqlFolder, [.. lines[false], .. lines[true]]);
        }
    }

    private static List<string> Lines(string sqlFolder)
    {
        var path = PathOf(sqlFolder);
        return File.Exists(path) ? [.. File.ReadAllLines(path).Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.Ordinal)] : [];
    }

    private static bool EndsMidLine(string file)
    {
        if (!File.Exists(file))
        {
            return false;
        }

        using var stream = File.OpenRead(file);
        if (stream.Length == 0)
        {
            return false;
        }

        stream.Seek(-1, SeekOrigin.End);
        return stream.ReadByte() != '\n';
    }

    /// <summary>옆에 다 쓴 뒤 바꿔 넣는다(쓰다 죽어도 앞의 목록이 남게).</summary>
    private static void Write(string sqlFolder, List<string> paths)
    {
        var file = PathOf(sqlFolder);
        if (paths.Count == 0)
        {
            File.Delete(file);
            return;
        }

        var next = file + ".tmp";
        File.WriteAllText(next, string.Join('\n', paths) + "\n", Utf8NoBom);
        File.Move(next, file, overwrite: true);
    }

    private static bool IsQuery(string sqlFolder, string relative) =>
        relative.StartsWith(SqlWikiLayout.QueriesFolder + "/", StringComparison.Ordinal) && !relative.Contains('\\') && !relative.Split('/').Contains("..") // 「2024..2025 실적.md」 는 된다
        && File.Exists(Path.Combine(sqlFolder, relative));

    private static string PathOf(string sqlFolder) => Path.Combine(sqlFolder, RelativePath.Replace('/', Path.DirectorySeparatorChar));
}
