using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Composition;
using Oranda.Core.Transfer.Copy.ExternalLoad;
using Oranda.Platform.Ai.Cli;

namespace Oranda.Platform.Git;

/// <summary>
/// 팀 위키 저장소의 git(<see cref="ITeamGit"/>). <see cref="LocalGit"/> 과 같은 환경(<c>GIT_TERMINAL_PROMPT=0</c>, <c>GIT_DIR</c>·<c>GIT_WORK_TREE</c> 지움, 로그인 셸 <c>PATH</c>)으로 돌린다.
/// 사용자 체크아웃은 읽기(fetch·rev-parse)만 하고, 쓰기는 전용 worktree 에서만 한다. push 인자에는 <c>--force</c>·<c>-f</c>·'+' 접두를 쓰지 않는다.
/// </summary>
[OrandaService(typeof(ITeamGit))]
internal sealed class TeamGit(IExternalProcessRunner runner) : ITeamGit
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan PushLimit = TimeSpan.FromSeconds(120);

    private const int DiffChars = 64 * 1024;

    private readonly record struct Run(bool Ok, string Message, string Output)
    {
        public GitOutcome Outcome => new(Ok, Message);
    }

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

        var diff = await RunAsync(worktree, ["-c", "core.quotepath=false", "diff", "--cached", "--name-status", "--no-renames"], ct).ConfigureAwait(false);
        if (!diff.Ok)
        {
            return [];
        }

        var changes = new List<TeamChange>();
        foreach (var line in diff.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = line.IndexOf('\t');
            if (tab <= 0)
            {
                continue;
            }

            var path = line[(tab + 1)..].TrimEnd('\r').Replace('\\', '/');
            changes.Add(new TeamChange(line[..tab].Trim(), path));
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

    public async Task<GitOutcome> CommitAsync(string worktree, string message, string author, CancellationToken ct)
        => (await RunAsync(
            worktree,
            ["-c", $"user.name={author}", "-c", "user.email=oranda@localhost", "-c", "commit.gpgsign=false", "commit", "-m", message],
            ct).ConfigureAwait(false)).Outcome;

    public async Task<GitOutcome> PushAsync(string worktree, string branch, CancellationToken ct)
        => (await RunAsync(worktree, ["push", "-u", "origin", $"{branch}:{branch}"], ct, PushLimit).ConfigureAwait(false)).Outcome;

    public async Task<bool> ExistsOnBranchAsync(string root, string remoteBranch, string path, CancellationToken ct)
        => (await RunAsync(root, ["cat-file", "-e", $"origin/{remoteBranch}:{path}"], ct).ConfigureAwait(false)).Ok;

    public async Task<GitOutcome> RemoveWorktreeAsync(string root, string path, string branch, CancellationToken ct)
    {
        if (Directory.Exists(path))
        {
            var remove = await RunAsync(root, ["worktree", "remove", "--force", path], ct).ConfigureAwait(false);
            if (!remove.Ok)
            {
                if (remove.Message == LocalGit.MissingGit || remove.Message == LocalGit.TimedOut)
                {
                    return remove.Outcome;
                }

                try
                {
                    Directory.Delete(path, recursive: true);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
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

    private async Task<Run> RunAsync(string folder, IReadOnlyList<string> args, CancellationToken ct, TimeSpan? limit = null)
    {
        var env = new Dictionary<string, string?>
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_DIR"] = null,
            ["GIT_WORK_TREE"] = null,
        };
        if (LoginShellPath.Current() is { } path)
        {
            env["PATH"] = path;
        }

        try
        {
            var result = await runner.RunAsync(new ExternalProcessStart("git", args, folder, env, null, limit ?? Limit), ct).ConfigureAwait(false);
            if (result.TimedOut)
            {
                return new Run(false, LocalGit.TimedOut, "");
            }

            if (result.ExitCode != 0)
            {
                return new Run(false, LastLine(result.StandardError), "");
            }

            return new Run(true, "", result.StandardOutput);
        }
        catch (ExternalProcessException)
        {
            return new Run(false, LocalGit.MissingGit, "");
        }
    }

    private static string LastLine(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? LocalGit.Failed : lines[^1];
    }
}
