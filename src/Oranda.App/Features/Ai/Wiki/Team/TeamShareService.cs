using System.IO;
using System.Text;
using System.Text.Json;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Composition;
using Oranda.Core.Storage;
using Oranda.Core.Transfer.Copy.ExternalLoad;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>
/// 개인 위키 쿼리를 팀 위키 저장소에 올린다. 사용자 체크아웃의 작업 트리·현재 브랜치는 건드리지 않고, 앱 데이터 폴더의 전용 worktree
/// (<c>&lt;team-wiki&gt;/&lt;뿌리 경로 SHA-256 앞 8자&gt;/&lt;브랜치의 / → _&gt;</c>)에서 새 <c>contrib/…</c> 브랜치로만 한다.
/// 순서: fetch → 새 브랜치 worktree → 방법별 변환(등록 명령 / AI 맞춤 / 그대로 복사) → 바뀐 파일·diff·검사 → (사용자가 본 뒤) 기록·push → 올림 표시 → worktree 지움.
/// 바뀐 파일이 기여 폴더 밖에 있거나 오류 검사가 있으면 push 하지 않는다. 강제 push 는 하지 않는다.
/// </summary>
[OrandaService(typeof(TeamShareService))]
public sealed partial class TeamShareService(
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
