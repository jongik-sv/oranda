using System.Diagnostics;
using System.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using static Oranda.App.Features.Ai.ProblemReport.ProblemReportText;

namespace Oranda.App.Features.Ai.ProblemReport;

/// <summary>
/// 「문제 보고서 저장」 창: 넣을 부분(체크 상자, 기본 전부)·메모·report.md 미리보기(읽기 전용)·[저장…](zip)·[닫기]. 저장하면 「저장함 · 경로 [폴더 열기]」.
/// 재료(대화·위키 차례·로그·환경)는 창을 열 때 한 번 받아 둔다(저장하는 사이 대화가 바뀌어도 보고서는 연 때의 것이다).
/// </summary>
public sealed partial class ProblemReportViewModel : ObservableObject
{
    private readonly ProblemReportInput _input;

    [ObservableProperty]
    private bool _includeConversation = true;

    [ObservableProperty]
    private bool _includeWikiPrompts = true;

    [ObservableProperty]
    private bool _includeWikiTools = true;

    [ObservableProperty]
    private bool _includeAppLog = true;

    [ObservableProperty]
    private bool _includeEnvironment = true;

    [ObservableProperty]
    private string _memo = string.Empty;

    [ObservableProperty]
    private string _preview = string.Empty;

    /// <summary>저장한 zip 경로. 아직 저장하지 않았으면 null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaved), nameof(SavedText))]
    [NotifyCanExecuteChangedFor(nameof(OpenFolderCommand))]
    private string? _savedPath;

    /// <summary>저장하지 못한 사유 한 줄. 없으면 null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorText;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _isSaving;

    public ProblemReportViewModel(ProblemReportInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        _input = input;
        RefreshPreview();
    }

    /// <summary>저장할 경로를 고른다(제안 이름). 취소하면 null. 창이 연결한다.</summary>
    public Func<string, CancellationToken, Task<string?>> PickPath { get; set; } = (_, _) => Task.FromResult<string?>(null);

    /// <summary>zip 바이트를 파일에 쓴다. 시험이 바꾼다.</summary>
    public Func<string, byte[], CancellationToken, Task> WriteFile { get; set; } = File.WriteAllBytesAsync;

    /// <summary>폴더를 파일 관리자로 연다. 시험이 바꾼다.</summary>
    public Func<string, Task> OpenFolderAction { get; set; } = OpenFolderInShell;

    /// <summary>[닫기].</summary>
    public event EventHandler? CloseRequested;

    public bool HasSaved => SavedPath is not null;

    public bool HasError => ErrorText is not null;

    /// <summary>「저장함 · 경로」.</summary>
    public string SavedText => SavedPath is { } path ? F(Saved, path) : string.Empty;

    /// <summary>체크 상자로 고른 부분.</summary>
    public ProblemReportSections Sections =>
        (IncludeConversation ? ProblemReportSections.Conversation : 0)
        | (IncludeWikiPrompts ? ProblemReportSections.WikiPrompts : 0)
        | (IncludeWikiTools ? ProblemReportSections.WikiTools : 0)
        | (IncludeAppLog ? ProblemReportSections.AppLog : 0)
        | (IncludeEnvironment ? ProblemReportSections.Environment : 0);

    /// <summary>제안 파일 이름(<c>oranda-report-yyyyMMdd-HHmmss.zip</c>).</summary>
    public string SuggestedName => ProblemReportBuilder.SuggestName(_input.CreatedAt);

    /// <summary>지금 고른 부분·메모로 보고서를 만든다.</summary>
    public ProblemReportFiles Build() => ProblemReportBuilder.Build(_input with { Sections = Sections, Memo = Memo });

    partial void OnIncludeConversationChanged(bool value) => RefreshPreview();

    partial void OnIncludeWikiPromptsChanged(bool value) => RefreshPreview();

    partial void OnIncludeWikiToolsChanged(bool value) => RefreshPreview();

    partial void OnIncludeAppLogChanged(bool value) => RefreshPreview();

    partial void OnIncludeEnvironmentChanged(bool value) => RefreshPreview();

    partial void OnMemoChanged(string value) => RefreshPreview();

    private void RefreshPreview() => Preview = Build().ReportMd;

    private bool CanSave() => !IsSaving;

    /// <summary>[저장…]: 경로를 고르고 zip 을 쓴다. 쓰지 못하면 사유를 보인다(예외는 밖으로 내지 않는다).</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        IsSaving = true;
        try
        {
            var picked = await PickPath(SuggestedName, CancellationToken.None).ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(picked))
            {
                return; // 취소
            }

            var path = picked.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? picked : picked + ".zip";
            ErrorText = null;
            await WriteFile(path, Build().ToZipBytes(), CancellationToken.None).ConfigureAwait(true);
            SavedPath = path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            ErrorText = F(SaveFailed, ex.Message);
        }
        finally
        {
            IsSaving = false;
        }
    }

    private bool CanOpenFolder() => SavedPath is not null;

    [RelayCommand(CanExecute = nameof(CanOpenFolder))]
    private async Task OpenFolderAsync()
    {
        if (SavedPath is { } path && Path.GetDirectoryName(path) is { Length: > 0 } folder)
        {
            await OpenFolderAction(folder).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>파일 관리자로 폴더를 연다(.NET 셸 실행: Windows 탐색기·macOS open·리눅스 xdg-open).</summary>
    private static Task OpenFolderInShell(string folder)
    {
        try
        {
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Trace.TraceWarning("문제 보고서: 폴더를 열지 못했습니다: {0}", ex.Message);
        }

        return Task.CompletedTask;
    }
}
