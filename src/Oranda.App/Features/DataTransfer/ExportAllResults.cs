using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.ResultGrid;
using Oranda.Core.Transfer;

namespace Oranda.App.Features.DataTransfer;

/// <summary>
/// 「모든 결과」 내보내기의 결과 하나: 결과 탭 제목, 서버에서 다시 읽을 질의(조회 문장이 아니거나 세션을 모르면 null), 그 결과 그리드.
/// </summary>
public sealed record ExportResultItem(string Title, ExportSource? Source, ResultGridModel Grid)
{
    /// <summary>INSERT 파일의 주석에 적을 문장 글. 없으면 <see cref="Source"/> 의 문장.</summary>
    public string? StatementText { get; init; }

    /// <summary>결과 영역의 결과 번호(<c>export_result</c> 의 <c>index</c> 와 같은 번호). 모르면 -1.</summary>
    public int Index { get; init; } = -1;

    /// <summary>INSERT 대상 표 이름을 사람(또는 에이전트)이 정했으면 그 이름. null 이면 <see cref="ExportAllPlan.TableName"/> 의 기본 규칙.</summary>
    public string? InsertTableName { get; init; }

    /// <summary>결과 출처(집계·여러 테이블 판정). null 이면 쓸 때 문장 글로 가린다(<see cref="ExportOrigin.Of(ExportResultItem)"/>).</summary>
    public Oranda.Language.Editing.ResultOrigin? Origin { get; init; }
}

/// <summary>
/// F5 로 낸 여러 결과를 한 번에 내보내는 규칙(순수 계산): 결과마다의 파일 이름·INSERT 표 이름·주석 줄.
/// Excel 은 시트 하나씩 한 파일(<see cref="XlsxWorkbookMerger"/>), INSERT 는 한 파일, 그 밖의 형식은 결과마다 파일 하나다.
/// </summary>
public static class ExportAllPlan
{
    /// <summary>INSERT 주석에 적는 문장의 최대 글자 수.</summary>
    private const int MaxCommentChars = 200;

    /// <summary>결과 하나에 한 파일인 형식(CSV·TSV·JSON). Excel·INSERT 는 한 파일에 모은다.</summary>
    public static bool IsPerFile(TransferFormat format) => format is not (TransferFormat.Xlsx or TransferFormat.Insert);

    /// <summary>
    /// 결과마다의 파일 이름: 탭 제목(못 쓰는 글자는 <c>_</c>) + 확장자. 제목이 비면 <c>결과_N</c>. 대소문자 무시로 겹치면 「 (2)」를 붙인다.
    /// </summary>
    public static IReadOnlyList<string> FileNames(IReadOnlyList<string?> titles, string extension)
    {
        ArgumentNullException.ThrowIfNull(titles);
        var invalid = Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*").ToHashSet();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>(titles.Count);
        for (var i = 0; i < titles.Count; i++)
        {
            var clean = new string((titles[i] ?? string.Empty).Trim().Select(ch => invalid.Contains(ch) || char.IsControl(ch) ? '_' : ch).ToArray()).Trim().TrimEnd('.');
            if (clean.Length == 0)
            {
                clean = ExportText.ResultFileFallback(i + 1);
            }

            var name = clean + extension;
            for (var n = 2; !used.Add(name); n++)
            {
                name = $"{clean} ({n}){extension}";
            }

            names.Add(name);
        }

        return names;
    }

    /// <summary>INSERT 대상 표 이름: 정한 이름(<see cref="ExportResultItem.InsertTableName"/>) → 질의가 알려 준 표 → 그리드 열의 기준 표 → <c>TABLE_NAME</c>.</summary>
    public static string TableName(ExportResultItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return (string.IsNullOrWhiteSpace(item.InsertTableName) ? null : item.InsertTableName.Trim())
            ?? DefaultTableName(item) ?? "TABLE_NAME";
    }

