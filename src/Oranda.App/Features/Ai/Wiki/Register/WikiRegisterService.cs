using System.Collections.Concurrent;
using System.IO;
using System.Text;
using Oranda.App.Shell.Settings;
using Oranda.App.Features.Ai.Wiki;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Composition;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>등록·넣기 안내 글(한국어 원문 + literals-en.json 영어).</summary>
internal static class RegisterText
{
    public const string HomeMissing = "업무 홈을 찾을 수 없습니다: {0}";
    public const string NoAi = "AI 설정 뒤 넣기를 다시 하세요";
    public const string Cancelled = "취소했습니다";
    public const string TimedOut = "시간 제한({0}초)을 넘겼습니다";
    public const string NoFinal = "AI 가 끝났다는 답을 주지 않았습니다";
    public const string CommitFailedAfterIngest = "넣기는 끝났으나 기록하지 못했습니다: {0}";
    public const string ResetAlsoFailed = "{0} (되돌리기도 실패: {1})";
    public const string PreCommitFailed = "git 기록을 남기지 못해 정리를 건너뜁니다: {0}";
    public const string NoSql = "등록할 SQL 이 없습니다";
    public const string Ingesting = "개인 위키 정리 중…";
    public const string IngestDone = "개인 위키 정리 끝";
    public const string IngestFailed = "개인 위키 정리 실패: {0}";
    public const string SaveFailed = "위키에 등록하지 못했습니다: {0}";
    public const string FillRunning = "AI 가 위키를 읽고 칸을 채우는 중…";
    public const string FillDone = "AI 가 위키를 읽고 채웠습니다. 확인하고 고칠 것만 고치세요.";
    public const string FillFailed = "AI 가 채우지 못했습니다";
    public const string BadBindName = "바인드 이름은 영문자나 _ 로 시작하고 영문자·숫자·_·$·# 만 쓸 수 있습니다";
    public const string AccessOffSkip = "AI 허용이 꺼진 접속이라 개인 위키 정리를 건너뜁니다";
    public const string ValuesSummary = "리터럴 {0}개 · 체크한 것을 바인드로 바꿉니다";
}

/// <summary>등록을 이어 갈 수 없을 때(홈 폴더가 없는 등). 메시지는 사용자에게 그대로 보인다.</summary>
public sealed class WikiRegisterException(string message) : Exception(message);

/// <summary>쿼리 파일을 쓰고 기록한 결과.</summary>
/// <param name="RelativePath">SQL 위키 폴더 기준 상대 경로(<c>queries/&lt;모듈&gt;/&lt;파일&gt;</c>).</param>
/// <param name="Commit">기록(git commit) 결과. 실패해도 파일은 남아 있다.</param>
public sealed record RegisterSaved(string RelativePath, GitOutcome Commit);

/// <summary>넣기(ingest) 진행 상태.</summary>
public enum WikiIngestState
{
    /// <summary>AI 가 위키에 넣는 중.</summary>
    Running,

    /// <summary>넣고 기록까지 마쳤다.</summary>
    Done,

    /// <summary>실패·시간 초과·취소로 되돌렸다.</summary>
    Failed,

    /// <summary>AI 설정이 없어 하지 않았다.</summary>
    Skipped,
}

/// <summary>넣기 결과 한 건.</summary>
public sealed record WikiIngestOutcome(WikiIngestState State, string Message);

