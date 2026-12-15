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
    private static readonly TimeSpan PushLimit = TimeSpan.FromSeconds(120);

    /// <summary>받기·worktree 만들기(큰 저장소는 오래 걸린다). 창에서 취소할 수 있다.</summary>
    private static readonly TimeSpan LongLimit = TimeSpan.FromSeconds(300);

    /// <summary>push 할 수 있는 브랜치 앞머리 밖이면 쓰는 글(App 이 literals-en.json 으로 옮긴다).</summary>
    internal const string ContribOnly = "contrib/ 브랜치만 올릴 수 있습니다.";

    /// <summary>64KB 를 넘는 diff 를 자른 뒤 붙이는 글(App 이 literals-en.json 으로 옮긴다).</summary>
    internal const string Truncated = "…(잘림)";

    /// <summary>사용자 git 설정에 전자우편이 없을 때 쓰는 기록자 전자우편.</summary>
    private const string FallbackEmail = "oranda@localhost";

    private const int DiffChars = 64 * 1024;

    public async Task<TeamRepoInfo?> InspectAsync(string folder, CancellationToken ct)
    {
        if (!Directory.Exists(folder))
        {
            return null;
        }

        var top = await RunAsync(folder, ["rev-parse", "--show-toplevel"], ct).ConfigureAwait(false);
        if (!top.Ok && top.Message == GitProcess.MissingGit)
        {
            throw new TeamGitMissingException(); // 저장소가 아닌 것과 가려 「git 을 설치하세요」 로 보인다
        }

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
        => (await RunAsync(root, ["fetch", "origin", "--prune"], ct, LongLimit).ConfigureAwait(false)).Outcome;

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

        // --no-track: origin/<기본> 을 추적하는 branch.contrib/* 설정을 공유 .git/config 에 남기지 않는다.
        return (await RunAsync(root, ["worktree", "add", "--no-track", "-b", branch, path, startPoint], ct, LongLimit).ConfigureAwait(false)).Outcome;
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

        return diff.Output.Length <= DiffChars ? diff.Output : diff.Output[..DiffChars] + "\n" + Truncated;
    }

    /// <summary>
    /// worktree 에 담긴 변경을 기록한다. 저장소·전역 git 설정의 사용자를 그대로 쓴다(GitLab push 규칙이 기록자 전자우편을 볼 수 있다).
    /// 설정에 전자우편이 없으면 <paramref name="author"/> 와 <c>oranda@localhost</c>, 이름만 없으면 <paramref name="author"/> 를 준다. 서명 설정은 쓰지 않는다.
    /// </summary>
    public async Task<GitOutcome> CommitAsync(string worktree, string message, string author, CancellationToken ct)
    {
        var args = new List<string>();
        if (!await HasConfigAsync(worktree, "user.email", ct).ConfigureAwait(false))
        {
            args.AddRange(["-c", $"user.name={author}", "-c", $"user.email={FallbackEmail}"]);
        }
        else if (!await HasConfigAsync(worktree, "user.name", ct).ConfigureAwait(false))
        {
            args.AddRange(["-c", $"user.name={author}"]);
        }

        args.AddRange(["-c", "commit.gpgsign=false", "commit", "-m", message]);
        return (await RunAsync(worktree, args, ct).ConfigureAwait(false)).Outcome;
    }

    /// <summary><c>git config &lt;key&gt;</c> 가 빈 글이 아닌 값을 준다(없으면 종료 코드 1).</summary>
    private async Task<bool> HasConfigAsync(string worktree, string key, CancellationToken ct)
    {
        var value = await RunAsync(worktree, ["config", key], ct).ConfigureAwait(false);
        return value.Ok && value.Output.Trim().Length > 0;
    }

    public async Task<GitOutcome> PushAsync(string worktree, string branch, CancellationToken ct)
        => !branch.StartsWith("contrib/", StringComparison.Ordinal) || branch.Contains(':')
            ? new GitOutcome(false, ContribOnly)
            : (await RunAsync(worktree, ["push", "origin", $"{branch}:{branch}"], ct, PushLimit).ConfigureAwait(false)).Outcome; // -u 없음: 공유 .git/config 에 branch.contrib/* 를 남기지 않는다

    public async Task<bool> ExistsOnBranchAsync(string root, string remoteBranch, string path, CancellationToken ct)
        => (await RunAsync(root, ["cat-file", "-e", $"origin/{remoteBranch}:{path}"], ct).ConfigureAwait(false)).Ok;

    public async Task<IReadOnlyList<TeamWorktree>> ListWorktreesAsync(string root, CancellationToken ct)
    {
        var list = await RunAsync(root, ["worktree", "list", "--porcelain"], ct).ConfigureAwait(false);
        if (!list.Ok)
        {
            return [];
        }

        var worktrees = new List<TeamWorktree>();
        string? path = null;
        string? branch = null;
        foreach (var raw in list.Output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("worktree ", StringComparison.Ordinal))
            {
                if (path is not null)
                {
                    worktrees.Add(new TeamWorktree(path, branch));
                }

                path = line["worktree ".Length..];
                branch = null;
            }
            else if (line.StartsWith("branch refs/heads/", StringComparison.Ordinal))
            {
                branch = line["branch refs/heads/".Length..];
            }
        }

        if (path is not null)
        {
            worktrees.Add(new TeamWorktree(path, branch));
        }

        return worktrees;
    }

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
