using System.IO;
using System.Security.Cryptography;
using System.Text;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>팀에 올리기의 전용 worktree: 남은 worktree 치우기, 브랜치·경로 이름, 그대로 복사.</summary>
public sealed partial class TeamShareService
{
    // ---------- 남은 worktree 치우기 ----------

    /// <summary>
    /// 이 저장소의 앱 worktree 폴더(<c>&lt;team-wiki&gt;/&lt;뿌리 해시 8자&gt;/</c>) 안에 있는데 이 서비스가 쓰고 있지 않은 worktree 를 지운다(로컬 <c>contrib/…</c> 브랜치도).
    /// 그 폴더 밖의 worktree(사용자 체크아웃·다른 worktree)는 건드리지 않는다. 최선: 실패는 기록만 남긴다.
    /// </summary>
    private async Task SweepAsync(string root, CancellationToken ct)
    {
        try
        {
            var folder = Comparable(Path.Combine(paths.TeamWikiDirectory, RepoHash(root)));
            var active = _active.Keys.Select(Comparable).ToList();
            foreach (var worktree in await git.ListWorktreesAsync(root, ct).ConfigureAwait(false))
            {
                var full = Comparable(worktree.Path);
                if (!full.StartsWith(folder + "/", PathComparison) || active.Any(a => string.Equals(a, full, PathComparison)))
                {
                    continue;
                }

                var branch = worktree.Branch is { } b && TeamShareNames.IsValidBranch(b) ? b : ""; // contrib/… 가 아니면 브랜치는 지우지 않는다
                var removed = await git.RemoveWorktreeAsync(root, worktree.Path, branch, ct).ConfigureAwait(false);
                if (!removed.Ok)
                {
                    System.Diagnostics.Trace.TraceWarning("남은 팀 올리기 worktree 를 지우지 못했습니다: {0}", Scrub(removed.Message));
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // 치우기는 덤이다: 어떤 실패도 살피기를 막지 않고 기록만 남긴다.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            System.Diagnostics.Trace.TraceWarning("남은 팀 올리기 worktree 를 살피지 못했습니다: {0}", ex.GetType().Name);
        }
    }

    // ---------- 이름·경로 ----------

    private async Task<string?> FreeBranchAsync(string root, string branch, CancellationToken ct)
    {
        if (!await git.BranchExistsAsync(root, branch, ct).ConfigureAwait(false))
        {
            return branch;
        }

        for (var n = 2; n <= MaxBranchSuffix; n++)
        {
            var candidate = $"{branch}-{n}";
            if (!await git.BranchExistsAsync(root, candidate, ct).ConfigureAwait(false))
            {
                return candidate;
            }
        }

        return null;
    }

    private string WorktreePath(string root, string branch) =>
        Path.Combine(paths.TeamWikiDirectory, RepoHash(root), branch.Replace('/', '_'));

    /// <summary>저장소 뿌리 경로의 SHA-256 앞 8자(앱 worktree 의 저장소별 폴더 이름).</summary>
    private static string RepoHash(string root) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root))).ToLowerInvariant()[..8];

    private static string SourcePath(SqlWikiArea area, WikiQueryItem item) =>
        Path.Combine(area.SqlFolder, item.RelativePath.Replace('/', Path.DirectorySeparatorChar));

    private static string Clean(string repoPath) => repoPath.Replace('\\', '/').Trim('/').Normalize(NormalizationForm.FormC);

    /// <summary>저장소 상대 경로(<c>/</c>)가 기여 폴더 안이다. 한글 작성자 이름이 NFD 로 올 수 있어 NFC 로 견준다.</summary>
    private static bool Inside(string repoPath, string contrib) =>
        Clean(repoPath).StartsWith(contrib + "/", StringComparison.Ordinal);

    private static StringComparison PathComparison => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>견주기용 절대 경로: 전체 경로, <c>/</c> 구분, macOS 의 <c>/private</c> 앞머리(임시 폴더의 실제 경로) 없앰, NFC.</summary>
    private static string Comparable(string path)
    {
        var full = Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/');
        if (full.StartsWith("/private/", StringComparison.Ordinal) && (full.StartsWith("/private/var/", StringComparison.Ordinal) || full.StartsWith("/private/tmp/", StringComparison.Ordinal)))
        {
            full = full["/private".Length..];
        }

        return full.Normalize(NormalizationForm.FormC);
    }

    /// <summary>등록 명령이 준 대상 경로 → 저장소 상대 경로(<c>/</c>). worktree 밖이면 null.</summary>
    private static string? RepoPath(string worktree, string target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return null;
        }

        if (Path.IsPathRooted(target))
        {
            var full = Comparable(target);
            var tree = Comparable(worktree);
            return full.StartsWith(tree + "/", PathComparison) ? full[(tree.Length + 1)..] : null;
        }

        var relative = Clean(target);
        while (relative.StartsWith("./", StringComparison.Ordinal))
        {
            relative = relative[2..];
        }

        return relative.Length == 0 || relative.Split('/').Contains("..") ? null : relative;
    }

    // ---------- 그대로 복사 ----------

    /// <summary>개인 쿼리 파일을 기여 폴더에 원래 이름(겹치면 <c>-2</c>…)으로 복사하고 <c>status</c> 줄만 <c>shared</c> 로 바꾼다.</summary>
    private static void Copy(SqlWikiArea area, IReadOnlyList<WikiQueryItem> items, string contrib, string worktree, List<(string RelativePath, string TeamPath)> mapping)
    {
        var folder = Path.Combine(worktree, contrib.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(folder);
        foreach (var item in items)
        {
            var text = MarkShared(File.ReadAllText(SourcePath(area, item)));
            var file = QuerySlug.UniqueFileName(folder, Path.GetFileNameWithoutExtension(item.RelativePath));
            File.WriteAllText(Path.Combine(folder, file), text, new UTF8Encoding(false));
            mapping.Add((item.RelativePath, contrib + "/" + file));
        }
    }

    /// <summary>앞머리 안의 첫 <c>status:</c> 줄만 <c>status: shared</c> 로 바꾼다. 나머지 글은 그대로(줄 끝 포함).</summary>
    private static string MarkShared(string text)
    {
        var lines = text.Split('\n');
        if (lines.Length == 0 || lines[0].TrimEnd('\r').TrimEnd() != "---")
        {
            return text;
        }

        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.TrimEnd() == "---")
            {
                break;
            }

            if (line.StartsWith("status:", StringComparison.Ordinal))
            {
                lines[i] = "status: shared" + (lines[i].EndsWith('\r') ? "\r" : "");
                break;
            }
        }

        return string.Join('\n', lines);
    }
}
