namespace Oranda.Core.Ai.Wiki;

/// <summary>링크를 푼 실제 경로(위키 폴더가 밖을 가리키는지, 두 폴더가 겹치는지 볼 때).</summary>
internal static class WikiRealPath
{
    private const int MaxLinkDepth = 40;

    /// <summary>각 단계의 링크를 풀어 실제 절대 경로를 만든다(아직 없는 마디는 그대로). 풀 수 없거나 너무 깊으면 null.</summary>
    public static string? Resolve(string fullPath) => Resolve(fullPath, 0);

    private static string? Resolve(string fullPath, int depth)
    {
        if (depth > MaxLinkDepth)
        {
            return null;
        }

        var rootPart = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(rootPart))
        {
            return null;
        }

        var current = rootPart;
        var rest = fullPath[rootPart.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in rest)
        {
            var next = Path.Combine(current, segment);
            FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
            if (info.LinkTarget is not null)
            {
                var target = info.ResolveLinkTarget(returnFinalTarget: true);
                if (target is null)
                {
                    return null;
                }

                next = Resolve(Path.GetFullPath(target.FullName), depth + 1);
                if (next is null)
                {
                    return null;
                }
            }

            current = next;
        }

        return Path.TrimEndingDirectorySeparator(current);
    }
}