    /// <summary>
    /// 정하지 않았을 때의 기본 표 이름: 집계·여러 테이블 결과(<see cref="ExportOrigin"/>)면 짐작하지 않고 null, 아니면 질의가 알려 준 표 → 그리드 열의 기준 표(모르면 null).
    /// </summary>
    public static string? DefaultTableName(ExportResultItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return ExportOrigin.Of(item).IsDerived ? null : item.Source?.SuggestedTableName ?? ExcelExportPlan.TableNameOf(item.Grid.Columns);
    }

    /// <summary>INSERT 묶음 앞 주석 한 줄: <c>-- 결과 1: SELECT …</c>(줄바꿈은 빈칸으로, 길면 줄임).</summary>
    public static string CommentLine(ExportResultItem item, string? note = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        var text = note ?? item.StatementText ?? item.Source?.Query.Text ?? string.Empty;
        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (flat.Length > MaxCommentChars)
        {
            flat = flat[..(char.IsHighSurrogate(flat[MaxCommentChars - 1]) ? MaxCommentChars - 1 : MaxCommentChars)] + "…";
        }

        var title = item.Title.Replace('\r', ' ').Replace('\n', ' ');
        return flat.Length == 0 ? "-- " + title : $"-- {title}: {flat}";
    }
}

/// <summary>모든 결과 쓰기에서 결과 하나의 결과: 결과 탭 제목, 이름(Excel 은 시트, INSERT 는 표, 그 밖은 파일 이름), 쓴 행 수, 실패면 그 예외.</summary>
internal sealed record ExportAllPart(string Title, string Name, long Rows, Exception? Error)
{
    public bool Written => Error is null;

    /// <summary>실패 이유 한 줄(사람이 보는 알림·INSERT 주석).</summary>
    public string Reason => Error?.Message.ReplaceLineEndings(" ") ?? string.Empty;
}

/// <summary>
/// 모든 결과 쓰기의 바탕 — 대화상자(<see cref="ExportAllRunner"/>)와 밖의 에이전트 <c>export_result</c>(all) 가 함께 쓴다:
/// 결과를 탭 순서대로, Excel 은 결과마다 시트 하나인 한 통합 문서(<see cref="XlsxWorkbookMerger"/>), INSERT 는 결과마다 주석 한 줄 + INSERT 묶음인 한 파일,
/// 그 밖의 형식은 결과마다 파일 하나(<see cref="ExportAllPlan.FileNames"/>). 결과 하나가 실패해도 나머지는 쓰고 그 결과를 <see cref="Parts"/> 에 실패로 남긴다.
/// 알림·기억·파일 열기는 하지 않고, 파일을 어디에 어떻게 만들지(덮어쓰기·임시 이름 뒤 바꿔 넣기)는 부르는 쪽이 스트림으로 정한다. 취소는 그대로 올린다.
/// </summary>
/// <param name="results">쓸 결과(탭 순서).</param>
/// <param name="write">결과 하나를 스트림에 쓴다(서버 재실행 또는 그리드 값 — 부르는 쪽이 정한다).</param>
/// <param name="failsOne">이 예외면 그 결과만 실패로 남기고 다음으로 간다. 아니면 전체를 멈추고 올린다.</param>
/// <param name="progress">지금까지 쓴 행 수(앞 결과들의 행 수를 더한 값).</param>
internal sealed class ExportAllWriter(IReadOnlyList<ExportResultItem> results, ExportAllWriter.WriteOne write, Func<Exception, bool> failsOne, IProgress<long>? progress)
{
    /// <summary>결과 하나를 <paramref name="destination"/> 에 쓴다.</summary>
    internal delegate Task<TransferSummary> WriteOne(ExportResultItem item, ExportOptions options, Stream destination, IProgress<long> progress, CancellationToken ct);

    /// <summary>대화상자가 결과 하나의 실패로 보는 예외(그 밖은 전체 실패).</summary>
    internal static bool IsResultFailure(Exception ex) =>
        ex is InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidDataException;

