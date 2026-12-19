using System.IO;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>팀에 올리기의 방법 판별과 AI 맞춤: 위키 사용 확인을 받고 AI 가 팀 쿼리 문서 형식에 맞춘다.</summary>
public sealed partial class TeamShareService
{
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
}
