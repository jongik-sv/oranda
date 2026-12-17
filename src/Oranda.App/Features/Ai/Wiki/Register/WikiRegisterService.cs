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
    public const string NoAi = "AI 설정이 없어 개인 위키 정리를 건너뛰었습니다. 쿼리 파일은 저장되었습니다.";
    public const string NoRepository = "이 SQL 위키 폴더에 git 이 없어 AI 정리를 건너뜁니다";
    public const string WaitingForIngest = "앞선 위키 정리가 끝나면 저장합니다";
    public const string RestoreFailed = "정리가 쿼리 파일을 바꾸었는데 되돌리지 못해 정리를 취소했습니다: {0}";
    public const string ValuesLeft = "값이 남은 쿼리 {0}개는 AI 정리에서 뺐습니다";
    public const string ConsentRefused = "위키 사용 확인을 받지 못해 AI 채우기·정리를 건너뜁니다";
    public const string Cancelled = "취소했습니다";
    public const string TimedOut = "시간 제한({0}초)을 넘겼습니다";
    public const string NoFinal = "AI 가 끝났다는 답을 주지 않았습니다";
    public const string CommitFailedAfterIngest = "넣기는 끝났으나 기록하지 못했습니다: {0}";
    public const string ResetAlsoFailed = "{0} (되돌리기도 실패: {1})";
    public const string PreCommitFailed = "git 기록을 남기지 못해 정리를 건너뜁니다: {0}";
    public const string NoAiRegenerate = "다시 생성하려면 설정 > AI 에서 Claude Code 를 고르세요";
    public const string NoSql = "등록할 SQL 이 없습니다";
    public const string Ingesting = "개인 위키 정리 중…";
    public const string IngestDone = "개인 위키 정리 끝";
    public const string IngestFailed = "개인 위키 정리 실패: {0}";
    public const string SaveFailed = "위키에 등록하지 못했습니다: {0}";
    public const string FillRunning = "AI 가 위키를 읽고 칸을 채우는 중…";
    public const string FillDone = "AI 가 위키를 읽고 채웠습니다. 확인하고 고칠 것만 고치세요.";
    public const string FillFailed = "AI 가 채우지 못했습니다";
    public const string BadBindName = "바인드 이름은 영문자나 _ 로 시작하고 영문자·숫자·_·$·# 만 쓸 수 있습니다";
    public const string BadQueryPath = "위키 쿼리 파일을 찾을 수 없습니다: {0}";
    public const string QueryUnreadable = "쿼리 파일의 형식이 틀려 처리하지 못했습니다: {0}";
    public const string SameArea = "같은 업무입니다";
    public const string MoveTargetMissing = "옮길 업무의 SQL 위키를 찾을 수 없습니다";
    public const string FileFailed = "파일을 처리하지 못했습니다: {0}";

    /// <summary>파일은 바꿨는데 SQL 위키 폴더에 git 이 없거나 git 을 찾지 못해 기록을 건너뛰었다(실패가 아니라 안내).</summary>
    public const string RecordSkipped = "바꿨습니다. git 이 없어 기록은 남기지 않았습니다";

    /// <summary>파일은 바꿨는데 git 기록이 실패했다({0} = git 이 준 까닭).</summary>
    public const string RecordFailed = "바꿨으나 git 기록을 남기지 못했습니다: {0}";
    public const string AccessOffSkip = "AI 허용이 꺼진 접속이라 개인 위키 정리를 건너뜁니다";

    /// <summary>AI 허용이 「끔」 인 접속의 쿼리는 등록하지 않는다(한 건 등록·자동 등록).</summary>
    public const string AccessOffBlocked = "AI 허용이 꺼진 접속의 쿼리는 위키에 등록할 수 없습니다";

    /// <summary>「업무 추가…」 뒤에 이어서 뜨는 창이 없을 때의 알림.</summary>
    public const string AreaAdded = "「{0}」 업무를 더했습니다";
    public const string AreaAddedNext = "쿼리는 「SQL 파일로 자동 등록…」 으로 넣을 수 있습니다";
    public const string ValuesSummary = "리터럴 {0}개 · 체크한 것을 바인드로 바꿉니다";
    public const string EditedRunSuggestion = "고친 쿼리를 위키에 등록하려면 「위키에 등록…」을 누르세요";
}

