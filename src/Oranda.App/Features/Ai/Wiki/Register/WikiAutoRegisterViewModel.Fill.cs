using System.Globalization;
using System.IO;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Language.Ai.Wiki.Register;
using Oranda.Language.Lexing;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>자동 등록 창: 한 묶음의 AI 채우기와 저장, 저장할 등록 문서 만들기.</summary>
public sealed partial class WikiAutoRegisterViewModel
{
    /// <summary>한 묶음을 채우고(동시에 <see cref="MaxParallel"/>개) 목록 순서대로 저장한다. 저장한 상대 경로를 돌려준다.</summary>
    private async Task<List<string>> FillAndSaveAsync(IWikiAutoRegisterWork work, WikiAutoRegisterItem[] chunk, Run run, CancellationToken ct)
    {
        var saved = new List<string>();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var slots = new SemaphoreSlim(Math.Max(1, MaxParallel));
        var fills = chunk.Select(item => FillOneAsync(work, item, run, slots, linked.Token)).ToArray();
        try
        {
            for (var i = 0; i < chunk.Length; i++)
            {
                var fill = await fills[i].ConfigureAwait(true);
                if (ct.IsCancellationRequested)
                {
                    break; // 멈췄다: 처리 중인 문장은 저장하지 않는다
                }

                if (fill is null)
                {
                    run.Stopped = WikiText.F(AutoRegisterText.StoppedFill, MaxFillErrors, run.FillError ?? ""); // 앞선 채우기가 잇달아 실패해 시작하지 않았다
                    break;
                }

                var item = chunk[i];
                if (fill.Error is { } error)
                {
                    item.Status = WikiText.F(AutoRegisterText.FillFailed, error);
                    item.Failures++;
                    run.Failed++;
                    Progress = Format(++run.Done, run.Total);
                    if (++run.FillErrors >= MaxFillErrors)
                    {
                        run.Stopped = WikiText.F(AutoRegisterText.StoppedFill, MaxFillErrors, error);
                        break;
                    }

                    continue;
                }

                run.FillErrors = 0;
                if (item.Action == WikiAutoRegisterAction.Regenerate && string.IsNullOrWhiteSpace(fill.Result?.Question))
                {
                    item.Status = WikiText.L(RegisterText.FillFailed); // 새 글이 없으면 있던 글을 그대로 둔다
                    item.Failures++;
                    run.Failed++;
                    Progress = Format(++run.Done, run.Total);
                    continue;
                }

                try
                {
                    // 저장은 짧다: 파일을 쓰고 기록을 마칠 때까지 취소하지 않는다(쓴 파일이 넣기에서 빠지지 않게).
                    var result = await SaveAsync(work, item, fill.Result, run).ConfigureAwait(true);
                    item.SavedPath = result.RelativePath;
                    saved.Add(result.RelativePath);
                    run.Saved++;
                }
                catch (Exception ex) when (ex is WikiRegisterException or IOException or UnauthorizedAccessException)
                {
                    item.Status = WikiText.F(RegisterText.SaveFailed, ex.Message);
                    item.Failures++;
                    run.Failed++;
                }

                Progress = Format(++run.Done, run.Total);
            }
        }
        finally
        {
            await linked.CancelAsync().ConfigureAwait(true);
            await Task.WhenAll(fills).ConfigureAwait(true); // 채우기는 예외를 내지 않는다(취소는 null)
            foreach (var item in chunk.Where(i => !i.IsDone && i.Status == WikiText.L(AutoRegisterText.Filling)))
            {
                item.Status = "";
            }
        }

        return saved;
    }

    /// <summary>할 일대로 저장한다: 새 파일, 바뀐 내용으로 고치기, 질문·설명만 새로 쓰기.</summary>
    private async Task<RegisterSaved> SaveAsync(IWikiAutoRegisterWork work, WikiAutoRegisterItem item, SqlFillResult? fill, Run run)
    {
        void Waiting(string text) => item.Status = text;
        RegisterSaved saved;
        switch (item)
        {
            case { Action: WikiAutoRegisterAction.Update, Target: { } old }:
                saved = await work.UpdateAsync(old.RelativePath, current => Update(current, item, fill), "update", item.ToOrigin(), Waiting, CancellationToken.None).ConfigureAwait(true);
                run.Updated++;
                item.Status = WikiText.L(AutoRegisterText.Updated);
                return saved;
            case { Action: WikiAutoRegisterAction.Regenerate, Target: { } old }:
                // AI 가 쓰는 사이 사람이 검토했으면 그 글을 그대로 둔다.
                saved = await work.UpdateAsync(old.RelativePath, current => current.Status == QueryStatus.PendingReview ? Rewrite(current, fill!) : current, "regenerate", item.ToOrigin(), Waiting, CancellationToken.None).ConfigureAwait(true);
                run.Regenerated++;
                item.Status = WikiText.L(AutoRegisterText.Regenerated);
                return saved;
            default:
                saved = await work.SaveAsync(Build(item, fill), item.ToOrigin(), Waiting, CancellationToken.None).ConfigureAwait(true);
                item.Status = WikiText.L(AutoRegisterText.Saved);
                return saved;
        }
    }

