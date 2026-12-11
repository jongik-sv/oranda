using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Oranda.App.Features.SqlEditor;

namespace Oranda.App.Features.Ai.ProblemReport;

/// <summary>「문제 보고서 저장」 창(<see cref="ProblemReportViewModel"/>). 저장 경로는 이 창의 저장 창(zip)으로 고른다.</summary>
public partial class ProblemReportDialog : Window
{
    public ProblemReportDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ProblemReportViewModel model)
            {
                model.CloseRequested += (_, _) => Close();
                model.PickPath = PickZipPathAsync;
            }
        };
    }

    /// <summary><paramref name="owner"/> 위에 모달로 띄운다.</summary>
    public static async Task ShowAsync(Window owner, ProblemReportViewModel model)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(model);
        await new ProblemReportDialog { DataContext = model }.ShowDialog(owner).ConfigureAwait(true);
    }

    private async Task<string?> PickZipPathAsync(string suggestedName, CancellationToken ct)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = ProblemReportText.L(ProblemReportText.Title),
            SuggestedFileName = suggestedName,
            DefaultExtension = "zip",
            FileTypeChoices = [new FilePickerFileType(ProblemReportText.L(ProblemReportText.FileTypeName)) { Patterns = ["*.zip"] }],
        }).ConfigureAwait(true);
        return SaveFileNames.CollapseDoubled(file?.TryGetLocalPath(), suggestedName, "zip");
    }
}
