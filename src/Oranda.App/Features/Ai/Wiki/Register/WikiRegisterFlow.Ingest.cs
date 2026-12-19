using System.IO;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Connection;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>「내 위키 쿼리」 의 다시 정리(넣기)·다시 생성과, 넣기에 보낼 파일 고르기.</summary>
public sealed partial class WikiRegisterFlow
{
    /// <summary>
    /// 개인 위키의 쿼리를 다시 정리한다(넣기). 자동 등록과 같은 관문을 거친다: 접속의 AI 허용 「끔」·AI 설정 없음·위키 사용 확인 거절이면 건너뛰고(<see cref="WikiIngestState.Skipped"/>),
    /// 값을 가리는 접속이면 값이 남은 파일은 뺀다. <paramref name="relativePaths"/> 가 비면 건너뛴다.
    /// 접속에 기대는 길이라 시험 전용이다: 「내 위키 쿼리」(라이브러리)는 반드시 엄격한 겹 <see cref="ReIngestAsync(SqlWikiArea, IReadOnlyList{string}, IProgress{WikiIngestOutcome}?, CancellationToken)"/> 을 쓴다.
    /// </summary>
    internal async Task<WikiIngestOutcome> ReIngestAsync(SqlWikiArea area, IReadOnlyList<string> relativePaths, Guid? connectionId, IProgress<WikiIngestOutcome>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(relativePaths);
        var valid = relativePaths.Where(p => WikiRegisterService.IsQueryPath(area, p)).Distinct(StringComparer.Ordinal).ToList();
        if (valid.Count == 0)
        {
            return Report(progress, new WikiIngestOutcome(WikiIngestState.Skipped, ""));
        }

        relativePaths = valid;

        var (profile, known) = await ProfileAsync(connectionId, ct).ConfigureAwait(true);
        var db = profile?.Dbms == Dbms.Tibero ? "tibero" : "oracle";
        var config = SqlWikiConfigFile.Read(area)
            ?? ConfigFor(area, db);
        var service = _service ?? throw new InvalidOperationException("WikiRegisterService 가 없습니다.");
        var work = new AutoWork(this, service, area, config, profile, known, pendingOnly: false); // 이미 정리한 쿼리도 다시 넣는다
        if (await work.BeginAsync(ct).ConfigureAwait(true) is not null)
        {
            return Report(progress, new WikiIngestOutcome(WikiIngestState.Skipped, WikiText.L(RegisterText.ConsentRefused)));
        }

        progress?.Report(new WikiIngestOutcome(WikiIngestState.Running, ""));
        return Report(progress, (await work.IngestAsync(relativePaths, ct).ConfigureAwait(true)).WithLeftText());
    }

    /// <summary>
    /// 「내 위키 쿼리」 의 다시 정리: 어느 접속에도 기대지 않는 엄격한 길. 저장된 쿼리는 어느 접속에서 왔는지 모르므로
    /// 접속의 AI 허용 「끔」 은 보지 않고, 값 가림은 늘 켠 것으로 친다(리터럴·값 든 주석·힌트가 남은 파일은 AI 에 보내지 않는다, <see cref="Ingestable"/>).
    /// 전역 AI 차단(AI 설정 없음)과 위키 사용 확인은 그대로 거친다. 올바르지 않은 경로는 빼고, 남은 것이 없으면 건너뛴다.
    /// 값 든 파일 거르기는 위키 사용 확인보다 먼저(백그라운드에서) 한다: 보낼 파일이 하나도 없으면 묻지 않고 건너뛴다.
    /// </summary>
    public async Task<WikiIngestOutcome> ReIngestAsync(SqlWikiArea area, IReadOnlyList<string> relativePaths, IProgress<WikiIngestOutcome>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(relativePaths);
        var service = _service ?? throw new InvalidOperationException("WikiRegisterService 가 없습니다.");
        var valid = relativePaths.Where(p => WikiRegisterService.IsQueryPath(area, p)).Distinct(StringComparer.Ordinal).ToList();
        if (valid.Count == 0)
        {
            return Report(progress, new WikiIngestOutcome(WikiIngestState.Skipped, ""));
        }

        if (!AiOn)
        {
            return Report(progress, await service.IngestAsync(area, valid, null, ct).ConfigureAwait(true)); // AI 설정이 없다는 안내
        }

        var (paths, left) = await Task.Run(() => Ingestable(area, valid, mask: true), ct).ConfigureAwait(true); // 파일 읽기는 화면 스레드 밖에서
        var leftText = left > 0 ? WikiText.F(RegisterText.ValuesLeft, left) : "";
        if (paths.Count == 0)
        {
            return Report(progress, new WikiIngestOutcome(WikiIngestState.Skipped, leftText)); // 보낼 것이 없으니 묻지 않는다
        }

        if (!await ConsentAsync(area, ct).ConfigureAwait(true))
        {
            return Report(progress, new WikiIngestOutcome(WikiIngestState.Skipped, WikiText.L(RegisterText.ConsentRefused)));
        }

        progress?.Report(new WikiIngestOutcome(WikiIngestState.Running, ""));
        var outcome = await service.IngestAsync(area, paths, null, ct).ConfigureAwait(true);
        return Report(progress, (outcome with { Left = left }).WithLeftText());
    }

