using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Composition;
using Oranda.Core.Storage;
using Oranda.Core.Transfer.Copy.ExternalLoad;

namespace Oranda.Platform.Git;

/// <summary>
/// 팀 위키 저장소의 git(<see cref="ITeamGit"/>). <see cref="LocalGit"/> 과 같은 환경(<c>GIT_TERMINAL_PROMPT=0</c>, <c>GIT_DIR</c>·<c>GIT_WORK_TREE</c> 지움, 로그인 셸 <c>PATH</c>)으로 돌린다.
/// 사용자 체크아웃은 읽기(fetch·rev-parse)만 하고, 쓰기는 전용 worktree 에서만 한다. push 인자에는 <c>--force</c>·<c>-f</c>·'+' 접두를 쓰지 않는다.
/// </summary>
[OrandaService(typeof(ITeamGit))]
internal sealed class TeamGit(IExternalProcessRunner runner, IAppDataPaths paths) : ITeamGit
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan PushLimit = TimeSpan.FromSeconds(120);

    private const int DiffChars = 64 * 1024;

    public async Task<TeamRepoInfo?> InspectAsync(string folder, CancellationToken ct)
    {
        if (!Directory.Exists(folder))
        {
            return null;
        }

        var top = await RunAsync(folder, ["rev-parse", "--show-toplevel"], ct).ConfigureAwait(false);
        var root = top.Output.Trim();
        if (!top.Ok || root.Length == 0)
        {
            return null;
        }

        var url = await RunAsync(root, ["remote", "get-url", "origin"], ct).ConfigureAwait(false);
        var origin = url.Output.Trim();
        if (!url.Ok || origin.Length == 0)
        {
            return null;
        }

        return new TeamRepoInfo(root, origin, await DefaultBranchAsync(root, ct).ConfigureAwait(false));
    }

    private async Task<string> DefaultBranchAsync(string root, CancellationToken ct)
    {
        var head = await RunAsync(root, ["symbolic-ref", "--short", "refs/remotes/origin/HEAD"], ct).ConfigureAwait(false);
        var name = head.Output.Trim();
        if (head.Ok && name.StartsWith("origin/", StringComparison.Ordinal) && name.Length > "origin/".Length)
        {
            return name["origin/".Length..];
        }

        foreach (var candidate in new[] { "main", "master" })
        {
            var verify = await RunAsync(root, ["rev-parse", "--verify", $"origin/{candidate}"], ct).ConfigureAwait(false);
            if (verify.Ok)
            {
                return candidate;
            }
        }

        return "main";
    }

    public async Task<GitOutcome> FetchAsync(string root, CancellationToken ct)
        => (await RunAsync(root, ["fetch", "origin", "--prune"], ct).ConfigureAwait(false)).Outcome;

    public async Task<bool> BranchExistsAsync(string root, string branch, CancellationToken ct)
    {
        foreach (var reference in new[] { $"refs/heads/{branch}", $"refs/remotes/origin/{branch}" })
        {
            if ((await RunAsync(root, ["rev-parse", "--verify", "--quiet", reference], ct).ConfigureAwait(false)).Ok)
            {
                return true;
            }
        }

        return false;
    }

    public async Task<GitOutcome> AddWorktreeAsync(string root, string path, string branch, string startPoint, CancellationToken ct)
    {
        var prune = await RunAsync(root, ["worktree", "prune"], ct).ConfigureAwait(false);
        if (!prune.Ok)
        {
            return prune.Outcome;
        }

        return (await RunAsync(root, ["worktree", "add", "-b", branch, path, startPoint], ct).ConfigureAwait(false)).Outcome;
    }

    public async Task<IReadOnlyList<TeamChange>> ChangesAsync(string worktree, CancellationToken ct)
    {
        var add = await RunAsync(worktree, ["add", "-A"], ct).ConfigureAwait(false);
        if (!add.Ok)
        {
            return [];
        }

        var diff = await RunAsync(worktree, ["-c", "core.quotepath=false", "diff", "--cached", "--name-status", "--no-renames", "-z"], ct).ConfigureAwait(false);
        if (!diff.Ok)
        {
            return [];
        }

        var changes = new List<TeamChange>();
        var parts = diff.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 1 < parts.Length; i += 2) // 상태, 경로 쌍(--no-renames 라 항상 두 칸)
        {
            changes.Add(new TeamChange(parts[i].Trim(), parts[i + 1].Replace('\\', '/')));
        }

        return changes;
    }

    public async Task<string> DiffAsync(string worktree, CancellationToken ct)
    {
        var diff = await RunAsync(worktree, ["-c", "core.quotepath=false", "diff", "--cached", "--no-color"], ct).ConfigureAwait(false);
        if (!diff.Ok)
        {
            return "";
        }

        return diff.Output.Length <= DiffChars ? diff.Output : diff.Output[..DiffChars] + "\n…(잘림)";
    }

    /// <summary>worktree 에 담긴 변경을 기록한다. 기록자는 <paramref name="author"/>, 사용자 전역 git 설정과 서명 설정은 쓰지 않는다.</summary>
    public async Task<GitOutcome> CommitAsync(string worktree, string message, string author, CancellationToken ct)
        => (await RunAsync(
            worktree,
            ["-c", $"user.name={author}", "-c", "user.email=oranda@localhost", "-c", "commit.gpgsign=false", "commit", "-m", message],
            ct).ConfigureAwait(false)).Outcome;

    public async Task<GitOutcome> PushAsync(string worktree, string branch, CancellationToken ct)
        => !branch.StartsWith("contrib/", StringComparison.Ordinal) || branch.Contains(':')
            ? new GitOutcome(false, "contrib/ 브랜치만 올릴 수 있습니다.")
            : (await RunAsync(worktree, ["push", "-u", "origin", $"{branch}:{branch}"], ct, PushLimit).ConfigureAwait(false)).Outcome;

    public async Task<bool> ExistsOnBranchAsync(string root, string remoteBranch, string path, CancellationToken ct)
        => (await RunAsync(root, ["cat-file", "-e", $"origin/{remoteBranch}:{path}"], ct).ConfigureAwait(false)).Ok;

    public async Task<GitOutcome> RemoveWorktreeAsync(string root, string path, string branch, CancellationToken ct)
    {
        if (Directory.Exists(path))
        {
            var remove = await RunAsync(root, ["worktree", "remove", "--force", path], ct).ConfigureAwait(false);
            if (!remove.Ok)
            {
                if (remove.Message is GitProcess.MissingGit or GitProcess.TimedOut || !SafeToDeleteByHand(root, path))
                {
                    return remove.Outcome; // 전용 폴더가 아니면 아무것도 지우지 않는다
                }

                try
                {
                    Directory.Delete(path, recursive: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return new GitOutcome(false, $"worktree 폴더를 지우지 못했습니다: {e.Message}");
                }
            }
        }

        var prune = await RunAsync(root, ["worktree", "prune"], ct).ConfigureAwait(false);
        if (!prune.Ok)
        {
            return prune.Outcome;
        }

        var exists = await RunAsync(root, ["rev-parse", "--verify", "--quiet", $"refs/heads/{branch}"], ct).ConfigureAwait(false);
        if (!exists.Ok)
        {
            return new GitOutcome(true, "");
        }

        return (await RunAsync(root, ["branch", "-D", branch], ct).ConfigureAwait(false)).Outcome;
    }

    private Task<GitRun> RunAsync(string folder, IReadOnlyList<string> args, CancellationToken ct, TimeSpan? limit = null)
        => GitProcess.RunAsync(runner, folder, args, ct, limit);

    private static string Full(string path)
    {
        var full = Path.GetFullPath(path);
        var rootLength = Path.GetPathRoot(full)?.Length ?? 0;
        return full.Length > rootLength ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
    }

    private static bool IsStrictlyInside(string path, string parent)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var prefix = parent.EndsWith(Path.DirectorySeparatorChar) ? parent : parent + Path.DirectorySeparatorChar;
        return path.Length > prefix.Length && path.StartsWith(prefix, comparison);
    }

    /// <summary>손으로 지워도 되는 폴더인가: 팀 위키 전용 폴더 안쪽이고, 사용자 체크아웃(<paramref name="root"/>)과 겹치지 않고, 저장소 자체(<c>.git</c> 폴더)가 아니다.</summary>
    private bool SafeToDeleteByHand(string root, string path)
    {
        var full = Full(path);
        var rootFull = Full(root);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return IsStrictlyInside(full, Full(paths.TeamWikiDirectory))
            && !string.Equals(full, rootFull, comparison)
            && !IsStrictlyInside(full, rootFull)
            && !IsStrictlyInside(rootFull, full)
            && !Directory.Exists(Path.Combine(full, ".git"));
    }
}