    /// <summary>결과마다의 결과(쓴 순서). 쓰지 못한 결과도 들어 있다.</summary>
    public List<ExportAllPart> Parts { get; } = [];

    /// <summary>쓴 행 수의 합.</summary>
    public long Total { get; private set; }

    /// <summary>쓰기기가 남긴 경고(겹친 것 그대로).</summary>
    public List<string> Warnings { get; } = [];

    /// <summary>쓴 결과 수.</summary>
    public int Written => Parts.Count(p => p.Written);

    /// <summary>Excel: 결과마다 임시 통합 문서에 쓴 뒤 시트를 모아 <paramref name="openTarget"/> 이 준 스트림에 합친다(실패한 결과는 뺀다). 쓴 결과가 없으면 열지 않고 false.</summary>
    public async Task<bool> WorkbookAsync(ExportOptions options, Func<Stream> openTarget, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(openTarget);
        var temp = Path.Combine(Path.GetTempPath(), "oranda-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var sheets = XlsxWorkbookMerger.SheetNames(results.Select(r => (string?)r.Title).ToList(), ExportText.ResultFallback);
            var parts = new List<string>();
            for (var i = 0; i < results.Count; i++)
            {
                var part = Path.Combine(temp, i + ".xlsx");
                bool ok;
                await using (var fs = Create(part))
                {
                    ok = await OneAsync(results[i], sheets[i], options with { SheetName = sheets[i] }, fs, ct).ConfigureAwait(true);
                }

                if (ok)
                {
                    parts.Add(part);
                }
            }

            if (parts.Count == 0)
            {
                return false;
            }

            ct.ThrowIfCancellationRequested();
            var inputs = parts.Select(p => (Stream)File.OpenRead(p)).ToList();
            try
            {
                // 합치기는 시트를 통째로 옮기므로 UI 스레드 밖에서 한다(큰 결과에서 창이 멈추지 않게).
                await using var fs = openTarget();
                await Task.Run(() => XlsxWorkbookMerger.Merge(inputs, fs), ct).ConfigureAwait(true);
            }
            finally
            {
                foreach (var s in inputs)
                {
                    await s.DisposeAsync().ConfigureAwait(true);
                }
            }

            return true;
        }
        finally
        {
            try
            {
                Directory.Delete(temp, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 임시 폴더를 못 지워도 결과 알림이 우선이다.
            }
        }
    }

    /// <summary>
    /// INSERT: <paramref name="destination"/> 한 파일에 결과마다 주석 한 줄 + INSERT 묶음(표 이름은 <see cref="ExportAllPlan.TableName"/>).
    /// 실패한 결과는 쓰다 만 줄을 잘라 내고 이유를 주석으로 남긴다. 스트림은 위치를 옮길 수 있어야 한다.
    /// </summary>
    public async Task InsertAsync(ExportOptions options, Stream destination, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(destination);
        for (var i = 0; i < results.Count; i++)
        {
            var item = results[i];
            await WriteLineAsync(destination, (i > 0 ? "\n" : string.Empty) + ExportAllPlan.CommentLine(item), ct).ConfigureAwait(true);
            var start = destination.Position;
            var table = ExportAllPlan.TableName(item);
            var comment = ExportOrigin.Comment(ExportOrigin.Of(item)); // 집계·여러 테이블 결과: 대상 표를 사람이 정했다는 주석
            if (!await OneAsync(item, table, options with { InsertTableName = table, InsertComment = comment, SheetName = null }, destination, ct).ConfigureAwait(true))
            {
                destination.SetLength(start);
                destination.Position = start;
                await WriteLineAsync(destination, "-- " + ExportText.InsertFailedComment(Parts[^1].Reason), ct).ConfigureAwait(true);
            }
        }
    }

    /// <summary>
    /// 결과마다 파일 하나: <paramref name="open"/> 이 파일 이름(<see cref="FileNames"/>)으로 스트림을 주고, 그 결과가 실패하면 스트림을 닫은 뒤
    /// <paramref name="discard"/> 로 그 이름을 알린다(부르는 쪽이 지운다).
    /// </summary>
    public async Task PerFileAsync(ExportOptions options, Func<string, Stream> open, Action<string> discard, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(discard);
        var names = FileNames(options.Format);
        for (var i = 0; i < results.Count; i++)
        {
            bool ok;
            await using (var fs = open(names[i]))
            {
                ok = await OneAsync(results[i], names[i], options, fs, ct).ConfigureAwait(true);
            }

            if (!ok)
            {
                discard(names[i]);
            }
        }
    }

    /// <summary>결과마다 파일 하나인 형식의 파일 이름들(결과 순서, <see cref="ExportAllPlan.FileNames"/>).</summary>
    public IReadOnlyList<string> FileNames(TransferFormat format) =>
        ExportAllPlan.FileNames(results.Select(r => (string?)r.Title).ToList(), ExportDialogViewModel.Extension(format));

    /// <summary>결과 하나를 쓴다. 실패(<c>failsOne</c>)는 기록하고 false, 성공이면 true(취소는 그대로 올린다).</summary>
    private async Task<bool> OneAsync(ExportResultItem item, string name, ExportOptions options, Stream destination, CancellationToken ct)
    {
        var step = new OffsetProgress(progress, Total);
        try
        {
            var summary = await write(item, options, destination, step, ct).ConfigureAwait(true);
            Total += summary.Rows;
            Warnings.AddRange(summary.Warnings);
            Parts.Add(new ExportAllPart(item.Title, name, summary.Rows, null));
            progress?.Report(Total);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && failsOne(ex))
        {
            Parts.Add(new ExportAllPart(item.Title, name, 0, ex));
            return false;
        }
    }

    private static FileStream Create(string path) =>
        new(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous);

    private static Task WriteLineAsync(Stream stream, string line, CancellationToken ct) =>
        stream.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), ct).AsTask();

    /// <summary>결과 하나의 진행(행 수)에 앞 결과들의 행 수를 더해 알린다.</summary>
    private sealed class OffsetProgress(IProgress<long>? inner, long offset) : IProgress<long>
    {
        public void Report(long value) => inner?.Report(offset + value);
    }
}

