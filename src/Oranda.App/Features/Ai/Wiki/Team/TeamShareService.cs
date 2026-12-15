using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Composition;
using Oranda.Core.Storage;
using Oranda.Core.Transfer.Copy.ExternalLoad;
using Oranda.Language.Ai.Wiki.Register;
using Oranda.Platform.Ai.Cli;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>팀 형식에 맞추는 방법.</summary>
public enum TeamShareMethod
{
    /// <summary>팀 설정(<c>oranda-wiki.json</c>)의 등록 명령으로 바꾼다.</summary>
    RegisterCommand,

    /// <summary>AI 가 팀 쿼리 문서 형식을 찾아 맞춘다.</summary>
    AiAdapt,

    /// <summary>개인 쿼리 파일을 그대로 넣는다.</summary>
    PlainCopy,
}

/// <summary>준비(<see cref="TeamShareService.PrepareAsync"/>)의 진행 단계(창의 상태 글).</summary>
public enum TeamShareStage
{
    /// <summary>팀 위키(origin)를 받는 중.</summary>
    Fetching,

    /// <summary>전용 worktree 에서 팀 형식으로 바꾸는 중.</summary>
    Converting,
}

/// <summary>팀 위키 검사 한 줄.</summary>
/// <param name="Level"><c>ok</c> · <c>warn</c> · <c>error</c>.</param>
/// <param name="Message">사용자에게 보일 글.</param>
/// <param name="Source">해당 개인 쿼리(<c>queries/…</c>). 전체에 걸린 검사면 null.</param>
public sealed record TeamCheck(string Level, string Message, string? Source);

/// <summary>올릴 팀 위키.</summary>
/// <param name="RepoFolder">사용자가 고른 팀 위키 폴더.</param>
/// <param name="Repo">저장소 뿌리·origin·기본 브랜치.</param>
/// <param name="Config">팀 설정(사용자 체크아웃에서 읽음).</param>
/// <param name="Method">맞춤 방법.</param>
/// <param name="BlockedReason">AI 맞춤을 쓸 수 없어 그대로 복사로 정한 까닭(화면 안내). 다른 방법이면 null.</param>
public sealed record TeamShareTarget(string RepoFolder, TeamRepoInfo Repo, TeamWikiConfig Config, TeamShareMethod Method, string? BlockedReason);

/// <summary>준비(변환·검사) 결과. <see cref="CanPush"/> 가 거짓이면 worktree·브랜치는 이미 지웠다.</summary>
/// <param name="Target">올릴 팀 위키.</param>
/// <param name="Branch">새 브랜치(겹치면 <c>-2</c>… 를 붙인 것).</param>
/// <param name="WorktreePath">올리기 전용 worktree. worktree 를 만들기 전에 거부했으면 빈 글.</param>
/// <param name="Changes">바뀐 파일.</param>
/// <param name="Diff">담긴 변경의 diff.</param>
/// <param name="Checks">팀 위키 검사.</param>
/// <param name="Mapping">개인 쿼리 상대 경로 → 팀 저장소 경로.</param>
/// <param name="CanPush">push 해도 된다.</param>
/// <param name="Refusal">거부 까닭.</param>
/// <param name="Questions">올리는 질문들(고른 순서). 기록 글·머지 요청 제목·본문에 쓴다.</param>
/// <param name="ContribFolder">이 계획의 기여 폴더(worktree 의 팀 설정으로 채운 것, <c>/</c> 구분). push 직전 검사에 쓴다.</param>
public sealed record TeamSharePlan(
    TeamShareTarget Target,
    string Branch,
    string WorktreePath,
    IReadOnlyList<TeamChange> Changes,
    string Diff,
    IReadOnlyList<TeamCheck> Checks,
    IReadOnlyList<(string RelativePath, string TeamPath)> Mapping,
    bool CanPush,
    string? Refusal,
    IReadOnlyList<string>? Questions = null,
    string? ContribFolder = null);

/// <summary>push 결과. 성공이면 <see cref="MergeRequestUrl"/> 이 「새 머지 요청」 주소(알 수 없는 원격이면 null).</summary>
/// <param name="Marking">
/// 개인 위키에 올림 표시를 남기는 일(성공한 push 뒤 뒤에서 돈다: 업무 잠금을 쥔 정리가 끝날 때까지 기다릴 수 있다). 표시할 것이 없으면 null.
/// 던지지 않는다. 실패면 <see cref="WikiFileOutcome.Message"/> 가 보일 글(「올렸으나 … 남기지 못했습니다」).
/// </param>
public sealed record TeamShareResult(bool Ok, string Message, string? MergeRequestUrl, Task<WikiFileOutcome>? Marking = null);

/// <summary>「반영 확인」 결과: 「반영됨」 으로 바꾼 쿼리 수와 덧붙일 안내(git 기록을 못 남겼거나 git 을 찾지 못함 등, 없으면 null).</summary>
public sealed record TeamMergeCheck(int Changed, string? Note);