    /// <summary>원본이 바뀐 쿼리: SQL·바인드·테이블을 새것으로, 질문·설명·개념은 AI 가 쓴 것으로(없으면 있던 것). 사람이 다시 보도록 「검토 대기」 로 돌리고 팀에 올린 표시를 지운다(올린 것은 옛 SQL 이다).</summary>
    private static QueryDocument Update(QueryDocument current, WikiAutoRegisterItem item, SqlFillResult? fill) =>
        (string.IsNullOrWhiteSpace(fill?.Question) ? current : Rewrite(current, fill)) with
        {
            Sql = item.BoundSql,
            Binds = item.Binds,
            Tables = item.Tables,
            Status = QueryStatus.PendingReview,
            TeamPath = null,
        };

    /// <summary>질문·설명·개념만 AI 가 새로 쓴 것으로 바꾼다. SQL·작성자·등록일은 그대로, 상태는 「검토 대기」.</summary>
    internal static QueryDocument Rewrite(QueryDocument current, SqlFillResult fill) => current with
    {
        Question = fill.Question!.Trim(),
        Description = string.IsNullOrWhiteSpace(fill.Description) ? null : fill.Description.Trim(),
        Concepts = ConceptsOf(fill),
        Status = QueryStatus.PendingReview,
    };

    private static List<string> ConceptsOf(SqlFillResult fill) =>
        [.. fill.Concepts.Concat(fill.NewConcepts).Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal)];

    /// <summary>바뀐 쿼리를 채울 때 AI 에 보일 앞의 질문·설명. 자리 질문(「검토 필요: …」)이면 null.</summary>
    private static string? PreviousOf(WikiAutoRegisterItem item) =>
        item is { Action: WikiAutoRegisterAction.Update, Target.Document: var old } && !IsPlaceholder(old.Question)
            ? string.IsNullOrWhiteSpace(old.Description) ? old.Question : old.Question + " · " + old.Description
            : null;

    private static bool IsPlaceholder(string question) =>
        new[] { AutoRegisterText.Placeholder, WikiText.L(AutoRegisterText.Placeholder) }.Any(p => question.StartsWith(p.Replace("{0}", "", StringComparison.Ordinal), StringComparison.Ordinal));

    /// <summary>차례를 기다려 한 문장을 채운다. 멈췄거나 앞선 채우기가 잇달아 실패해 시작하지 않았으면 null.</summary>
    private async Task<WikiFillOutcome?> FillOneAsync(IWikiAutoRegisterWork work, WikiAutoRegisterItem item, Run run, SemaphoreSlim slots, CancellationToken ct)
    {
        try
        {
            await slots.WaitAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        try
        {
            if (Volatile.Read(ref run.Streak) >= MaxFillErrors)
            {
                return null;
            }

            item.Status = work.UsesAi ? WikiText.L(AutoRegisterText.Filling) : "";
            var outcome = await work.FillAsync(new WikiFillRequest(item.Sql, Db, item.Tables, item.Source, item.Title, item.Note, PreviousOf(item)), ct).ConfigureAwait(true);
            if (outcome.Error is { } error)
            {
                run.FillError = error;
                Interlocked.Increment(ref run.Streak);
            }
            else
            {
                Volatile.Write(ref run.Streak, 0);
            }

            return outcome;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            slots.Release();
        }
    }

    private static string Format(int done, int total) => done.ToString(CultureInfo.InvariantCulture) + "/" + total.ToString(CultureInfo.InvariantCulture);

    /// <summary>한 문장의 등록 문서. 채운 값이 없으면 자리 질문. 모듈은 AI 가 고른 것, 원본 폴더 이름과 같은 것, 설정의 첫 모듈 순.</summary>
    private QueryDocument Build(WikiAutoRegisterItem item, SqlFillResult? fill)
    {
        var question = string.IsNullOrWhiteSpace(fill?.Question)
            ? WikiText.F(AutoRegisterText.Placeholder, WikiAutoRegisterItem.OneLine(item.BoundSql, 40))
            : fill.Question.Trim();
        var modules = _config.Modules.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).ToList();
        var module = Known(fill?.Module)
            ?? Known(item.Module)
            ?? modules.FirstOrDefault()
            ?? SqlWikiLayout.DefaultModule;
        var concepts = fill is null
            ? []
            : ConceptsOf(fill);
        return new QueryDocument(
            question,
            string.IsNullOrWhiteSpace(fill?.Description) ? null : fill.Description.Trim(),
            module,
            item.Tables,
            item.Binds,
            concepts,
            _author,
            _today,
            "editor",
            Db,
            QueryStatus.PendingReview,
            item.BoundSql);

        string? Known(string? name) => name is null ? null : modules.FirstOrDefault(x => string.Equals(x, name.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
