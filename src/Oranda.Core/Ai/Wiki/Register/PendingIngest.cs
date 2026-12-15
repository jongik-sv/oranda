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

    /// <summary>목록에 있고 파일도 있는 쿼리 경로(적힌 순서, 중복 없음). 파일이 없거나 읽지 못하면 빈 목록.</summary>
    public static IReadOnlyList<string> Read(string sqlFolder)
    {
        try
        {
            var path = PathOf(sqlFolder);
            return File.Exists(path)
                ? [.. File.ReadAllLines(path).Select(l => l.Trim()).Where(l => IsQuery(sqlFolder, l)).Distinct(StringComparer.Ordinal)]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>더한다. 이미 있으면 그대로.</summary>
    public static void Add(string sqlFolder, string relativePath) => Write(sqlFolder, Read(sqlFolder).Append(relativePath).Distinct(StringComparer.Ordinal).ToList());

    /// <summary>뺀다. 남은 것이 없으면 파일을 지운다.</summary>
    public static void Remove(string sqlFolder, IReadOnlyCollection<string> relativePaths)
    {
        ArgumentNullException.ThrowIfNull(relativePaths);
        if (File.Exists(PathOf(sqlFolder)))
        {
            Write(sqlFolder, [.. Read(sqlFolder).Where(p => !relativePaths.Contains(p, StringComparer.Ordinal))]);
        }
    }

    private static void Write(string sqlFolder, List<string> paths)
    {
        var file = PathOf(sqlFolder);
        if (paths.Count == 0)
        {
            File.Delete(file);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, string.Join('\n', paths) + "\n", Utf8NoBom);
    }

    private static bool IsQuery(string sqlFolder, string relative) =>
        relative.StartsWith(SqlWikiLayout.QueriesFolder + "/", StringComparison.Ordinal) && !relative.Contains("..", StringComparison.Ordinal)
        && File.Exists(Path.Combine(sqlFolder, relative));

    private static string PathOf(string sqlFolder) => Path.Combine(sqlFolder, RelativePath.Replace('/', Path.DirectorySeparatorChar));
}
