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

    /// <summary>INSERT 대상 표 이름: 단일 내보내기와 같은 순서(질의가 알려 준 표 → 그리드 열의 기준 표 → <c>TABLE_NAME</c>).</summary>
    public static string TableName(ExportResultItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Source?.SuggestedTableName ?? ExcelExportPlan.TableNameOf(item.Grid.Columns) ?? "TABLE_NAME";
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

/// <summary>모든 결과 내보내기 — <see cref="ExportRunner"/> 의 여러 결과 쪽.</summary>
internal static class ExportAllRunner
{
    /// <summary>
    /// 결과를 탭 순서대로 내보낸다. <paramref name="target"/> 은 Excel·INSERT 면 파일, 그 밖이면 폴더다.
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
        var failures = new List<string>();
        var fallbacks = new List<string>();
        var warnings = new List<string>();
        var created = new List<string>();
        var perFile = ExportAllPlan.IsPerFile(options.Format);
        string? temp = null;
        long total = 0;
        var ok = 0;
        string? remember = null;
        var done = false;

        // 결과 하나를 스트림에 쓴다. 실패는 기록하고 그 이유를, 성공이면 null(취소는 그대로 올린다).
        async Task<string?> WriteOneAsync(int i, ExportOptions opts, Stream destination)
        {
            var item = results[i];
            var useScope = scope;
            if (scope == ExcelExportScope.AllRows && item.Source is null)
            {
                useScope = ExcelExportScope.LoadedRows;
                fallbacks.Add(item.Title);
            }

            var offset = total;
            var step = new OffsetProgress(progress, offset);
            try
            {
                var summary = await ExportRunner.WriteAsync(transfer, new ExportJob(useScope, item.Source, item.Grid, opts), destination, step, ct).ConfigureAwait(true);
                total += summary.Rows;
                ok++;
                warnings.AddRange(summary.Warnings);
                progress?.Report(total);
                return null;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException
                                       or InvalidDataException)
            {
                var reason = ex.Message.ReplaceLineEndings(" ");
                failures.Add($"{item.Title}: {reason}");
                return reason;
            }
        }

        try
        {
            if (perFile)
            {
                if (!Directory.Exists(target))
                {
                    throw new DirectoryNotFoundException(ExportText.PathNoFolder(target));
                }

                var names = ExportAllPlan.FileNames(results.Select(r => (string?)r.Title).ToList(), ExportDialogViewModel.Extension(options.Format));
                for (var i = 0; i < results.Count; i++)
                {
                    var path = Path.Combine(target, names[i]);
                    created.Add(path);
                    string? error;
                    await using (var fs = Create(path))
                    {
                        error = await WriteOneAsync(i, options, fs).ConfigureAwait(true);
                    }

                    if (error is not null)
                    {
                        created.Remove(path);
                        TryDelete(path);
                    }
                    else
                    {
                        remember ??= path;
                    }
                }
            }
            else if (options.Format == TransferFormat.Xlsx)
            {
                // 결과마다 임시 통합 문서에 쓴 뒤 시트를 모아 한 파일로 합친다(실패한 결과는 빼고).
                temp = Path.Combine(Path.GetTempPath(), "oranda-export-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(temp);
                var sheets = XlsxWorkbookMerger.SheetNames(results.Select(r => (string?)r.Title).ToList(), ExportText.ResultFallback);
                var parts = new List<string>();
                for (var i = 0; i < results.Count; i++)
                {
                    var part = Path.Combine(temp, i + ".xlsx");
                    string? error;
                    await using (var fs = Create(part))
                    {
                        error = await WriteOneAsync(i, options with { SheetName = sheets[i] }, fs).ConfigureAwait(true);
                    }

                    if (error is null)
                    {
                        parts.Add(part);
                    }
                }

                if (parts.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    created.Add(target);
                    var inputs = parts.Select(p => (Stream)File.OpenRead(p)).ToList();
                    try
                    {
                        // 합치기는 시트를 통째로 옮기므로 UI 스레드 밖에서 한다(큰 결과에서 창이 멈추지 않게).
                        await using var fs = Create(target);
                        await Task.Run(() => XlsxWorkbookMerger.Merge(inputs, fs), ct).ConfigureAwait(true);
                    }
                    finally
                    {
                        foreach (var s in inputs)
                        {
                            await s.DisposeAsync().ConfigureAwait(true);
                        }
                    }

                    remember = target;
                }
            }
            else
            {
                // INSERT: 한 파일에 결과마다 주석 한 줄 + INSERT 묶음. 실패한 결과는 쓰다 만 줄을 잘라 내고 이유를 주석으로 남긴다.
                created.Add(target);
                await using (var fs = Create(target))
                {
                    for (var i = 0; i < results.Count; i++)
                    {
                        var item = results[i];
                        await WriteLineAsync(fs, (i > 0 ? "\n" : string.Empty) + ExportAllPlan.CommentLine(item), ct).ConfigureAwait(true);
                        var start = fs.Position;
                        if (await WriteOneAsync(i, options with { InsertTableName = ExportAllPlan.TableName(item), SheetName = null }, fs).ConfigureAwait(true) is { } error)
                        {
                            fs.SetLength(start);
                            fs.Position = start;
                            await WriteLineAsync(fs, "-- " + ExportText.InsertFailedComment(error), ct).ConfigureAwait(true);
                        }
                    }
                }

                if (ok > 0)
                {
                    remember = target;
                }
            }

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

            lines.AddRange(warnings.Distinct(StringComparer.Ordinal));
            var text = string.Join(' ', lines);
            DataTransferCommands.Notify?.Invoke(text);
            GridEdit.SaveFeedback.ShowExported(total, shown);
            if (openAfter && !ExportRunner.OpenFile(shown))
            {
                DataTransferCommands.Notify?.Invoke(ExportText.OpenFailed(shown));
            }

            return new ExportOutcome(new TransferSummary(total, sw.Elapsed) { Warnings = warnings }, text, failures.Count > 0);
        }
        catch (OperationCanceledException)
        {
            DataTransferCommands.Notify?.Invoke(ExportText.Canceled);
            return new ExportOutcome(null, ExportText.Canceled, false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException
                                   or InvalidDataException)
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

            if (temp is not null)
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
    }

    private static FileStream Create(string path) =>
        new(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous);

    private static Task WriteLineAsync(Stream stream, string line, CancellationToken ct) =>
        stream.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), ct).AsTask();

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

    /// <summary>결과 하나의 진행(행 수)에 앞 결과들의 행 수를 더해 알린다.</summary>
    private sealed class OffsetProgress(IProgress<long>? inner, long offset) : IProgress<long>
    {
        public void Report(long value) => inner?.Report(offset + value);
    }
}
