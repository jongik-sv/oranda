using System.IO;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>자동 등록 창: 한 번의 실행(위키 사용 확인 → 테이블 레이아웃 → 남은 넣기 → 묶음마다 채우기·저장·넣기)과 그 요약.</summary>
public sealed partial class WikiAutoRegisterViewModel
{
    /// <summary>한 번의 실행이 모으는 것.</summary>
    private sealed class Run(int total)
    {
        public int Total { get; } = total;

        public int Done { get; set; }

        public int Saved { get; set; }

        /// <summary><see cref="Saved"/> 가운데 바뀐 쿼리를 고친 수와 다시 생성한 수.</summary>
        public int Updated { get; set; }

        public int Regenerated { get; set; }

        /// <summary>원본 위치를 적지 못한 까닭.</summary>
        public string? OriginNote { get; set; }

        public int Failed { get; set; }

        /// <summary>끝난 순서로 잇달아 실패한 채우기 수. <see cref="MaxFillErrors"/> 가 되면 기다리던 채우기를 시작하지 않는다.</summary>
        public int Streak;

        /// <summary>마지막으로 실패한 채우기의 까닭.</summary>
        public string? FillError { get; set; }

        /// <summary>목록 순서로 잇달아 실패한 채우기·넣기 수.</summary>
        public int FillErrors { get; set; }

        public int IngestErrors { get; set; }

        /// <summary>값이 남아 AI 에 보내지 않은 쿼리 수.</summary>
        public int ValuesLeft { get; set; }

        public bool Ingested { get; set; }

        /// <summary>마지막으로 실패하거나 건너뛴 넣기의 글.</summary>
        public string? IngestNote { get; set; }

        /// <summary>스스로 멈춘 까닭(잇단 실패).</summary>
        public string? Stopped { get; set; }

        public string? Tables { get; set; }
    }

    /// <summary>
    /// 위키 사용 확인(받지 못하면 아무것도 저장하지 않고 끝낸다) → (켰으면) DB 테이블 레이아웃 → 앞선 실행에서 남은 넣기 → <see cref="ChunkSize"/>건씩 채우기·「검토 대기」 저장 → 그 묶음 넣기.
    /// 취소하면 처리 중인 문장은 저장하지 않고, 그 묶음에서 이미 저장한 것을 넣은 뒤 멈춘다(넣기는 취소하지 않는다). 묶음 사이에서도 멈춘다.
    /// AI 실행이 실패한 문장은 저장하지 않고 남긴다(다음 시작에서 다시). 실패가 잇달면 스스로 멈춘다.
    /// 이 창에서 실패했던 문장은 맨 뒤에 하고, 남은 넣기가 실패해도 새 쿼리는 이어 간다.
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (Work is not { } work || IsBusy || _blocked)
        {
            return; // 등록할 수 없는 접속이면 아무것도 저장하지 않는다
        }

        IsRunning = true;
        try
        {
            var snapshot = await Task.Run(TakeSnapshot, CancellationToken.None).ConfigureAwait(true);
            Classify(snapshot);
            var pending = Items.Where(i => i.IsPending).OrderBy(i => i.Failures).ToList();
            var run = new Run(pending.Count);
            Progress = Format(0, run.Total);
            Summary = "";
            try
            {
                if ((pending.Count > 0 || snapshot.Leftovers.Count > 0) && await work.BeginAsync(ct).ConfigureAwait(true) is { } refused)
                {
                    Summary = refused; // 자리 질문으로 저장하면 다음부터 「이미 있음」 이라 채울 길이 없다
                    return;
                }

                if ((_origins.Count > 0 || _folders.Count > 0) && !ct.IsCancellationRequested
                    && await work.RecordSourcesAsync(new Dictionary<string, QueryOrigin>(_origins, StringComparer.Ordinal), [.. _folders], ct).ConfigureAwait(true) is { Ok: false } failed)
                {
                    run.OriginNote = failed.Message; // 쿼리 등록은 이어 간다
                }

                if (HasTablesToRead && _tableReader is { } reader && !ct.IsCancellationRequested)
                {
                    run.Tables = await ReadTablesAsync(work, reader, ct).ConfigureAwait(true);
                    Summary = run.Tables;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 아래에서 멈춘다
            }

            foreach (var paths in snapshot.Leftovers.Chunk(LeftoverChunkSize))
            {
                if (ct.IsCancellationRequested || run.Stopped is not null)
                {
                    break;
                }

                await IngestAsync(work, paths, run).ConfigureAwait(true);
            }

            if (pending.Count > 0)
            {
                (run.Stopped, run.IngestErrors) = (null, 0); // 남은 것의 실패가 새 쿼리를 막지 않는다
            }

            foreach (var chunk in pending.Chunk(ChunkSize))
            {
                if (ct.IsCancellationRequested || run.Stopped is not null)
                {
                    break;
                }

                Stage = WikiText.L(AutoRegisterText.StageFill);
                var saved = await FillAndSaveAsync(work, chunk, run, ct).ConfigureAwait(true);
                if (saved.Count > 0)
                {
                    await IngestAsync(work, saved, run).ConfigureAwait(true); // 멈췄어도(창을 닫아도) 저장한 것은 넣는다
                }
            }

            Summary = Summarize(run, ct.IsCancellationRequested);
        }
        finally
        {
            var after = await Task.Run(TakeSnapshot, CancellationToken.None).ConfigureAwait(true);
            IsRunning = false;
            IsStopping = false;
            Classify(after);
            if (Regenerate && !Items.Any(i => i.IsPending && i.Action == WikiAutoRegisterAction.Regenerate))
            {
                Regenerate = false; // 다 했다: 한 번 더 하려면 다시 켠다
            }

            RefreshTables();
        }
    }