/// <summary>등록을 이어 갈 수 없을 때(홈 폴더가 없는 등). 메시지는 사용자에게 그대로 보인다.</summary>
public sealed class WikiRegisterException(string message) : Exception(message);

/// <summary>
/// 개인 위키 파일 작업(검토 완료·지우기·옮기기·올림/반영 표시) 한 번의 결과. 파일을 바꾸는 것이 일이고 git 기록은 덤이다:
/// 기록만 못 했으면(git 없음·기록 실패) 실패가 아니라 <see cref="Note"/> 를 단 성공이다.
/// </summary>
/// <param name="Ok">파일을 바꿨다(바꿀 것이 없었던 것도 성공).</param>
/// <param name="Message">실패 까닭(성공이면 빈 글).</param>
/// <param name="Note">기록을 남기지 못한 안내(정보로 보인다). 기록했으면 null.</param>
public sealed record WikiFileOutcome(bool Ok, string Message, string? Note = null);

/// <summary>쿼리를 다른 업무로 옮긴 결과.</summary>
/// <param name="Ok">옮겼다(기록을 못 했어도, 그때는 <paramref name="Note"/>).</param>
/// <param name="Message">실패 까닭(성공이면 빈 글).</param>
/// <param name="NewRelativePath">대상 업무 SQL 위키 기준 새 상대 경로. 옮기지 못했으면 null.</param>
/// <param name="Note">기록을 남기지 못한 안내(정보). 기록했으면 null.</param>
public sealed record WikiMoveResult(bool Ok, string Message, string? NewRelativePath, string? Note = null);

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
public sealed record WikiIngestOutcome(WikiIngestState State, string Message)
{
    /// <summary>값이 남아 AI 에 보내지 않은 쿼리 수.</summary>
    public int Left { get; init; }

    /// <summary><see cref="Left"/> 안내를 글 앞에 붙인 사본(한 번에 알리는 화면용).</summary>
    public WikiIngestOutcome WithLeftText()
    {
        if (Left == 0)
        {
            return this;
        }

        var left = WikiText.F(RegisterText.ValuesLeft, Left);
        return this with { Message = Message.Length == 0 ? left : left + " · " + Message };
    }
}

/// <summary>다시 생성의 진행.</summary>
/// <param name="Current">지금 처리하는 쿼리의 차례(1부터).</param>
/// <param name="Total">모두 몇 건인가.</param>
/// <param name="Ingesting">묶음을 정리하는 중.</param>
public sealed record WikiRegenerateStep(int Current, int Total, bool Ingesting);

/// <summary>다시 생성의 결과.</summary>
/// <param name="Done">새로 쓴 쿼리 수.</param>
/// <param name="Failed">실패해 그대로 둔 쿼리 수.</param>
/// <param name="Note">하지 않은 까닭이나 마지막 실패의 까닭. 없으면 null.</param>
public sealed record WikiRegenerateOutcome(int Done, int Failed, string? Note)
{
    /// <summary>값이 남아 정리에 보내지 않은 쿼리 수.</summary>
    public int Left { get; init; }

    /// <summary>다 하지 못하고 멈췄다(취소·잇단 실패).</summary>
    public bool Stopped { get; init; }
}