/// <summary>
/// 업무별 개인 SQL 위키에 쿼리를 등록한다. 순서는 파일 쓰기 → 등록 기록 → (뒤에서) 넣기 → 성공 기록 / 실패 되돌리기.
/// 등록을 먼저 기록하므로 되돌리기가 사용자가 손으로 고친 글을 지우지 않는다. 같은 업무 폴더의 넣기는 한 번에 하나만 돈다.
/// </summary>
[OrandaService(typeof(WikiRegisterService))]
public sealed class WikiRegisterService(SettingsService settings, ILocalGit git, IWikiAgentRunner runner)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

    /// <summary>쿼리 파일을 <c>queries/&lt;모듈&gt;/</c> 에 쓰고 기록한다. 기록 실패는 예외가 아니라 결과에 담는다.</summary>
    public async Task<RegisterSaved> SaveAsync(SqlWikiArea area, QueryDocument doc, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(doc);
        if (SqlWikiLayout.Probe(area.Home) != SqlWikiHomeState.Ready)
            throw new WikiRegisterException(WikiText.F(RegisterText.HomeMissing, area.Home));

        var module = string.IsNullOrWhiteSpace(doc.Module) ? SqlWikiLayout.DefaultModule : doc.Module;
        var gate = GateOf(area);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var folder = Path.Combine(area.SqlFolder, SqlWikiLayout.QueriesFolder, module);
            Directory.CreateDirectory(folder);
            var fileName = QuerySlug.UniqueFileName(folder, QuerySlug.Make(doc.Question));
            await File.WriteAllTextAsync(Path.Combine(folder, fileName), QueryDocumentFormat.Write(doc), new UTF8Encoding(false), ct).ConfigureAwait(false);

            var commit = await git.CommitAllAsync(area.SqlFolder, "register: " + Head(doc.Question, 50), doc.Author, ct).ConfigureAwait(false);
            return new RegisterSaved(SqlWikiLayout.QueryRelativePath(module, fileName), commit);
        }
        finally
        {
            gate.Release();
        }
    }

    private SemaphoreSlim GateOf(SqlWikiArea area) => _gates.GetOrAdd(area.SqlFolder, _ => new SemaphoreSlim(1, 1));

    /// <summary>등록한 파일들을 AI 로 위키에 넣는다. 성공하면 기록, 실패·시간 초과·취소면 마지막 기록으로 되돌린다.</summary>
    public async Task<WikiIngestOutcome> IngestAsync(SqlWikiArea area, IReadOnlyList<string> relativePaths, IProgress<WikiIngestOutcome>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(relativePaths);

        if (WikiAttachFlow.BlockedReason(settings.Current.Ai, "") is not null)
        {
            var skipped = new WikiIngestOutcome(WikiIngestState.Skipped, WikiText.L(RegisterText.NoAi));
            progress?.Report(skipped);
            return skipped;
        }

        var gate = GateOf(area);
        try
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Report(progress, WikiIngestState.Failed, WikiText.L(RegisterText.Cancelled));
        }

        try
        {
            progress?.Report(new WikiIngestOutcome(WikiIngestState.Running, ""));
            return await RunLockedAsync(area, relativePaths, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<WikiIngestOutcome> RunLockedAsync(SqlWikiArea area, IReadOnlyList<string> paths, IProgress<WikiIngestOutcome>? progress, CancellationToken ct)
    {
        // 되돌리기가 아직 기록되지 않은 등록 파일·손으로 고친 글을 지우지 않게, 넣기 전에 먼저 기록한다. 못 남기면 AI 를 돌리지 않는다.
        var author = await AuthorAsync().ConfigureAwait(false);
        var before = await git.CommitAllAsync(area.SqlFolder, "wiki: before ingest", author, CancellationToken.None).ConfigureAwait(false);
        if (!before.Ok)
            return Report(progress, WikiIngestState.Skipped, WikiText.F(RegisterText.PreCommitFailed, before.Message));

        var seconds = ReadTimeoutSeconds(area);
        var timeout = TimeSpan.FromSeconds(seconds);
        var request = new WikiRunRequest(area.SqlFolder, WikiMode.Skill, SqlWikiPrompts.Ingest(paths), null, timeout, Profile: WikiToolProfile.Ingest);

        string? failure = null;
        var finished = false;
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(timeout);
        try
        {
            await foreach (var e in runner.RunAsync(request, timer.Token).ConfigureAwait(false))
            {
                if (e is AiError err) { failure = err.Message; break; }
                if (e is AiFinal) { finished = true; break; }
            }
        }
        catch (OperationCanceledException)
        {
            failure = ct.IsCancellationRequested ? WikiText.L(RegisterText.Cancelled) : WikiText.F(RegisterText.TimedOut, seconds);
        }
        catch (Exception ex)
        {
            failure = ex.Message;
        }

        if (finished)
        {
            var commit = await git.CommitAllAsync(area.SqlFolder, $"ingest: {paths.Count} queries", author, CancellationToken.None).ConfigureAwait(false);
            return commit.Ok
                ? Report(progress, WikiIngestState.Done, "")
                : Report(progress, WikiIngestState.Failed, WikiText.F(RegisterText.CommitFailedAfterIngest, commit.Message));
        }

        failure ??= WikiText.L(RegisterText.NoFinal);
        var reset = await git.ResetHardAsync(area.SqlFolder, CancellationToken.None).ConfigureAwait(false);
        var message = reset.Ok ? failure : WikiText.F(RegisterText.ResetAlsoFailed, failure, reset.Message);
        return Report(progress, WikiIngestState.Failed, message);
    }

    private async Task<string> AuthorAsync() => await git.UserNameAsync(CancellationToken.None).ConfigureAwait(false) ?? "oranda";

    private int ReadTimeoutSeconds(SqlWikiArea area)
    {
        return SqlWikiConfigFile.Read(area) is { } config ? config.TimeoutSeconds : settings.Current.Ai.Wiki.TimeoutSeconds;
    }

    private static WikiIngestOutcome Report(IProgress<WikiIngestOutcome>? progress, WikiIngestState state, string message)
    {
        var outcome = new WikiIngestOutcome(state, message);
        progress?.Report(outcome);
        return outcome;
    }

    private static string Head(string text, int max)
    {
        var s = (text ?? "").Trim();
        var e = System.Globalization.StringInfo.GetTextElementEnumerator(s);
        var sb = new StringBuilder();
        for (var n = 0; n < max && e.MoveNext(); n++) sb.Append(e.GetTextElement());
        return sb.ToString();
    }
}