    /// <summary>
    /// 「내 위키 쿼리」 의 다시 생성: 저장된 SQL 로 질문·설명·개념만 새로 쓰고(SQL·바인드·작성자·등록일·모듈은 그대로) 「검토 대기」 로 돌린 뒤 정리한다.
    /// 다시 정리와 같은 엄격한 길이다: 접속을 모르므로 값을 늘 가리고, 가릴 수 없으면 보내지 않는다. 위키 사용 확인을 먼저 받는다.
    /// <see cref="WikiAutoRegisterViewModel.ChunkSize"/>건씩 채우기·저장 → 정리 한 번. 올림·반영됨 쿼리는 건너뛴다(팀이 보는 글과 달라진다).
    /// 채우기가 잇달아 실패하면 멈춘다. 취소하면 저장한 것까지 정리하고 멈춘다.
    /// </summary>
    public async Task<WikiRegenerateOutcome> RegenerateAsync(SqlWikiArea area, IReadOnlyList<string> relativePaths, IProgress<WikiRegenerateStep>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(relativePaths);
        var service = _service ?? throw new InvalidOperationException("WikiRegisterService 가 없습니다.");
        if (!AiOn || _runner is null)
        {
            return new WikiRegenerateOutcome(0, 0, WikiText.L(RegisterText.NoAiRegenerate));
        }

        var queries = await Task.Run(
            () => SqlWikiCatalog.Queries(area.SqlFolder).Where(q => relativePaths.Contains(q.RelativePath, StringComparer.Ordinal) && CanRegenerate(q.Document)).ToList(), ct).ConfigureAwait(true);
        if (queries.Count == 0)
        {
            return new WikiRegenerateOutcome(0, 0, null);
        }

        var config = SqlWikiConfigFile.Read(area) ?? ConfigFor(area, queries[0].Document!.Db);
        var work = new AutoWork(this, service, area, config, profile: null, known: false, pendingOnly: false);
        if (await work.BeginAsync(ct).ConfigureAwait(true) is not null)
        {
            return new WikiRegenerateOutcome(0, 0, WikiText.L(RegisterText.ConsentRefused));
        }

        var (done, failed, streak, left) = (0, 0, 0, 0);
        string? note = null;
        foreach (var chunk in queries.Chunk(WikiAutoRegisterViewModel.ChunkSize))
        {
            if (ct.IsCancellationRequested || streak >= WikiAutoRegisterViewModel.MaxFillErrors)
            {
                break;
            }

            using var slots = new SemaphoreSlim(RegenerateParallel);
            var fills = chunk.Select(q => FillOneAsync(q.Document!, slots)).ToList();
            var saved = new List<string>();
            for (var i = 0; i < chunk.Length; i++)
            {
                progress?.Report(new WikiRegenerateStep(done + failed + 1, queries.Count, Ingesting: false));
                if (await fills[i].ConfigureAwait(true) is not { } fill)
                {
                    break; // 멈췄다
                }

                var error = fill.Error ?? (string.IsNullOrWhiteSpace(fill.Result?.Question) ? WikiText.L(RegisterText.FillFailed) : null);
                if (error is null)
                {
                    try
                    {
                        await work.UpdateAsync(chunk[i].RelativePath, current => CanRegenerate(current) ? WikiAutoRegisterViewModel.Rewrite(current, fill.Result!) : current, "regenerate", null, null, CancellationToken.None)
                            .ConfigureAwait(true);
                        saved.Add(chunk[i].RelativePath);
                    }
                    catch (Exception ex) when (ex is WikiRegisterException or IOException or UnauthorizedAccessException)
                    {
                        error = ex.Message;
                    }
                }

                (done, failed) = error is null ? (done + 1, failed) : (done, failed + 1);
                streak = fill.Error is null ? 0 : streak + 1;
                note = error ?? note;
            }

            await Task.WhenAll(fills).ConfigureAwait(true); // 멈췄을 때: 시작한 채우기가 다 끝난 뒤에 자리를 치운다
            if (saved.Count > 0)
            {
                progress?.Report(new WikiRegenerateStep(done + failed, queries.Count, Ingesting: true));
                var ingest = await work.IngestAsync(saved, CancellationToken.None).ConfigureAwait(true); // 멈췄어도 저장한 것은 정리한다
                left += ingest.Left;
                note = ingest.State == WikiIngestState.Done || ingest.Message.Length == 0 ? note : WikiText.F(RegisterText.IngestFailed, ingest.Message);
            }
        }

        return new WikiRegenerateOutcome(done, failed, note) { Left = left, Stopped = done + failed < queries.Count };

        async Task<WikiFillOutcome?> FillOneAsync(QueryDocument doc, SemaphoreSlim slots)
        {
            try
            {
                await slots.WaitAsync(ct).ConfigureAwait(true);
                try
                {
                    return await work.FillAsync(new WikiFillRequest(doc.Sql, doc.Db, doc.Tables), ct).ConfigureAwait(true);
                }
                finally
                {
                    slots.Release();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return null;
            }
        }
    }

    /// <summary>동시에 돌리는 다시 생성 수.</summary>
    private const int RegenerateParallel = 3;

    /// <summary>다시 생성할 수 있는 쿼리인가: 「개인」 이나 「검토 대기」.</summary>
    internal static bool CanRegenerate(QueryDocument? doc) => doc?.Status is QueryStatus.Personal or QueryStatus.PendingReview;

    private static WikiIngestOutcome Report(IProgress<WikiIngestOutcome>? progress, WikiIngestOutcome outcome)
    {
        progress?.Report(outcome);
        return outcome;
    }

    /// <summary>
    /// 넣기에 보낼 파일만 고른다. 값을 가리는 접속이면(<paramref name="mask"/>) 저장한 SQL 을 다시 살펴(<see cref="SqlValueScanner.Scan"/>, 운영처럼)
    /// 리터럴이 하나도 없고 값 든 주석·힌트도 없는 파일만 남긴다. 읽지 못하거나 형식이 틀린 파일도 뺀다(보내지 않는 쪽).
    /// <c>Left</c> 는 뺀 파일 수(파일은 저장·기록된 채 남는다).
    /// </summary>
    internal static (IReadOnlyList<string> Paths, int Left) Ingestable(SqlWikiArea area, IReadOnlyList<string> relativePaths, bool mask)
    {
        if (!mask)
        {
            return (relativePaths, 0);
        }

        var kept = new List<string>();
        foreach (var relative in relativePaths)
        {
            string? sql;
            try
            {
                sql = QueryDocumentFormat.Read(File.ReadAllText(Path.Combine(area.SqlFolder, relative)))?.Sql;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                sql = null;
            }

            if (sql is not null && HasNoValues(sql))
            {
                kept.Add(relative);
            }
        }

        return (kept, relativePaths.Count - kept.Count);
    }

    /// <summary>리터럴도 값 든 주석·힌트도 없는 SQL 이다(운영처럼 살핀다).</summary>
    private static bool HasNoValues(string sql) => SqlValueScanner.Scan(sql, production: true) is { Values.Count: 0, Comments.Count: 0 };
}