/// <summary>모든 결과 내보내기 — <see cref="ExportRunner"/> 의 여러 결과 쪽(대화상자). 쓰기는 <see cref="ExportAllWriter"/>, 여기는 파일 만들기·알림·기억·열기.</summary>
internal static class ExportAllRunner
{
    /// <summary>
    /// 결과를 탭 순서대로 내보낸다. <paramref name="target"/> 은 Excel·INSERT 면 파일, 그 밖이면 폴더다(같은 이름이 있으면 덮어쓴다 — 대화상자가 미리 알린다).
    /// 결과 하나가 실패해도 나머지는 쓰고 실패한 결과를 알린다(상태는 오류로). 취소하면 이번에 쓴 파일을 모두 지운다.
    /// 전체 행(서버 재실행)은 결과마다 차례로 다시 실행하고, 다시 실행할 수 없는 결과는 그리드에 불러온 행을 쓴다.
    /// </summary>
    internal static async Task<ExportOutcome> ExportAsync(IDataTransferService transfer, IReadOnlyList<ExportResultItem> results, ExcelExportScope scope,
        ExportOptions options, string target, bool openAfter, IProgress<long>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(options);
        var sw = Stopwatch.StartNew();
        var fallbacks = new List<string>();
        var created = new List<string>();
        var perFile = ExportAllPlan.IsPerFile(options.Format);
        string? remember = null;
        var done = false;

        // 결과 하나: 다시 실행할 수 없는 결과는 전체 행 대신 그리드에 불러온 행을 쓴다.
        Task<TransferSummary> WriteOneAsync(ExportResultItem item, ExportOptions opts, Stream destination, IProgress<long> step, CancellationToken token)
        {
            var useScope = scope;
            if (scope == ExcelExportScope.AllRows && item.Source is null)
            {
                useScope = ExcelExportScope.LoadedRows;
                fallbacks.Add(item.Title);
            }

            return ExportRunner.WriteAsync(transfer, new ExportJob(useScope, item.Source, item.Grid, opts), destination, step, token);
        }

        var writer = new ExportAllWriter(results, WriteOneAsync, ExportAllWriter.IsResultFailure, progress);
        try
        {
            if (perFile)
            {
                if (!Directory.Exists(target))
                {
                    throw new DirectoryNotFoundException(ExportText.PathNoFolder(target));
                }

                await writer.PerFileAsync(
                    options,
                    name =>
                    {
                        var path = Path.Combine(target, name);
                        created.Add(path);
                        return Create(path);
                    },
                    name =>
                    {
                        var path = Path.Combine(target, name);
                        created.Remove(path);
                        TryDelete(path);
                    },
                    ct).ConfigureAwait(true);
                remember = writer.Parts.FirstOrDefault(p => p.Written) is { } first ? Path.Combine(target, first.Name) : null;
            }
            else if (options.Format == TransferFormat.Xlsx)
            {
                var wrote = await writer.WorkbookAsync(
                    options,
                    () =>
                    {
                        created.Add(target);
                        return Create(target);
                    },
                    ct).ConfigureAwait(true);
                remember = wrote ? target : null;
            }
            else
            {
                created.Add(target);
                await using (var fs = Create(target))
                {
                    await writer.InsertAsync(options, fs, ct).ConfigureAwait(true);
                }

                remember = writer.Written > 0 ? target : null;
            }

            var failures = writer.Parts.Where(p => !p.Written).Select(p => $"{p.Title}: {p.Reason}").ToList();
            var ok = writer.Written;
            var total = writer.Total;
            if (ok == 0)
            {
                var message = ExportText.Failed(string.Join("; ", failures));
                DataTransferCommands.Notify?.Invoke(message);
                GridEdit.SaveFeedback.ShowExportFailed(string.Join("; ", failures));
                return new ExportOutcome(null, message, true);
            }

            done = true;
            var shown = perFile ? target : remember!;
            ExcelExportPlan.Remember(remember!, options.Format, openAfter);
            var lines = new List<string> { ExportText.DoneAll(ok, total, sw.Elapsed.TotalSeconds, shown) };
            if (fallbacks.Count > 0)
            {
                lines.Add(ExportText.RerunFallback(string.Join(", ", fallbacks)));
            }

            if (failures.Count > 0)
            {
                lines.Add(ExportText.SomeFailed(string.Join("; ", failures)));
            }

            lines.AddRange(writer.Warnings.Distinct(StringComparer.Ordinal));
            var text = string.Join(' ', lines);
            DataTransferCommands.Notify?.Invoke(text);
            GridEdit.SaveFeedback.ShowExported(total, shown);
            if (openAfter && !ExportRunner.OpenFile(shown))
            {
                DataTransferCommands.Notify?.Invoke(ExportText.OpenFailed(shown));
            }

            return new ExportOutcome(new TransferSummary(total, sw.Elapsed) { Warnings = writer.Warnings }, text, failures.Count > 0);
        }
        catch (OperationCanceledException)
        {
            DataTransferCommands.Notify?.Invoke(ExportText.Canceled);
            return new ExportOutcome(null, ExportText.Canceled, false);
        }
        catch (Exception ex) when (ExportAllWriter.IsResultFailure(ex))
        {
            var message = ExportText.Failed(ex.Message);
            DataTransferCommands.Notify?.Invoke(message);
            GridEdit.SaveFeedback.ShowExportFailed(ex.Message);
            return new ExportOutcome(null, message, true);
        }
        finally
        {
            if (!done)
            {
                foreach (var path in created)
                {
                    TryDelete(path);
                }
            }
        }
    }

    private static FileStream Create(string path) =>
        new(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // 지우지 못해도 원래 결과 알림이 우선이다.
        }
    }
}