    private string Summarize(Run run, bool cancelled)
    {
        var counts = WikiText.F(AutoRegisterText.Summary, run.Saved, Items.Count(i => i.Skip is not null && !i.IsGone), run.Failed);
        var kinds = run.Updated + run.Regenerated > 0 ? WikiText.F(AutoRegisterText.SummaryKinds, run.Updated, run.Regenerated) : null;
        var gone = Items.Count(i => i.IsGone) is var left and > 0 ? WikiText.F(AutoRegisterText.GoneNote, left) : null;
        var ingest = new List<string>();
        if (run.Ingested)
        {
            ingest.Add(WikiText.L(RegisterText.IngestDone));
        }

        if (run.ValuesLeft > 0)
        {
            ingest.Add(WikiText.F(RegisterText.ValuesLeft, run.ValuesLeft));
        }

        if (run.IngestNote is { Length: > 0 } note)
        {
            ingest.Add(note);
        }

        return Join(cancelled ? WikiText.L(RegisterText.Cancelled) + " · " + counts : counts, kinds, gone, run.Stopped, run.OriginNote, run.Tables, string.Join(" · ", ingest));
    }

    private static string Join(params string?[] lines) => string.Join('\n', lines.Where(l => !string.IsNullOrEmpty(l)));

    /// <summary>목록의 모든 쿼리(이미 있는 것 포함)가 쓰는 테이블을 사전에서 읽어 쓴다. 실패해도 예외를 내지 않고 까닭을 글로 돌려준다: 쿼리 등록은 이어 간다.</summary>
    private async Task<string> ReadTablesAsync(IWikiAutoRegisterWork work, IWikiTableReader reader, CancellationToken ct)
    {
        var statements = Items.Where(i => i.IsQuery).Select(i => i.Sql).ToList();
        Stage = WikiText.F(AutoRegisterText.StageTables, 0, "…");
        var progress = new Progress<(int Done, int Total)>(p =>
        {
            if (IsRunning && p.Done < p.Total)
            {
                Stage = WikiText.F(AutoRegisterText.StageTables, p.Done, p.Total);
            }
        });
        var read = await reader.ReadAsync(ConnectionId, statements, progress, ct).ConfigureAwait(true);
        var parts = new List<string>();
        try
        {
            var written = await work.SaveLayoutsAsync(read.Tables, ct).ConfigureAwait(true);
            parts.Add(WikiText.F(AutoRegisterText.TablesDone, written.Written, written.Unchanged));
            if (read.Error is null)
            {
                _tablesRead = statements.Count;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            parts.Add(WikiText.F(AutoRegisterText.TablesFailed, ex.Message));
        }

        if (read.Missing > 0)
        {
            parts.Add(WikiText.F(AutoRegisterText.TablesMissing, read.Missing));
        }

        if (read.Error is { } error)
        {
            parts.Add(WikiText.F(AutoRegisterText.TablesFailed, error));
        }

        return string.Join(" · ", parts);
    }

    private async Task IngestAsync(IWikiAutoRegisterWork work, IReadOnlyList<string> paths, Run run)
    {
        Stage = WikiText.L(IsStopping ? AutoRegisterText.Stopping : AutoRegisterText.StageIngest);
        var outcome = await work.IngestAsync(paths, CancellationToken.None).ConfigureAwait(true);
        run.ValuesLeft += outcome.Left;
        switch (outcome.State)
        {
            case WikiIngestState.Done:
                run.Ingested = true;
                run.IngestErrors = 0;
                break;
            case WikiIngestState.Failed:
                run.IngestNote = WikiText.F(RegisterText.IngestFailed, outcome.Message);
                if (++run.IngestErrors >= MaxIngestErrors)
                {
                    run.Stopped = WikiText.F(AutoRegisterText.StoppedIngest, MaxIngestErrors);
                }

                break;
            default:
                run.IngestNote = outcome.Message.Length > 0 ? outcome.Message : run.IngestNote;
                break;
        }
    }
}
