using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Composition;
using Oranda.Core.Transfer.Copy.ExternalLoad;

namespace Oranda.Platform.Git;

/// <summary>
/// 개인 SQL 위키 폴더의 로컬 git(<see cref="ILocalGit"/>). 실행기(<see cref="IExternalProcessRunner"/>)로 <c>git</c> 을 부른다.
/// git 출력 문구는 로캘에 따라 바뀌므로 성공·실패 판정에는 종료 코드와 출력 유무만 쓴다. 사용자 전역 설정과 무관하게 기록자·서명 설정을 인자로 준다.
/// 위 폴더의 저장소(예: 위키 폴더를 담은 다른 프로젝트)를 건드리지 않게 모든 호출에 <c>GIT_CEILING_DIRECTORIES</c>(폴더의 부모)를 주고
/// 물려받은 <c>GIT_DIR</c>·<c>GIT_WORK_TREE</c> 를 지우며, 폴더에 <c>.git</c> 이 없으면 기록·되돌리기를 실행하지 않는다.
/// 사용자에게 보일 수 있는 한국어 글은 App 이 <c>literals-en.json</c> 으로 옮긴다.
/// </summary>
[OrandaService(typeof(ILocalGit))]
internal sealed class LocalGit(IExternalProcessRunner runner) : ILocalGit
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    internal const string MissingGit = GitProcess.MissingGit;

    internal const string TimedOut = GitProcess.TimedOut;

    internal const string Failed = GitProcess.Failed;

    internal const string NotRepository = "이 폴더에 git 저장소(.git)가 없습니다.";

    public Task<bool> IsRepositoryAsync(string folder) => Task.FromResult(HasGit(folder));

    private static bool HasGit(string folder)
    {
        var git = Path.Combine(folder, ".git");
        return Directory.Exists(git) || File.Exists(git); // 워크트리·서브모듈은 .git 이 파일이다
    }

    public async Task<GitOutcome> InitAsync(string folder, CancellationToken ct)
    {
        var init = await RunAsync(folder, ["init"], ct).ConfigureAwait(false);
        if (!init.Outcome.Ok)
        {
            return init.Outcome;
        }

        return await CommitAllAsync(folder, "init SQL wiki", "oranda", ct).ConfigureAwait(false);
    }

    public async Task<GitOutcome> CommitAllAsync(string folder, string message, string author, CancellationToken ct)
    {
        if (!HasGit(folder))
        {
            return new GitOutcome(false, NotRepository);
        }

        var status = await RunAsync(folder, ["status", "--porcelain"], ct).ConfigureAwait(false);
        if (!status.Outcome.Ok)
        {
            return status.Outcome;
        }

        if (string.IsNullOrWhiteSpace(status.Output))
        {
            return new GitOutcome(true, "");
        }

        var add = await RunAsync(folder, ["add", "-A"], ct).ConfigureAwait(false);
        if (!add.Outcome.Ok)
        {
            return add.Outcome;
        }

        var commit = await RunAsync(
            folder,
            ["-c", $"user.name={author}", "-c", "user.email=oranda@localhost", "-c", "commit.gpgsign=false", "commit", "-m", message],
            ct).ConfigureAwait(false);
        return commit.Outcome;
    }

    public async Task<GitOutcome> ResetHardAsync(string folder, CancellationToken ct)
    {
        if (!HasGit(folder))
        {
            return new GitOutcome(false, NotRepository);
        }

        var reset = await RunAsync(folder, ["reset", "--hard", "HEAD"], ct).ConfigureAwait(false);
        if (!reset.Outcome.Ok)
        {
            return reset.Outcome;
        }

        return (await RunAsync(folder, ["clean", "-fd"], ct).ConfigureAwait(false)).Outcome;
    }

    public async Task<GitOutcome> RestoreAsync(string folder, string relativePath, CancellationToken ct)
    {
        if (!HasGit(folder))
        {
            return new GitOutcome(false, NotRepository);
        }

        var checkout = await RunAsync(folder, ["checkout", "HEAD", "--", relativePath], ct).ConfigureAwait(false);
        if (!checkout.Outcome.Ok)
        {
            return checkout.Outcome;
        }

        return (await RunAsync(folder, ["clean", "-fd", "--", relativePath], ct).ConfigureAwait(false)).Outcome;
    }

    public async Task<string?> UserNameAsync(CancellationToken ct)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var result = await RunAsync(home, ["config", "--global", "user.name"], ct).ConfigureAwait(false);
        if (!result.Outcome.Ok)
        {
            return null;
        }

        var name = result.Output.Trim();
        return name.Length == 0 ? null : name;
    }

    private async Task<(GitOutcome Outcome, string Output)> RunAsync(string folder, IReadOnlyList<string> args, CancellationToken ct)
    {
        // 폴더에 .git 이 없을 때 위 폴더의 저장소로 올라가지 않는다
        var run = await GitProcess.RunAsync(runner, folder, args, ct, Limit, Path.GetDirectoryName(Path.GetFullPath(folder))).ConfigureAwait(false);
        return (run.Outcome, run.Output);
    }
}
