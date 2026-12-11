using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>
/// 대화 파일 첨부의 입구 세 곳(붙여 넣기·끌어 놓기·파일 선택)에서 이미지가 아닌 파일을 꺼낸다(사용자 요청 2026-12-11). 이미지 파일은 <see cref="AiImageSources"/> 가 맡는다.
/// 판정·글자 판별은 <see cref="AiFileReader"/> 가 맡고, 여기서는 이름·크기로 먼저 거르고 한도까지만 읽는다(큰 파일을 끝까지 읽지 않게).
/// </summary>
public static class AiFileSources
{
    /// <summary>이미지가 아닌 파일(폴더 제외)이다.</summary>
    public static bool IsAttachableFile(IStorageItem item) =>
        item is IStorageFile file && !AiImageSources.IsImageFileName(file.Name)
        && !(file.TryGetLocalPath() is { } path && Directory.Exists(path)); // 폴더를 파일로 넘기는 플랫폼: 폴더는 위키 붙이기로 간다

    /// <summary>끌어 놓은 데이터에 이미지가 아닌 파일이 있다.</summary>
    public static bool HasFile(IDataTransfer data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data.Contains(DataFormat.File) && data.TryGetFiles() is { } items && items.Any(IsAttachableFile);
    }

    /// <summary>클립보드의 파일 목록(탐색기·Finder 에서 복사한 파일). 없거나 읽지 못하면 빈 목록.</summary>
    public static async Task<IReadOnlyList<IStorageItem>> ClipboardFilesAsync(IClipboard clipboard)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        try
        {
            var formats = await clipboard.GetDataFormatsAsync().ConfigureAwait(true);
            if (!formats.Contains(DataFormat.File))
            {
                return [];
            }

            return await clipboard.TryGetFilesAsync().ConfigureAwait(true) is { Length: > 0 } files ? files : [];
        }
#pragma warning disable CA1031 // 클립보드는 다른 프로세스가 점유하면 어떤 예외든 낸다: 파일이 없는 것으로 다룬다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return [];
        }
    }

    /// <summary>
    /// 이미지가 아닌 파일들을 읽어 판정한다. 읽기 전에 개수를 자르고(넘친 개수는 붙일 때 「5개까지」 안내가 나가도록 하나 더 읽는다), 이름·크기로 거를 수 있으면 읽지 않는다.
    /// </summary>
    public static async Task<IReadOnlyList<AiFileReadResult>> ReadAsync(IEnumerable<IStorageItem> items, int max = AiFileReader.MaxCount)
    {
        ArgumentNullException.ThrowIfNull(items);
        var result = new List<AiFileReadResult>();
        foreach (var file in items.Where(IsAttachableFile).Cast<IStorageFile>().Take(Math.Max(0, max) + 1))
        {
            long? size = null;
            try
            {
                size = (long?)(await file.GetBasicPropertiesAsync().ConfigureAwait(true)).Size;
            }
#pragma warning disable CA1031 // 크기를 모르면 읽으면서 잰다.
            catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
            {
            }

            result.Add(await ReadOneAsync(file.Name, file.TryGetLocalPath(), size, file.OpenReadAsync).ConfigureAwait(true));
        }

        return result;
    }

    /// <summary>파일 하나: 이름·크기로 먼저 거르고, 한도(<see cref="AiFileReader.ReadLimitBytes"/>)까지만 읽어 판정한다. 읽지 못하면 그 까닭을 돌려준다.</summary>
    public static async Task<AiFileReadResult> ReadOneAsync(string name, string? path, long? size, Func<Task<Stream>> open)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(open);
        if (size is { } known && AiFileReader.PreCheck(name, known) is { } early)
        {
            return new AiFileReadResult(null, early);
        }

        try
        {
            await using var stream = await open().ConfigureAwait(true);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, CancellationToken.None).ConfigureAwait(true)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length >= AiFileReader.ReadLimitBytes)
                {
                    break; // 한도를 넘는 파일은 끝까지 읽지 않는다: 크기 판정이 거절한다
                }
            }

            return AiFileReader.Read(name, path, buffer.ToArray(), size is { } s ? Math.Max(s, buffer.Length) : buffer.Length);
        }
#pragma warning disable CA1031 // 파일 하나를 못 읽어도 나머지 첨부는 계속한다.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
#pragma warning restore CA1031
        {
            return new AiFileReadResult(null, AiFileText.F(AiFileText.Unreadable, name));
        }
    }
}