/// <summary>
/// 개인 위키 쿼리를 팀 위키 저장소에 올린다. 사용자 체크아웃의 작업 트리·현재 브랜치는 건드리지 않고, 앱 데이터 폴더의 전용 worktree
/// (<c>&lt;team-wiki&gt;/&lt;뿌리 경로 SHA-256 앞 8자&gt;/&lt;브랜치의 / → _&gt;</c>)에서 새 <c>contrib/…</c> 브랜치로만 한다.
/// 순서: fetch → 새 브랜치 worktree → 방법별 변환(등록 명령 / AI 맞춤 / 그대로 복사) → 바뀐 파일·diff·검사 → (사용자가 본 뒤) 기록·push → 올림 표시 → worktree 지움.
/// 바뀐 파일이 기여 폴더 밖에 있거나 오류 검사가 있으면 push 하지 않는다. 강제 push 는 하지 않는다.
/// </summary>
[OrandaService(typeof(TeamShareService))]
public sealed class TeamShareService(
    SettingsService settings,
    ITeamGit git,
    IExternalProcessRunner processes,
    IWikiAgentRunner agent,
    IAppDataPaths paths,
    IWikiConsentGate? consent = null,
    ITeamShareMarks? marks = null,
    ILocalGit? localGit = null)
{
    private static readonly TimeSpan RegisterLimit = TimeSpan.FromSeconds(120);

    private const int MaxBranchSuffix = 10;

    /// <summary>앞선 push 시도에서 이미 기록(commit)한 worktree. 다시 시도할 때 담긴 변경이 없는 것이 정상인지 가린다.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _committed = new(StringComparer.Ordinal);

    /// <summary>이 서비스가 만들어 아직 쓰는(준비 중·미리 본·push 를 다시 시도할) worktree. 남은 worktree 치우기가 건드리지 않는다.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _active = new(StringComparer.Ordinal);

    /// <summary>조립 시험용: 컨테이너가 넣은 의존.</summary>
    internal (ITeamGit Git, IExternalProcessRunner Processes, IWikiAgentRunner Agent, IAppDataPaths Paths, IWikiConsentGate? Consent, ITeamShareMarks? Marks, ILocalGit? LocalGit) Wiring
        => (git, processes, agent, paths, consent, marks, localGit);

    /// <summary>
    /// 팀 위키 폴더를 살펴 올릴 곳과 방법을 정한다. 저장소가 아니거나 origin 이 없으면 null, git 을 찾지 못하면 <see cref="TeamGitMissingException"/>.
    /// 저장소를 알면 앞선 실행(앱이 꺼지는 등)이 남긴 이 저장소의 앱 worktree 를 치운다(<see cref="SweepAsync"/>).
    /// </summary>
    public async Task<TeamShareTarget?> InspectAsync(string teamFolder, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(teamFolder);
        var repo = await git.InspectAsync(teamFolder, ct).ConfigureAwait(false);
        if (repo is null)
        {
            return null;
        }

        await SweepAsync(repo.Root, ct).ConfigureAwait(false);

        var config = TeamWikiConfig.Load(repo.Root);
        if (config.RegisterCommand is { Count: > 0 })
        {
            return new TeamShareTarget(teamFolder, repo, config, TeamShareMethod.RegisterCommand, null);
        }

        var blocked = AiBlockedReason(teamFolder, repo.Root);
        return new TeamShareTarget(teamFolder, repo, config, blocked is null ? TeamShareMethod.AiAdapt : TeamShareMethod.PlainCopy, blocked);
    }

    /// <summary>
    /// 올릴 변경을 전용 worktree 에 만들고 검사한다. 거부·오류면 worktree·브랜치를 지운 계획(<see cref="TeamSharePlan.CanPush"/> 거짓)을 돌려준다.
    /// 취소되면 worktree 를 지우고 <see cref="OperationCanceledException"/> 을 다시 던진다.
    /// UI 문맥(UI 스레드)에서 불러야 한다: AI 맞춤이면 첫 git 일 전에 위키 사용 확인 창(<see cref="IWikiConsentGate"/>)을 띄울 수 있다.
    /// </summary>
    public async Task<TeamSharePlan> PrepareAsync(TeamShareTarget target, SqlWikiArea area, IReadOnlyList<WikiQueryItem> items, string author, string branch, CancellationToken ct, IProgress<TeamShareStage>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(author);
        ArgumentNullException.ThrowIfNull(branch);

        var questions = items.Select(i => OneLine(i.Document?.Question ?? i.RelativePath)).ToList();
        TeamSharePlan Refuse(string name, string worktree, string refusal, IReadOnlyList<TeamCheck>? checks = null) =>
            new(target, name, worktree, [], "", checks ?? [], [], false, refusal, questions);

        if (items.Count == 0)
        {
            return Refuse(branch, "", WikiText.L(TeamText.NoItems));
        }

        if (items.FirstOrDefault(i => i.Document is null) is { } unreadable)
        {
            return Refuse(branch, "", WikiText.F(TeamText.Unreadable, unreadable.RelativePath));
        }

        if (items.FirstOrDefault(i => i.Document!.Status == QueryStatus.PendingReview) is { } pending)
        {
            return Refuse(branch, "", WikiText.F(TeamText.PendingReview, pending.Document!.Question));
        }

        if (items.FirstOrDefault(i => !File.Exists(SourcePath(area, i))) is { } missing)
        {
            return Refuse(branch, "", WikiText.F(TeamText.SourceMissing, missing.RelativePath));
        }

        if (!TeamShareNames.IsValidBranch(branch))
        {
            return Refuse(branch, "", WikiText.F(TeamText.BadBranch, branch));
        }

        // 사용 확인 창은 UI 스레드에서 떠야 한다: 아래 await 들이 스레드 풀로 넘어가기 전에(호출한 UI 문맥에서) 먼저 묻는다.
        // 리터럴·값 든 주석이 남은 쿼리가 하나라도 있으면 AI 에 보내지 않는다(등록의 넣기와 같은 관문). 쿼리 문서에는 접속이 없으므로
        // 등록 흐름이 알 수 없는 접속을 가리듯 전역 MaskLiterals 설정과 관계없이 늘 살핀다.
        string? aiFallback = null;
        if (target.Method == TeamShareMethod.AiAdapt)
        {
            var (_, left) = Register.WikiRegisterFlow.Ingestable(area, [.. items.Select(i => i.RelativePath)], mask: true);
            aiFallback = left > 0 ? WikiText.L(TeamText.AiValuesLeft) : await AiConsentAsync(target, ct).ConfigureAwait(true);
        }

        var root = target.Repo.Root;
        progress?.Report(TeamShareStage.Fetching);
        var fetch = await git.FetchAsync(root, ct).ConfigureAwait(false);
        if (!fetch.Ok)
        {
            return Refuse(branch, "", WikiText.F(TeamText.FetchFailed, Scrub(WikiText.L(fetch.Message))));
        }

        var name = await FreeBranchAsync(root, branch, ct).ConfigureAwait(false);
        if (name is null)
        {
            return Refuse(branch, "", WikiText.F(TeamText.BranchTaken, branch));
        }

        var worktree = WorktreePath(root, name);
        var startPoint = "origin/" + target.Repo.DefaultBranch;
        _active[worktree] = 0; // 만드는 동안에도 치우기가 건드리지 않게
        try
        {
            if (Directory.Exists(worktree))
            {
                // 앞선 실행이 남긴 앱 소유 폴더(브랜치는 없다: 위에서 비어 있는 이름을 골랐다).
                await git.RemoveWorktreeAsync(root, worktree, name, ct).ConfigureAwait(false);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(worktree)!);
            var add = await git.AddWorktreeAsync(root, worktree, name, startPoint, ct).ConfigureAwait(false);
            if (!add.Ok)
            {
                await DropAsync(root, worktree, name).ConfigureAwait(false);
                return Refuse(name, "", WikiText.F(TeamText.WorktreeFailed, Scrub(WikiText.L(add.Message))));
            }

            // 기여 폴더·등록 명령은 받은 기본 브랜치(worktree)의 설정을 따른다: 사용자 체크아웃에서 고친 설정으로 다른 명령을 돌리거나 검사를 넓히지 않는다.
            progress?.Report(TeamShareStage.Converting);
            var config = TeamWikiConfig.Load(worktree);
            var contrib = Clean(config.ContribFolderFor(author));
            var checks = new List<TeamCheck>();
            var mapping = new List<(string RelativePath, string TeamPath)>();
            var adapted = false;
            switch (target.Method)
            {
                case TeamShareMethod.RegisterCommand:
                    if (config.RegisterCommand is { Count: > 0 } command)
                    {
                        await RunRegisterAsync(command, area, items, author, worktree, checks, mapping, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        checks.Add(Error(WithHint(WikiText.L(TeamText.RegisterNoCommand))));
                    }

                    break;
                case TeamShareMethod.AiAdapt:
                    var (ran, fallback) = aiFallback is not null ? (false, aiFallback) : await AdaptAsync(area, items, contrib, worktree, ct).ConfigureAwait(false);
                    if (!ran)
                    {
                        checks.Add(new TeamCheck("warn", fallback!, null));
                        if (fallback == WikiText.L(TeamText.AiFailed))
                        {
                            // 실패한 AI 가 반쯤 쓴 파일을 남기지 않게 worktree 를 새로 만든다(ITeamGit 에는 되돌리기가 없다).
                            await git.RemoveWorktreeAsync(root, worktree, name, CancellationToken.None).ConfigureAwait(false);
                            var again = await git.AddWorktreeAsync(root, worktree, name, startPoint, ct).ConfigureAwait(false);
                            if (!again.Ok)
                            {
                                await DropAsync(root, worktree, name).ConfigureAwait(false);
                                return Refuse(name, "", WikiText.F(TeamText.WorktreeFailed, Scrub(WikiText.L(again.Message))), checks);
                            }
                        }

                        Copy(area, items, contrib, worktree, mapping);
                    }

                    adapted = ran;
                    break;
                default:
                    Copy(area, items, contrib, worktree, mapping);
                    break;
            }

            checks.AddRange(ValueWarnings(items));
            var changes = await git.ChangesAsync(worktree, ct).ConfigureAwait(false);
            var diff = Translated(await git.DiffAsync(worktree, ct).ConfigureAwait(false));
            if (adapted)
            {
                mapping.AddRange(MapAdapted(items, changes, contrib));
            }

            string? refusal = null;
            if (changes.FirstOrDefault(c => !Inside(c.Path, contrib)) is { } outside)
            {
                refusal = WikiText.F(TeamText.OutsideContrib, outside.Path);
            }
            else if (checks.Any(c => c.Level == "error"))
            {
                refusal = WikiText.L(TeamText.HasErrors);
            }
            else if (changes.Count == 0)
            {
                refusal = WikiText.L(TeamText.NoChanges);
            }
            else if (diff.Length == 0)
            {
                refusal = WikiText.L(TeamText.NoPreview); // 보지 못한 변경은 올리지 않는다
            }

            if (refusal is not null)
            {
                await DropAsync(root, worktree, name).ConfigureAwait(false);
            }

            return new TeamSharePlan(target, name, worktree, changes, diff, checks, mapping, refusal is null, refusal, questions, contrib);
        }
        catch (OperationCanceledException)
        {
            await DropAsync(root, worktree, name).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await DropAsync(root, worktree, name).ConfigureAwait(false);
            return Refuse(name, "", WikiText.F(TeamText.PrepareFailed, ex.Message));
        }
        catch (Exception)
        {
            // 뜻밖의 예외도 worktree·브랜치를 남기지 않는다(다음 시도가 조용히 -2 가 되지 않게).
            await DropAsync(root, worktree, name).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>worktree·로컬 브랜치를 지우고(취소하지 않는다) 쓰는 worktree 목록에서 뺀다.</summary>
    private async Task DropAsync(string root, string worktree, string branch)
    {
        try
        {
            await git.RemoveWorktreeAsync(root, worktree, branch, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _active.TryRemove(worktree, out _);
            _committed.TryRemove(worktree, out _);
        }
    }

    /// <summary>
    /// 올릴 쿼리마다 SQL 에 리터럴 값(값 든 주석·힌트 포함)이 남았으면 경고 한 줄(막지 않는다): 팀 위키에는 그대로 올라간다.
    /// 등록 흐름의 값 점검과 같은 살피기(<see cref="SqlValueScanner.Scan"/>, 운영처럼)를 방법과 관계없이 쓴다.
    /// </summary>
    private static IEnumerable<TeamCheck> ValueWarnings(IReadOnlyList<WikiQueryItem> items)
    {
        foreach (var item in items)
        {
            if (item.Document?.Sql is not { Length: > 0 } sql)
            {
                continue;
            }

            var scan = SqlValueScanner.Scan(sql, production: true);
            var count = scan.Values.Count + scan.Comments.Count;
            if (count > 0)
            {
                yield return new TeamCheck("warn", WikiText.F(TeamText.ValuesLeftWarn, count), item.RelativePath);
            }
        }
    }

    /// <summary>git 이 diff 를 자르며 붙인 「…(잘림)」 을 화면 언어로 바꾼다.</summary>
    private static string Translated(string diff)
    {
        var cut = "\n" + TeamText.Truncated;
        return diff.EndsWith(cut, StringComparison.Ordinal) ? diff[..^TeamText.Truncated.Length] + WikiText.L(TeamText.Truncated) : diff;
    }

    /// <summary>
    /// 준비한 변경을 기록하고 새 브랜치로 push 한다. push 가 실패하면 worktree 를 남겨 다시 시도할 수 있다(다시 시도는 기록을 또 하지 않는다).
    /// 성공하면 개인 위키에 올림 표시를 남기고 worktree·로컬 브랜치를 지운 뒤 「새 머지 요청」 주소를 돌려준다.
    /// </summary>
    public async Task<TeamShareResult> PushAsync(TeamSharePlan plan, SqlWikiArea area, string author, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(author);
        if (!plan.CanPush || string.IsNullOrEmpty(plan.WorktreePath) || !TeamShareNames.IsValidBranch(plan.Branch))
        {
            return new TeamShareResult(false, WikiText.L(TeamText.NotReady), null);
        }

        var questions = plan.Questions is { Count: > 0 } q ? q : [.. plan.Mapping.Select(m => m.RelativePath)];
        var contrib = plan.ContribFolder is { Length: > 0 } folder ? Clean(folder) : Clean(TeamWikiConfig.Load(plan.WorktreePath).ContribFolderFor(author));
        var pending = await git.ChangesAsync(plan.WorktreePath, ct).ConfigureAwait(false);
        if (pending.Count == 0 && !_committed.ContainsKey(plan.WorktreePath))
        {
            return new TeamShareResult(false, WikiText.L(TeamText.NothingCommitted), null); // 변경 목록을 읽지 못했거나 사라졌다: 빈 브랜치를 올리지 않는다
        }

        if (pending.Count > 0)
        {
            if (pending.FirstOrDefault(c => !Inside(c.Path, contrib)) is { } outside)
            {
                return new TeamShareResult(false, WikiText.F(TeamText.OutsideContrib, outside.Path), null);
            }

            if (!SameChanges(pending, plan.Changes))
            {
                return new TeamShareResult(false, WikiText.L(TeamText.ChangedSincePreview), null);
            }

            var message = "share: " + (questions.Count > 0 ? questions[0] : plan.Branch) + (questions.Count > 1 ? $" (+{questions.Count - 1})" : "");
            var commit = await git.CommitAsync(plan.WorktreePath, message, author, ct).ConfigureAwait(false);
            if (!commit.Ok)
            {
                return new TeamShareResult(false, WikiText.F(TeamText.CommitFailed, Scrub(WikiText.L(commit.Message))), null);
            }

            _committed[plan.WorktreePath] = true;
        }

        var push = await git.PushAsync(plan.WorktreePath, plan.Branch, ct).ConfigureAwait(false);
        if (!push.Ok)
        {
            return new TeamShareResult(false, WikiText.F(TeamText.PushFailed, Scrub(WikiText.L(push.Message))), null);
        }

        // 원격에는 이미 올라갔다: 아래 일은 취소하지 않고 끝까지 한다. 올림 표시는 업무 잠금을 기다릴 수 있으므로(정리가 AI 를 돌리는 동안)
        // worktree 를 먼저 지우고 결과를 돌려준 뒤 뒤에서 남긴다.
        var repo = plan.Target.Repo;
        await DropAsync(repo.Root, plan.WorktreePath, plan.Branch).ConfigureAwait(false);
        var url = TeamShareNames.MergeRequestUrl(repo.OriginUrl, plan.Branch, repo.DefaultBranch, Title(questions), Description(plan.Target.Config, questions));
        var marking = marks is not null && plan.Mapping.Count > 0 ? MarkSharedInBackground(marks, area, plan.Mapping, author) : null;
        return new TeamShareResult(true, WikiText.F(TeamText.Pushed, plan.Branch), url, marking);
    }

    /// <summary>올림 표시를 뒤에서 남긴다. 던지지 않는다: 실패는 보일 글(<see cref="TeamText.MarkFailed"/>)을 담은 결과로.</summary>
    private static Task<WikiFileOutcome> MarkSharedInBackground(ITeamShareMarks marks, SqlWikiArea area, IReadOnlyList<(string RelativePath, string TeamPath)> mapping, string author) =>
        Task.Run(async () =>
        {
            try
            {
                var mark = await marks.MarkSharedAsync(area, mapping, author, CancellationToken.None).ConfigureAwait(false);
                return mark.Ok ? mark : mark with { Message = WikiText.F(TeamText.MarkFailed, WikiText.L(mark.Message)) };
            }
#pragma warning disable CA1031 // 올림은 이미 끝났다: 표시가 어떻게 실패하든 까닭을 알릴 뿐 던지지 않는다(지켜보는 이가 없을 수 있다).
            catch (Exception ex)
#pragma warning restore CA1031
            {
                return new WikiFileOutcome(false, WikiText.F(TeamText.MarkFailed, ex.Message));
            }
        });

    /// <summary>
    /// 준비만 하고 올리지 않을 때: worktree·로컬 브랜치를 지운다. 거부한 계획은 준비가 이미 지웠으므로(또는 만들지 않았으므로) 아무것도 하지 않는다.
    /// 지우기는 취소하지 않는다(<paramref name="ct"/> 를 쓰지 않는다): 창을 닫으며 부르므로 반쯤 지운 채 남기지 않는다.
    /// </summary>
    public async Task CancelAsync(TeamSharePlan plan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!plan.CanPush || string.IsNullOrEmpty(plan.WorktreePath) || !TeamShareNames.IsValidBranch(plan.Branch))
        {
            return;
        }

        await DropAsync(plan.Target.Repo.Root, plan.WorktreePath, plan.Branch).ConfigureAwait(false);
    }

    /// <summary>
    /// fetch 뒤, 개인 위키의 올린(shared) 쿼리 가운데 팀 경로가 <c>origin/&lt;기본&gt;</c> 에 있는 것을 반영됨(merged)으로 표시한다. 바꾼 파일 수와 안내를 돌려준다
    /// (파일을 바꿨으면 git 기록을 못 남겼어도 그 수). fetch 가 실패해도 마지막으로 받은 원격 상태로 확인한다. 팀 경로가 없는(맞춘 파일을 알 수 없던) 쿼리는 건너뛴다.
    /// </summary>
    public async Task<TeamMergeCheck> RefreshMergedAsync(string teamFolder, SqlWikiArea area, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(teamFolder);
        ArgumentNullException.ThrowIfNull(area);
        TeamRepoInfo? repo;
        try
        {
            repo = await git.InspectAsync(teamFolder, ct).ConfigureAwait(false);
        }
        catch (TeamGitMissingException)
        {
            return new TeamMergeCheck(0, WikiText.L(TeamText.GitMissing));
        }

        if (repo is null)
        {
            return new TeamMergeCheck(0, null);
        }

        await git.FetchAsync(repo.Root, ct).ConfigureAwait(false);
        var merged = new List<string>();
        foreach (var item in SqlWikiCatalog.Queries(area.SqlFolder))
        {
            if (item.Document is { Status: QueryStatus.Shared, TeamPath: { Length: > 0 } teamPath }
                && await git.ExistsOnBranchAsync(repo.Root, repo.DefaultBranch, teamPath, ct).ConfigureAwait(false))
            {
                merged.Add(item.RelativePath);
            }
        }

        if (merged.Count == 0 || marks is null)
        {
            return new TeamMergeCheck(0, null);
        }

        var author = (localGit is null ? null : await localGit.UserNameAsync(ct).ConfigureAwait(false)) ?? Environment.UserName;
        var outcome = await marks.MarkMergedAsync(area, merged, author, ct).ConfigureAwait(false);
        return outcome.Ok ? new TeamMergeCheck(merged.Count, outcome.Note) : new TeamMergeCheck(0, WikiText.L(outcome.Message));
    }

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

    // ---------- 방법 판별 ----------

    /// <summary>
    /// 이 팀 위키에 「AI 로 맞추기」를 쓸 수 없는 까닭(쓸 수 있으면 null). <see cref="InspectAsync"/> 는 등록 명령이 있으면 AI 를 살피지 않으므로
    /// 창이 방법 고르기에 「AI 로 맞추기」를 보일지 정할 때 쓴다.
    /// </summary>
    internal string? AiBlockedReasonFor(TeamShareTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return AiBlockedReason(target.RepoFolder, target.Repo.Root);
    }

    /// <summary>AI 맞춤을 쓸 수 없는 까닭. 전역 AI 가 막혔거나, 이 팀 폴더(또는 저장소 뿌리)를 붙인 위키 항목 중 사용 확인을 받은 것이 없으면.</summary>
    private string? AiBlockedReason(string teamFolder, string root) =>
        WikiAttachFlow.BlockedReason(settings.Current.Ai, "")
        ?? (TeamEntry(teamFolder, root) is null ? WikiText.L(TeamText.NoTeamWikiEntry) : null);

    private AiWikiEntry? TeamEntry(string teamFolder, string root) =>
        settings.Current.Ai.Wiki.Entries.FirstOrDefault(e => e.ConsentHash is not null && (WikiNames.SameFolder(e.Folder, teamFolder) || WikiNames.SameFolder(e.Folder, root)));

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

    // ---------- 등록 명령 ----------

    /// <summary>
    /// 팀 등록 명령: <c>&lt;명령…&gt; --author &lt;이름&gt; &lt;절대 경로.md&gt;…</c>, 작업 폴더 = worktree, 120초. 첫 마디가 저장소 상대 경로면 worktree 기준 절대 경로로,
    /// 이름만이면 PATH 에서 찾는다. 답(JSON)의 검사·대상 경로를 모은다. JSON 이 아니거나 사용 오류·실행 실패·시간 초과면 오류 검사 한 줄.
    /// </summary>
    private async Task RunRegisterAsync(
        IReadOnlyList<string> command,
        SqlWikiArea area,
        IReadOnlyList<WikiQueryItem> items,
        string author,
        string worktree,
        List<TeamCheck> checks,
        List<(string RelativePath, string TeamPath)> mapping,
        CancellationToken ct)
    {
        var exe = command[0];
        if ((exe.Contains('/', StringComparison.Ordinal) || exe.Contains('\\', StringComparison.Ordinal)) && !Path.IsPathRooted(exe))
        {
            exe = Path.GetFullPath(Path.Combine(worktree, exe.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
        }

        var sources = items.Select(i => SourcePath(area, i)).ToList();
        // 기여 폴더 검사와 같은 다듬은 이름(공백 → '-')을 넘긴다: 날 이름이면 등록 명령이 contrib/<날 이름>/ 에 써 기여 폴더 밖으로 거부된다.
        List<string> args = [.. command.Skip(1), "--author", TeamShareNames.AuthorSegment(author), .. sources];
        var env = new Dictionary<string, string?>();
        if (LoginShellPath.Current() is { } path)
        {
            env["PATH"] = path;
        }

        ExternalProcessResult result;
        try
        {
            result = await processes.RunAsync(new ExternalProcessStart(exe, args, worktree, env, null, RegisterLimit), ct).ConfigureAwait(false);
        }
        catch (ExternalProcessException ex)
        {
            // 명령을 띄우지 못했다(없음·권한·Windows 에서 sh 스크립트 등): 다른 방법으로 올릴 수 있다고 알린다.
            checks.Add(Error(WithHint(WikiText.F(TeamText.RegisterStartFailed, Scrub(ex.Message)))));
            return;
        }

        if (result.TimedOut)
        {
            checks.Add(Error(WikiText.L(TeamText.RegisterTimedOut)));
            return;
        }

        var lastError = Scrub(LastLine(result.StandardError));
        var json = ParseOutput(result.StandardOutput);
        if (json is null)
        {
            var detail = lastError ?? Scrub(LastLine(result.StandardOutput)) ?? WikiText.F(TeamText.RegisterFailed, result.ExitCode);
            var message = WikiText.F(TeamText.RegisterBadOutput, detail);
            checks.Add(Error(result.ExitCode is 126 or 127 ? WithHint(message) : message)); // 126·127: 셸이 명령을 찾지 못했거나 실행할 수 없다
            return;
        }

        bool? ok;
        using (json)
        {
            var root = json.RootElement;
            ok = root.TryGetProperty("ok", out var okValue) && okValue.ValueKind is JsonValueKind.True or JsonValueKind.False ? okValue.GetBoolean() : null;
            var usage = Str(root, "error");
            if (usage is { Length: > 0 })
            {
                checks.Add(Error(WikiText.F(TeamText.RegisterUsage, Scrub(usage))));
            }
            else if (!root.TryGetProperty("files", out var none) || none.ValueKind != JsonValueKind.Array)
            {
                // 사용 오류가 아닌데 files 가 없다: 어느 쿼리도 바꿨다는 답이 없다.
                checks.AddRange(items.Select(i => new TeamCheck("warn", WikiText.L(TeamText.RegisterMissingFile), i.RelativePath)));
            }

            if (root.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var file in files.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.Object))
                {
                    var source = Str(file, "source") ?? "";
                    var relative = MatchSource(source, area, items);
                    if (relative is not null)
                    {
                        seen.Add(relative);
                        var target = Str(file, "target") ?? "";
                        if (RepoPath(worktree, target) is { } teamPath)
                        {
                            mapping.Add((relative, teamPath));
                        }
                        else
                        {
                            checks.Add(new TeamCheck("warn", WikiText.F(TeamText.RegisterTargetOutside, Scrub(target)), relative));
                        }
                    }

                    if (file.TryGetProperty("checks", out var list) && list.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var check in list.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object))
                        {
                            var level = Str(check, "level") is "ok" or "warn" or "error" ? Str(check, "level")! : "warn";
                            checks.Add(new TeamCheck(level, Scrub(Str(check, "message")) ?? "", relative ?? (source.Length > 0 ? Scrub(source) : null)));
                        }
                    }
                }

                foreach (var item in items.Where(i => !seen.Contains(i.RelativePath)))
                {
                    checks.Add(new TeamCheck("warn", WikiText.L(TeamText.RegisterMissingFile), item.RelativePath));
                }
            }
        }

        if ((result.ExitCode != 0 || ok == false) && !checks.Any(c => c.Level == "error"))
        {
            checks.Add(Error(lastError is null ? WikiText.F(TeamText.RegisterFailed, result.ExitCode) : WikiText.F(TeamText.RegisterFailedWith, lastError)));
        }
    }

    /// <summary>등록 명령 답: stdout 전체가 JSON 객체면 그것, 아니면 <c>{</c> 로 시작하는 마지막 줄(앞에 다른 출력이 섞인 경우). 못 읽으면 null.</summary>
    private static JsonDocument? ParseOutput(string? stdout)
    {
        var text = (stdout ?? "").Trim();
        var candidates = new List<string> { text };
        var last = text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith('{'));
        if (last is not null && last != text)
        {
            candidates.Add(last);
        }

        foreach (var candidate in candidates.Where(c => c.StartsWith('{')))
        {
            try
            {
                var doc = JsonDocument.Parse(candidate);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    return doc;
                }

                doc.Dispose();
            }
            catch (JsonException)
            {
            }
        }

        return null;
    }

    /// <summary>화면에 보일 명령 출력에서 주소의 <c>사용자:비밀번호@</c> 를 지운다(<see cref="TeamShareNames.ScrubText"/>).</summary>
    private static string? Scrub(string? text) => text is null ? null : TeamShareNames.ScrubText(text);

    private static string WithHint(string message) => message + " " + WikiText.L(TeamText.RegisterOtherMethods);

    /// <summary>등록 명령 답의 <c>source</c>(보낸 절대 경로, 또는 <c>queries/…</c>)에 맞는 개인 쿼리 상대 경로.</summary>
    private static string? MatchSource(string source, SqlWikiArea area, IReadOnlyList<WikiQueryItem> items)
    {
        if (source.Length == 0)
        {
            return null;
        }

        if (!Path.IsPathRooted(source))
        {
            var relative = Clean(source);
            return items.FirstOrDefault(i => string.Equals(i.RelativePath, relative, StringComparison.Ordinal))?.RelativePath;
        }

        var wanted = Comparable(source);
        return items.FirstOrDefault(i => string.Equals(Comparable(SourcePath(area, i)), wanted, PathComparison))?.RelativePath;
    }

    // ---------- AI 맞춤 ----------

    /// <summary>
    /// AI 맞춤 전 확인. 쓸 수 있고 사용 확인을 받았으면 null, 아니면 그대로 복사로 갈 경고 글: 전역 AI 차단·사용 확인 받은 항목 없음(<see cref="TeamText.AiUnavailable"/>),
    /// 확인 거절·확인 창 실패(<see cref="TeamText.AiConsentRefused"/>). 확인 창을 띄울 수 있어 UI 문맥을 지킨다(<c>ConfigureAwait(true)</c>).
    /// </summary>
    private async Task<string?> AiConsentAsync(TeamShareTarget target, CancellationToken ct)
    {
        var entry = TeamEntry(target.RepoFolder, target.Repo.Root);
        if (WikiAttachFlow.BlockedReason(settings.Current.Ai, "") is not null || entry is null)
        {
            return WikiText.L(TeamText.AiUnavailable);
        }

        if (consent is null)
        {
            return WikiText.L(TeamText.AiConsentRefused);
        }

        try
        {
            return await consent.EnsureConsentAsync(entry, ct).ConfigureAwait(true) ? null : WikiText.L(TeamText.AiConsentRefused);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // 확인 창이 어떻게 실패하든 AI 를 돌리지 않고 그대로 복사로 이어 간다.
        catch (Exception)
#pragma warning restore CA1031
        {
            return WikiText.L(TeamText.AiConsentRefused);
        }
    }

    /// <summary>
    /// AI 로 팀 형식에 맞춘다(사용 확인은 <see cref="AiConsentAsync"/> 가 먼저 받았다). 실패·시간 초과면 (false, <see cref="TeamText.AiFailed"/>).
    /// 개인 쿼리 파일은 첨부 파일로 보낸다(실행기가 위키 폴더 밖 임시 폴더에 쓴다): 개인 위키 폴더를 AI 에게 열지 않는다.
    /// </summary>
    private async Task<(bool Ran, string? Fallback)> AdaptAsync(SqlWikiArea area, IReadOnlyList<WikiQueryItem> items, string contrib, string worktree, CancellationToken ct)
    {
        var files = new List<AiFileAttachment>();
        foreach (var item in items)
        {
            var path = SourcePath(area, item);
            var text = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            files.Add(new AiFileAttachment(Path.GetFileName(path), AiFileKind.Text, new FileInfo(path).Length, text));
        }

        var seconds = settings.Current.Ai.Wiki.TimeoutSeconds;
        var timeout = TimeSpan.FromSeconds(seconds);
        var request = new WikiRunRequest(
            worktree,
            WikiMode.Skill,
            TeamSharePrompts.Adapt(contrib, [.. files.Select(f => f.Name)]),
            null,
            timeout,
            Files: files,
            Profile: WikiToolProfile.Ingest);

        var finished = false;
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(timeout);
        try
        {
            await foreach (var e in agent.RunAsync(request, timer.Token).ConfigureAwait(false))
            {
                if (e is AiError)
                {
                    break;
                }

                if (e is AiFinal)
                {
                    finished = true;
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            finished = false; // 시간 초과
        }
#pragma warning disable CA1031 // AI 실행이 어떻게 실패하든 그대로 복사로 이어 간다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            finished = false;
        }

        return finished ? (true, null) : (false, WikiText.L(TeamText.AiFailed));
    }

    /// <summary>
    /// AI 가 새로 쓴 파일(기여 폴더 안, A)을 개인 쿼리에 잇는다(최선): 먼저 같은 파일 이름끼리, 남은 것은 수가 같으면 고른 순서·경로 순서대로,
    /// 다르면 남은 쿼리의 팀 경로를 빈 글로 둔다(올림 표시는 <c>team:</c> 줄 없이 남고, 반영 확인은 빈 팀 경로를 건너뛴다).
    /// </summary>
    private static IEnumerable<(string RelativePath, string TeamPath)> MapAdapted(IReadOnlyList<WikiQueryItem> items, IReadOnlyList<TeamChange> changes, string contrib)
    {
        var added = changes.Where(c => c.Status == "A" && Inside(c.Path, contrib)).Select(c => Clean(c.Path)).OrderBy(p => p, StringComparer.Ordinal).ToList();
        var left = new List<WikiQueryItem>();
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var name = Path.GetFileName(item.RelativePath);
            var same = added.FirstOrDefault(p => string.Equals(p[(p.LastIndexOf('/') + 1)..], name, StringComparison.Ordinal));
            if (same is null)
            {
                left.Add(item);
                continue;
            }

            added.Remove(same);
            found[item.RelativePath] = same;
        }

        for (var i = 0; i < left.Count; i++)
        {
            found[left[i].RelativePath] = left.Count == added.Count ? added[i] : "";
        }

        return items.Where(i => found.ContainsKey(i.RelativePath)).Select(i => (i.RelativePath, found[i.RelativePath]));
    }

    /// <summary>push 직전 담긴 변경이 미리 본 변경과 같은가(상태·경로 집합).</summary>
    private static bool SameChanges(IReadOnlyList<TeamChange> now, IReadOnlyList<TeamChange> previewed)
    {
        static string Key(TeamChange c) => c.Status + "\t" + Clean(c.Path);
        var a = now.Select(Key).ToHashSet(StringComparer.Ordinal);
        var b = previewed.Select(Key).ToHashSet(StringComparer.Ordinal);
        return a.SetEquals(b);
    }

    // ---------- 머지 요청 ----------

    private static string Title(IReadOnlyList<string> questions) =>
        questions.Count switch
        {
            0 => "",
            1 => questions[0],
            _ => WikiText.F(TeamText.TitleMore, questions[0], questions.Count - 1),
        };

    private static string Description(TeamWikiConfig config, IReadOnlyList<string> questions)
    {
        var afterMerge = config.AfterMerge
            ?? (config.Kind == "graphify" ? WikiText.L(TeamText.AfterMergeGraphify) : WikiText.L(TeamText.AfterMergeKarpathy));
        var sb = new StringBuilder();
        foreach (var q in questions)
        {
            sb.Append("- ").Append(q).Append('\n');
        }

        sb.Append('\n').Append(afterMerge).Append('\n').Append(WikiText.L(TeamText.FromOranda));
        return sb.ToString();
    }

    // ---------- 작은 도움 ----------

    private static TeamCheck Error(string message) => new("error", message, null);

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? LastLine(string? text)
    {
        var lines = (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? null : lines[^1];
    }

    private static string OneLine(string text) => string.Join(' ', (text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
}