/// <summary>
/// 업무별 개인 SQL 위키에 쿼리를 등록한다. 순서는 파일 쓰기 → 등록 기록 → (뒤에서) 넣기 → 쿼리 파일 되돌리기 → 성공 기록 / 실패 되돌리기.
/// 등록을 먼저 기록하므로 되돌리기가 사용자가 손으로 고친 글을 지우지 않는다. 같은 업무 폴더의 넣기는 한 번에 하나만 돈다.
/// SQL 위키 폴더 바로 안에 <c>.git</c> 이 없으면 파일만 쓰고 기록·넣기를 하지 않는다(위 폴더의 다른 저장소를 건드리지 않게, 연결한 폴더에 git 을 저절로 만들지 않는다).
/// </summary>
[OrandaService(typeof(WikiRegisterService))]
public sealed class WikiRegisterService(SettingsService settings, ILocalGit git, IWikiAgentRunner runner)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

    /// <summary>조립 시험용: 컨테이너가 넣은 git·실행기.</summary>
    internal (ILocalGit Git, IWikiAgentRunner Runner) Wiring => (git, runner);

    /// <summary>쿼리 파일을 <c>queries/&lt;모듈&gt;/</c> 에 쓰고 기록한다. 기록 실패는 예외가 아니라 결과에 담는다.</summary>
    public Task<RegisterSaved> SaveAsync(SqlWikiArea area, QueryDocument doc, CancellationToken ct) => SaveAsync(area, doc, null, ct);

    /// <summary>
    /// 쿼리 파일을 <c>queries/&lt;모듈&gt;/</c> 에 쓰고 기록한다. 기록 실패는 예외가 아니라 결과에 담는다.
    /// 모듈 이름이 폴더 이름으로 쓸 수 없으면(<see cref="SqlWikiLayout.IsModuleName"/>) <see cref="SqlWikiLayout.DefaultModule"/> 에 쓴다.
    /// 같은 업무의 넣기가 돌고 있어 기다려야 하면 기다리기 전에 <paramref name="waiting"/> 에 「앞선 위키 정리가 끝나면 저장합니다」 를 알린다.
    /// 폴더에 <c>.git</c> 이 없으면 파일만 쓰고 기록하지 않는다(<see cref="RegisterSaved.Commit"/> 실패).
    /// <paramref name="pending"/> 이면 정리할 목록(<see cref="PendingIngest"/>)에 같은 기록으로 올린다: 정리하기 전에 멈춰도 다음에 이어 간다(git 이 없으면 정리할 수 없으니 올리지 않는다).
    /// <paramref name="origin"/> 은 원본 파일에서 온 쿼리의 원본(<see cref="QueryOrigins"/>). 없으면 같은 이름이던 옛 파일의 기록을 지운다.
    /// </summary>
    public async Task<RegisterSaved> SaveAsync(SqlWikiArea area, QueryDocument doc, Action<string>? waiting, CancellationToken ct, bool pending = false, QueryOrigin? origin = null)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(doc);
        if (SqlWikiLayout.Probe(area.Home) != SqlWikiHomeState.Ready)
            throw new WikiRegisterException(WikiText.F(RegisterText.HomeMissing, area.Home));

        var module = doc.Module?.Trim() is { } named && SqlWikiLayout.IsModuleName(named) ? named : SqlWikiLayout.DefaultModule;
        doc = doc with { Module = module };
        var gate = await EnterAsync(area, waiting, ct).ConfigureAwait(false);
        try
        {
            var folder = Path.Combine(area.SqlFolder, SqlWikiLayout.QueriesFolder, module);
            Directory.CreateDirectory(folder);
            var fileName = QuerySlug.UniqueFileName(folder, QuerySlug.Make(doc.Question));
            var relative = SqlWikiLayout.QueryRelativePath(module, fileName);
            var repository = await git.IsRepositoryAsync(area.SqlFolder).ConfigureAwait(false);
            if (pending && repository)
            {
                PendingIngest.Add(area.SqlFolder, relative); // 쿼리 파일보다 먼저: 사이에 앱이 죽어도 정리에서 빠지지 않는다
            }

            RecordOrigin(area, relative, origin);
            await File.WriteAllTextAsync(Path.Combine(folder, fileName), QueryDocumentFormat.Write(doc), new UTF8Encoding(false), ct).ConfigureAwait(false);
            if (!repository)
            {
                return new RegisterSaved(relative, new GitOutcome(false, WikiText.L(RegisterText.NoRepository)));
            }

            return new RegisterSaved(relative, await git.CommitAllAsync(area.SqlFolder, "register: " + Head(doc.Question, 50), doc.Author, ct).ConfigureAwait(false));
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// 등록된 쿼리 파일을 제자리에서 고쳐 쓰고 기록한다(원본이 바뀐 쿼리·다시 생성). 파일 이름과 모듈 폴더는 그대로다: 위키 페이지의 링크가 끊기지 않게.
    /// 차례를 기다린 뒤 지금 파일을 다시 읽어 <paramref name="change"/> 에 준다(그 사이 검토 완료한 것 등을 잃지 않게). 파일이 없거나 읽을 수 없으면 <see cref="WikiRegisterException"/>.
    /// </summary>
    /// <param name="change">지금 내용 → 새 내용. 모듈은 바꾸지 않는다.</param>
    /// <param name="verb">기록 머리(<c>update</c>·<c>regenerate</c>).</param>
    /// <param name="pending">새 내용을 정리할 목록에 올리는가.</param>
    /// <param name="origin">새 원본. null 이면 적힌 원본을 그대로 둔다.</param>
    public async Task<RegisterSaved> UpdateAsync(
        SqlWikiArea area, string relativePath, Func<QueryDocument, QueryDocument> change, string verb, string author, Func<QueryDocument, bool> pending, QueryOrigin? origin,
        Action<string>? waiting, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(pending);
        var gate = await EnterAsync(area, waiting, ct).ConfigureAwait(false);
        try
        {
            if (!TryRead(area, relativePath, out var full, out var current, out var fail))
            {
                throw new WikiRegisterException(fail!.Message);
            }

            var doc = change(current!) with { Module = current!.Module };
            var repository = await git.IsRepositoryAsync(area.SqlFolder).ConfigureAwait(false);
            if (repository && pending(doc))
            {
                PendingIngest.Add(area.SqlFolder, relativePath);
            }

            if (origin is not null)
            {
                RecordOrigin(area, relativePath, origin);
            }

            if (!TryWrite(full!, doc, out fail))
            {
                throw new WikiRegisterException(fail!.Message);
            }

            return new RegisterSaved(relativePath, repository
                ? await git.CommitAllAsync(area.SqlFolder, verb + ": " + Head(doc.Question, 50), author, ct).ConfigureAwait(false)
                : new GitOutcome(false, WikiText.L(RegisterText.NoRepository)));
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>이미 등록된 쿼리의 원본과 원본 폴더를 적고 기록한다(쿼리 파일은 고치지 않는다). 바뀐 것이 없으면 기록하지 않는다.</summary>
    public Task<WikiFileOutcome> RecordOriginsAsync(
        SqlWikiArea area, IReadOnlyDictionary<string, QueryOrigin> origins, IReadOnlyCollection<string> folders, string author, CancellationToken ct) =>
        InGateAsync(area, async () =>
        {
            try
            {
                var changes = origins.Where(o => IsQueryPath(area, o.Key)).ToDictionary(o => o.Key, o => (QueryOrigin?)o.Value, StringComparer.Ordinal);
                return QueryOrigins.Update(area.SqlFolder, changes, folders)
                    ? await CommitAsync(area, "origin: " + changes.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " queries", author).ConfigureAwait(false)
                    : new WikiFileOutcome(true, "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new WikiFileOutcome(false, WikiText.F(RegisterText.FileFailed, ex.Message));
            }
        }, ct);

    /// <summary>업무의 차례를 얻는다. 같은 업무의 정리가 돌고 있어 기다려야 하면 먼저 알린다.</summary>
    private async Task<SemaphoreSlim> EnterAsync(SqlWikiArea area, Action<string>? waiting, CancellationToken ct)
    {
        var gate = GateOf(area);
        if (!gate.Wait(0, CancellationToken.None))
        {
            waiting?.Invoke(WikiText.L(RegisterText.WaitingForIngest));
            await gate.WaitAsync(ct).ConfigureAwait(false);
        }

        return gate;
    }

    /// <summary>쿼리의 원본을 적거나 지운다. 적지 못해도 등록은 이어 간다: 같은 SQL 로 다시 채워진다.</summary>
    private static void RecordOrigin(SqlWikiArea area, string relativePath, QueryOrigin? origin)
    {
        try
        {
            QueryOrigins.Update(area.SqlFolder, new Dictionary<string, QueryOrigin?> { [relativePath] = origin });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("쿼리의 원본을 적지 못했습니다: {0}", ex.GetType().Name);
        }
    }

    /// <summary>DB 에서 읽은 테이블 레이아웃(<see cref="TableLayoutPages"/>)을 쓰고 기록한다. 같은 업무의 정리가 돌고 있으면 끝나기를 기다린다.</summary>
    public async Task<TableLayoutWrite> SaveLayoutsAsync(SqlWikiArea area, IReadOnlyList<Oranda.Core.Metadata.TableInfo> tables, string db, string author, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(tables);
        var gate = GateOf(area);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await Task.Run(() => TableLayoutPages.Write(area.SqlFolder, tables, db), CancellationToken.None).ConfigureAwait(false);
            if (result.Written > 0)
            {
                await CommitAsync(area, $"schema: {result.Written} tables", author).ConfigureAwait(false);
            }

            return result;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>업무 SQL 위키 폴더 바로 안에 <c>.git</c> 이 있다(기록·넣기를 할 수 있다).</summary>
    public Task<bool> HasRepositoryAsync(SqlWikiArea area)
    {
        ArgumentNullException.ThrowIfNull(area);
        return git.IsRepositoryAsync(area.SqlFolder);
    }

    /// <summary>검토 대기(pending-review) 쿼리를 내 쿼리로 바꾼다. 이미 검토 대기가 아니면 그대로 둔다. 기록 <c>review: &lt;질문 앞 50자&gt;</c>.</summary>
    public Task<WikiFileOutcome> MarkReviewedAsync(SqlWikiArea area, string relativePath, string author, CancellationToken ct) =>
        InGateAsync(area, async () =>
        {
            if (!TryRead(area, relativePath, out var full, out var doc, out var fail)) return fail!;
            if (doc!.Status != QueryStatus.PendingReview) return new WikiFileOutcome(true, "");
            if (!TryWrite(full!, doc with { Status = QueryStatus.Personal }, out fail)) return fail!;
            return await CommitAsync(area, "review: " + Head(doc.Question, 50), author).ConfigureAwait(false);
        }, ct);

    /// <summary>쿼리 파일을 지운다(형식이 틀린 파일도). 기록 <c>delete: &lt;…&gt;</c>.</summary>
    public Task<WikiFileOutcome> DeleteAsync(SqlWikiArea area, string relativePath, string author, CancellationToken ct) =>
        InGateAsync(area, async () =>
        {
            if (!TryResolve(area, relativePath, out var full)) return new WikiFileOutcome(false, WikiText.F(RegisterText.BadQueryPath, relativePath));
            var head = TryParse(full, out var doc) ? Head(doc!.Question, 50) : Path.GetFileNameWithoutExtension(full);
            try { File.Delete(full); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new WikiFileOutcome(false, WikiText.F(RegisterText.FileFailed, ex.Message)); }
            RecordOrigin(area, relativePath, null);
            return await CommitAsync(area, "delete: " + head, author).ConfigureAwait(false);
        }, ct);

    /// <summary>
    /// 쿼리를 다른 업무로 옮긴다. 두 업무의 잠금을 SQL 위키 폴더 경로(ordinal) 순으로 잡는다. 대상 쓰기가 실패하면 원래 파일은 그대로다.
    /// 올림·합침 상태는 내 쿼리로 돌리고 팀 경로를 지운다.
    /// </summary>
    public async Task<WikiMoveResult> MoveAsync(SqlWikiArea from, SqlWikiArea to, string relativePath, string author, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (from.Id == to.Id || WikiNames.SameFolder(from.SqlFolder, to.SqlFolder)) return new WikiMoveResult(false, WikiText.L(RegisterText.SameArea), null);
        var (first, second) = string.CompareOrdinal(from.SqlFolder, to.SqlFolder) < 0 ? (from, to) : (to, from);
        var g1 = GateOf(first);
        var g2 = GateOf(second);
        await g1.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await g2.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await MoveLockedAsync(from, to, relativePath, author, ct).ConfigureAwait(false);
            }
            finally
            {
                g2.Release();
            }
        }
        finally
        {
            g1.Release();
        }
    }

    private async Task<WikiMoveResult> MoveLockedAsync(SqlWikiArea from, SqlWikiArea to, string relativePath, string author, CancellationToken ct)
    {
        if (SqlWikiLayout.Probe(to.Home) != SqlWikiHomeState.Ready)
            return new WikiMoveResult(false, WikiText.L(RegisterText.MoveTargetMissing), null);
        if (!TryResolve(from, relativePath, out var full))
            return new WikiMoveResult(false, WikiText.F(RegisterText.BadQueryPath, relativePath), null);
        string text;
        try { text = File.ReadAllText(full); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new WikiMoveResult(false, WikiText.F(RegisterText.FileFailed, ex.Message), null); }
        var doc = QueryDocumentFormat.Read(text);
        if (doc is null) return new WikiMoveResult(false, WikiText.F(RegisterText.QueryUnreadable, relativePath), null);

        var module = relativePath.Split('/') is { Length: >= 3 } parts && SqlWikiLayout.IsModuleName(parts[1]) ? parts[1] : SqlWikiLayout.DefaultModule;
        var content = doc.Status is QueryStatus.Shared or QueryStatus.Merged
            ? QueryDocumentFormat.Write(doc with { Status = QueryStatus.Personal, TeamPath = null })
            : text;
        string newFull;
        string fileName;
        try
        {
            var folder = Path.Combine(to.SqlFolder, SqlWikiLayout.QueriesFolder, module);
            Directory.CreateDirectory(folder);
            fileName = QuerySlug.UniqueFileName(folder, QuerySlug.Make(doc.Question));
            newFull = Path.Combine(folder, fileName);
            File.WriteAllText(newFull, content, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new WikiMoveResult(false, WikiText.F(RegisterText.FileFailed, ex.Message), null);
        }

        try { File.Delete(full); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(newFull); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { /* 되돌리지 못해도 원래 파일은 그대로다 */ }
            return new WikiMoveResult(false, WikiText.F(RegisterText.FileFailed, ex.Message), null);
        }

        RecordOrigin(to, SqlWikiLayout.QueryRelativePath(module, fileName), QueryOrigins.Read(from.SqlFolder).Queries.GetValueOrDefault(relativePath));
        RecordOrigin(from, relativePath, null);
        var head = Head(doc.Question, 50);
        // 파일은 옮겼다: 두 기록 중 하나를 못 남겨도 옮긴 것이다(안내만).
        var toCommit = await CommitAsync(to, $"move: {head} from {from.Name}", author).ConfigureAwait(false);
        var fromCommit = await CommitAsync(from, $"move: {head} to {to.Name}", author).ConfigureAwait(false);
        return new WikiMoveResult(true, "", SqlWikiLayout.QueryRelativePath(module, fileName), toCommit.Note ?? fromCommit.Note);
    }

    /// <summary>팀에 올린 쿼리를 「올림」(shared) 과 팀 경로로 표시한다. 팀 경로가 비면(맞춘 파일을 알 수 없음) <c>team:</c> 줄을 쓰지 않는다. 기록 <c>share: N queries</c>.</summary>
    public Task<WikiFileOutcome> MarkSharedAsync(SqlWikiArea area, IReadOnlyList<(string RelativePath, string TeamPath)> items, string author, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        return MarkAsync(area, items.Select(i => i.RelativePath).ToList(), (doc, i) => doc with { Status = QueryStatus.Shared, TeamPath = string.IsNullOrWhiteSpace(items[i].TeamPath) ? null : items[i].TeamPath }, $"share: {items.Count} queries", author, ct);
    }

    /// <summary>팀 저장소에 합쳐진 쿼리를 「합침」(merged) 으로 표시한다. 기록 <c>merged: N queries</c>.</summary>
    public Task<WikiFileOutcome> MarkMergedAsync(SqlWikiArea area, IReadOnlyList<string> relativePaths, string author, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(relativePaths);
        return MarkAsync(area, relativePaths, (doc, _) => doc with { Status = QueryStatus.Merged }, $"merged: {relativePaths.Count} queries", author, ct);
    }

    private Task<WikiFileOutcome> MarkAsync(SqlWikiArea area, IReadOnlyList<string> paths, Func<QueryDocument, int, QueryDocument> change, string message, string author, CancellationToken ct) =>
        InGateAsync(area, async () =>
        {
            var staged = new List<(string Full, QueryDocument Doc)>();
            for (var i = 0; i < paths.Count; i++)
            {
                if (!TryRead(area, paths[i], out var full, out var doc, out var fail)) return fail!;
                staged.Add((full!, change(doc!, i)));
            }

            var originals = new List<string>();
            foreach (var (full, _) in staged)
            {
                try { originals.Add(File.ReadAllText(full)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new WikiFileOutcome(false, WikiText.F(RegisterText.FileFailed, ex.Message)); }
            }

            for (var k = 0; k < staged.Count; k++)
            {
                if (TryWrite(staged[k].Full, staged[k].Doc, out var fail)) continue;
                for (var j = 0; j < k; j++) // 앞서 쓴 파일을 원래대로 되돌린다
                {
                    try { File.WriteAllText(staged[j].Full, originals[j], new UTF8Encoding(false)); }
                    catch (Exception undo) when (undo is IOException or UnauthorizedAccessException) { /* 되돌리지 못한 파일은 다음 기록에 들어간다 */ }
                }

                return fail!;
            }

            return await CommitAsync(area, message, author).ConfigureAwait(false);
        }, ct);

    private async Task<WikiFileOutcome> InGateAsync(SqlWikiArea area, Func<Task<WikiFileOutcome>> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(area);
        var gate = GateOf(area);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// 파일을 바꾼 뒤의 기록. 파일은 이미 바뀌었으므로 늘 성공이고, 기록을 남기지 못했으면 안내(<see cref="WikiFileOutcome.Note"/>)를 단다:
    /// 폴더에 git 이 없거나 git 을 찾지 못하면 <see cref="RegisterText.RecordSkipped"/>, 기록이 실패하면 <see cref="RegisterText.RecordFailed"/>.
    /// 취소를 받지 않는다(바꾸고도 실패로 알리지 않게).
    /// </summary>
    private async Task<WikiFileOutcome> CommitAsync(SqlWikiArea area, string message, string author)
    {
        if (!await git.IsRepositoryAsync(area.SqlFolder).ConfigureAwait(false))
        {
            return new WikiFileOutcome(true, "", WikiText.L(RegisterText.RecordSkipped));
        }

        var commit = await git.CommitAllAsync(area.SqlFolder, message, author, CancellationToken.None).ConfigureAwait(false);
        return commit.Ok ? new WikiFileOutcome(true, "")
            : commit.Message == GitMessages.MissingGit ? new WikiFileOutcome(true, "", WikiText.L(RegisterText.RecordSkipped))
            : new WikiFileOutcome(true, "", WikiText.F(RegisterText.RecordFailed, WikiText.L(commit.Message)));
    }

    /// <summary><c>queries/…</c> 상대 경로를 SQL 위키 폴더 안의 실제 파일 경로로 푼다. 틀린 모양·밖을 가리키는 경로·없는 파일은 false.</summary>
    private static bool TryResolve(SqlWikiArea area, string relativePath, out string full)
    {
        full = "";
        if (string.IsNullOrEmpty(relativePath) || !relativePath.StartsWith(SqlWikiLayout.QueriesFolder + "/", StringComparison.Ordinal)
            || relativePath.Split('/').Contains("..") || relativePath.Contains('\\') || Path.IsPathRooted(relativePath))
            return false;
        var root = Path.GetFullPath(Path.Combine(area.SqlFolder, SqlWikiLayout.QueriesFolder)) + Path.DirectorySeparatorChar;
        string candidate;
        try { candidate = Path.GetFullPath(Path.Combine(area.SqlFolder, relativePath)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return false; }
        if (!candidate.StartsWith(root, StringComparison.Ordinal) || !File.Exists(candidate)) return false;
        full = candidate;
        return true;
    }

    /// <summary>그 업무의 <c>queries/</c> 아래 실제 있는 쿼리 파일 경로다.</summary>
    internal static bool IsQueryPath(SqlWikiArea area, string relativePath) => TryResolve(area, relativePath, out _);

    private static bool TryParse(string full, out QueryDocument? doc)
    {
        try { doc = QueryDocumentFormat.Read(File.ReadAllText(full)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { doc = null; }
        return doc is not null;
    }

    private static bool TryRead(SqlWikiArea area, string relativePath, out string? full, out QueryDocument? doc, out WikiFileOutcome? fail)
    {
        doc = null;
        fail = null;
        if (!TryResolve(area, relativePath, out var resolved))
        {
            full = null;
            fail = new WikiFileOutcome(false, WikiText.F(RegisterText.BadQueryPath, relativePath));
            return false;
        }

        full = resolved;
        if (TryParse(resolved, out doc)) return true;
        fail = new WikiFileOutcome(false, WikiText.F(RegisterText.QueryUnreadable, relativePath));
        return false;
    }

    private static bool TryWrite(string full, QueryDocument doc, out WikiFileOutcome? fail)
    {
        fail = null;
        try { File.WriteAllText(full, QueryDocumentFormat.Write(doc), new UTF8Encoding(false)); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            fail = new WikiFileOutcome(false, WikiText.F(RegisterText.FileFailed, ex.Message));
            return false;
        }
    }

    private SemaphoreSlim GateOf(SqlWikiArea area) => _gates.GetOrAdd(area.SqlFolder, _ => new SemaphoreSlim(1, 1));

    /// <summary>
    /// 등록한 파일들을 AI 로 위키에 넣는다. 성공하면 <c>queries/</c> 를 마지막 기록대로 되돌린 뒤(넣기는 쿼리 파일을 고치지 않는다) 기록,
    /// 실패·시간 초과·취소면 마지막 기록으로 되돌린다. AI 설정이 없거나 폴더에 <c>.git</c> 이 없으면 아무것도 하지 않고 <see cref="WikiIngestState.Skipped"/>.
    /// <paramref name="pendingOnly"/> 이면 차례가 온 뒤 정리할 목록(<see cref="PendingIngest"/>)에 아직 있는 것만 넣는다(기다리는 사이 다른 창의 실행이 넣었으면 다시 넣지 않는다).
    /// </summary>
    public async Task<WikiIngestOutcome> IngestAsync(SqlWikiArea area, IReadOnlyList<string> relativePaths, IProgress<WikiIngestOutcome>? progress, CancellationToken ct, bool pendingOnly = false)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(relativePaths);

        if (WikiAttachFlow.BlockedReason(settings.Current.Ai, "") is not null)
        {
            var skipped = new WikiIngestOutcome(WikiIngestState.Skipped, WikiText.L(RegisterText.NoAi));
            progress?.Report(skipped);
            return skipped;
        }

        if (!await git.IsRepositoryAsync(area.SqlFolder).ConfigureAwait(false))
        {
            return Report(progress, WikiIngestState.Skipped, WikiText.L(RegisterText.NoRepository)); // 위 폴더의 다른 저장소를 기록·되돌리지 않는다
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
            if (pendingOnly && PendingIngest.TryRead(area.SqlFolder) is { } waiting) // 목록을 읽지 못하면 받은 대로 넣는다
            {
                relativePaths = [.. relativePaths.Where(p => waiting.Contains(p, StringComparer.Ordinal))];
                if (relativePaths.Count == 0)
                {
                    return Report(progress, WikiIngestState.Skipped, "");
                }
            }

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
            return Report(progress, WikiIngestState.Skipped, WikiText.F(RegisterText.PreCommitFailed, WikiText.L(before.Message)));

        var layouts = Path.Combine(area.SqlFolder, TableLayoutPages.Folder);
        var hasLayouts = Directory.Exists(layouts) && Directory.EnumerateFiles(layouts).Any();
        var seconds = ReadTimeoutSeconds(area);
        var timeout = TimeSpan.FromSeconds(seconds);
        var request = new WikiRunRequest(area.SqlFolder, WikiMode.Skill, SqlWikiPrompts.Ingest(paths), null, timeout, Profile: WikiToolProfile.Ingest,
            Model: settings.Current.Ai.Wiki.RegisterModel);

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
            // 넣기는 쿼리 파일과 DB 레이아웃을 고치지 않는다(스킬 규칙). AI 가 고쳤거나 새로 만든 queries/·schema/ 아래 파일은 넣기 전 기록대로 되돌린 뒤 기록한다.
            var restore = await git.RestoreAsync(area.SqlFolder, SqlWikiLayout.QueriesFolder, CancellationToken.None).ConfigureAwait(false);
            if (restore.Ok && hasLayouts)
            {
                restore = await git.RestoreAsync(area.SqlFolder, TableLayoutPages.Folder, CancellationToken.None).ConfigureAwait(false);
            }

            if (!restore.Ok)
            {
                failure = WikiText.F(RegisterText.RestoreFailed, WikiText.L(restore.Message));
            }
            else
            {
                UpdatePending(() => PendingIngest.Remove(area.SqlFolder, paths)); // 정리 기록과 함께 목록에서 뺀다
                var commit = await git.CommitAllAsync(area.SqlFolder, $"ingest: {paths.Count} queries", author, CancellationToken.None).ConfigureAwait(false);
                return commit.Ok
                    ? Report(progress, WikiIngestState.Done, "")
                    : Report(progress, WikiIngestState.Failed, WikiText.F(RegisterText.CommitFailedAfterIngest, WikiText.L(commit.Message)));
            }
        }

        failure ??= WikiText.L(RegisterText.NoFinal);
        var reset = await git.ResetHardAsync(area.SqlFolder, CancellationToken.None).ConfigureAwait(false);
        UpdatePending(() => PendingIngest.MoveToEnd(area.SqlFolder, paths)); // 되돌린 뒤에: 다음에는 다른 쿼리부터
        var message = reset.Ok ? failure : WikiText.F(RegisterText.ResetAlsoFailed, failure, WikiText.L(reset.Message));
        return Report(progress, WikiIngestState.Failed, message);
    }

    /// <summary>정리할 목록을 고친다. 고치지 못해도(잠김 등) 정리 결과는 그대로다: 남은 줄은 다음 「시작」 에서 한 번 더 정리된다.</summary>
    private static void UpdatePending(Action change)
    {
        try
        {
            change();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("정리할 쿼리 목록을 고치지 못했습니다: {0}", ex.GetType().Name);
        }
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
