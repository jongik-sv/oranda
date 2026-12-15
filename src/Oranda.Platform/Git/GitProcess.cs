using System.Text.RegularExpressions;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Transfer.Copy.ExternalLoad;
using Oranda.Platform.Ai.Cli;

namespace Oranda.Platform.Git;

/// <summary>git 실행 한 번의 결과. <see cref="Output"/> 은 성공일 때 표준 출력.</summary>
internal readonly record struct GitRun(bool Ok, string Message, string Output)
{
    public GitOutcome Outcome => new(Ok, Message);
}

/// <summary><see cref="LocalGit"/>·<see cref="TeamGit"/> 가 함께 쓰는 git 실행: 같은 환경, 시간 제한, 실패 메시지(마지막 stderr 줄, 주소의 <c>user:password@</c> 제거).</summary>
internal static partial class GitProcess
{
    internal static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(60);

    internal const string MissingGit = "git 을 찾을 수 없습니다. git 을 설치하면 위키 기록이 남습니다.";

    internal const string TimedOut = "git 이 시간 안에 끝나지 않았습니다.";

    internal const string Failed = "git 이 실패했습니다.";

    [GeneratedRegex(@"(?<=://)[^/@\s]+@")]
    private static partial Regex Credentials();

    /// <param name="ceiling">주면 <c>GIT_CEILING_DIRECTORIES</c> 로 넘겨 그 위의 저장소로 올라가지 않게 한다.</param>
    internal static async Task<GitRun> RunAsync(
        IExternalProcessRunner runner, string folder, IReadOnlyList<string> args, CancellationToken ct, TimeSpan? limit = null, string? ceiling = null)
    {
        var env = new Dictionary<string, string?>
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_DIR"] = null,
            ["GIT_WORK_TREE"] = null,
        };
        if (ceiling is not null)
        {
            env["GIT_CEILING_DIRECTORIES"] = ceiling;
        }

        if (LoginShellPath.Current() is { } path)
        {
            env["PATH"] = path;
        }

        try
        {
            var result = await runner.RunAsync(new ExternalProcessStart("git", args, folder, env, null, limit ?? DefaultLimit), ct).ConfigureAwait(false);
            if (result.TimedOut)
            {
                return new GitRun(false, TimedOut, "");
            }

            if (result.ExitCode != 0)
            {
                return new GitRun(false, LastLine(result.StandardError), "");
            }

            return new GitRun(true, "", result.StandardOutput);
        }
        catch (ExternalProcessException)
        {
            return new GitRun(false, MissingGit, "");
        }
    }

    private static string LastLine(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? Failed : Credentials().Replace(lines[^1], "");
    }
}
