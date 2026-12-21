using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using Oranda.App.Features.Localization;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Controls;
using Oranda.Core.Ai.Schemas;

namespace Oranda.App.Features.Ai.Assistant.Run;

/// <summary>저장 카드가 사람에게 파일(또는 폴더)을 고르게 하는 곳. 시험이 바꾼다.</summary>
internal interface IAssistantSavePicker
{
    /// <summary>
    /// 저장할 파일을 고르게 한다. 고르지 않으면 null. 이미 있는 파일을 골랐다면 사람이 대화상자에서 바꾸기를 확인한 것이다.
    /// </summary>
    /// <param name="suggestedName">확장자를 붙인 제안 이름.</param>
    /// <param name="format">도구 형식(<see cref="AppToolValues.ExportFormats"/>).</param>
    Task<string?> PickFileAsync(string suggestedName, string format, CancellationToken ct);

    /// <summary>csv 로 모든 결과를 저장할 폴더를 고르게 한다. 고르지 않으면 null.</summary>
    Task<string?> PickFolderAsync(CancellationToken ct);
}

/// <summary>주 창 위의 운영체제 저장 대화상자.</summary>
internal sealed class AvaloniaAssistantSavePicker : IAssistantSavePicker
{
    public static AvaloniaAssistantSavePicker Instance { get; } = new();

    public async Task<string?> PickFileAsync(string suggestedName, string format, CancellationToken ct)
    {
        if (DialogShell.MainWindow?.StorageProvider is not { } sp)
        {
            return null;
        }

        var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = UiText.Get("Shell.dialog.save", "저장"),
            SuggestedFileName = suggestedName,
            DefaultExtension = format,
            FileTypeChoices = [TypeOf(format), FilePickerFileTypes.All],
        }).ConfigureAwait(true);
        return SaveFileNames.CollapseDoubled(file?.TryGetLocalPath(), suggestedName, format);
    }

    public async Task<string?> PickFolderAsync(CancellationToken ct)
    {
        if (DialogShell.MainWindow?.StorageProvider is not { } sp)
        {
            return null;
        }

        var folders = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = UiText.Get("Shell.dialog.save", "저장"),
            AllowMultiple = false,
        }).ConfigureAwait(true);
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    private static FilePickerFileType TypeOf(string format) => format switch
    {
        AppToolValues.ExportFormats.Xlsx => new("Excel (*.xlsx)") { Patterns = ["*.xlsx"] },
        AppToolValues.ExportFormats.Csv => new("CSV (*.csv)") { Patterns = ["*.csv"] },
        _ => new("SQL (*.sql)") { Patterns = ["*.sql"] },
    };

    /// <summary>탭 제목에서 파일 이름으로 쓸 수 없는 글자를 빼고 확장자를 붙인다(「AI·」 머리는 뗀다).</summary>
    public static string SuggestedName(string title, string format)
    {
        var name = title.StartsWith("AI·", StringComparison.Ordinal) ? title[3..] : title;
        var invalid = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var clean = new string([.. name.Trim().Select(c => invalid.Contains(c) ? '_' : c)]).Trim('.', ' ');
        return (clean.Length == 0 ? "result" : clean) + "." + format;
    }
}
