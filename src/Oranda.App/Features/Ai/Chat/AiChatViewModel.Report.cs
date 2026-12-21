using System;
using System.IO;
using System.Security;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.Ai.Report;
using Oranda.App.Features.SqlEditor;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>대화 창의 「레포트 저장」: 튜닝 결과를 반영한 뒤 생긴 재료를 .md·.html 로 저장한다.</summary>
public sealed partial class AiChatViewModel
{
    /// <summary>레포트로 저장할 재료(튜닝 결과를 반영한 뒤에 생긴다). 새 대화를 열면 비운다.</summary>
    private AiTuningReportSource? _reportSource;

    private bool _isSavingReport;

    /// <summary>지금 저장할 레포트 재료(시험이 튜닝 흐름이 넘긴 내용을 확인하는 용도).</summary>
    internal AiTuningReportSource? ReportSource => _reportSource;

    /// <summary>저장 창을 띄우는 쪽. 기본은 편집기의 대화상자 모음이고 시험에서 가짜로 바꾼다.</summary>
    internal Func<IEditorDialogs> DialogsProvider { get; set; } = () => SqlEditorHost.Current.Dialogs;

    /// <summary>파일에 쓰는 동작(경로, 글). 시험에서 실패하는 쪽으로 바꾼다.</summary>
    internal Func<string, string, CancellationToken, Task> FileWriter { get; set; } =
        (path, text, ct) => File.WriteAllTextAsync(path, text, new UTF8Encoding(false), ct);

    /// <summary>튜닝 결과가 있는 대화이고 실행 중이 아니다: 「레포트 저장」 을 쓸 수 있다.</summary>
    public bool CanSaveReport => _reportSource is not null && !IsRunning && !_isSavingReport;

    /// <summary>튜닝 흐름이 결과를 반영한 뒤 레포트 재료를 넘긴다(가린 대화의 자리표시는 그대로).</summary>
    public void SetReportSource(AiTuningReportSource? source)
    {
        _reportSource = source;
        OnPropertyChanged(nameof(CanSaveReport));
        SaveReportCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// 「레포트 저장」: 형식(.md·.html)은 저장 창에서 고른 파일 확장자로 정한다. 저장하면 경로 한 줄을, 쓰지 못하면 사유 한 줄을 대화 창에 남긴다(예외는 밖으로 내지 않는다).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSaveReport))]
    private async Task SaveReportAsync()
    {
        if (_reportSource is not { } source)
        {
            return;
        }

        _isSavingReport = true;
        NotifySavingChanged();
        try
        {
            var suggested = AiTuningReportFiles.SuggestName(source.CreatedAt, AiTuningReportFormat.Html);
            var picked = await DialogsProvider().PickReportSaveFileAsync(suggested, CancellationToken.None).ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(picked))
            {
                return; // 취소
            }

            if (IsRunning)
            {
                AddAssistantText(AiTuningReportAssembler.FailedPrefix + "이어 말하는 중입니다. 끝난 뒤 다시 저장하세요."); // 저장 창이 떠 있는 사이 다른 경로로 시작된 차례
                return;
            }

            if (!AiTuningReportFiles.TryResolve(picked, out var format))
            {
                AddAssistantText(AiTuningReportAssembler.FailedPrefix + "파일 확장자는 .md 또는 .html 이어야 합니다.");
                return;
            }

            var path = picked;
            try
            {
                var input = AiTuningReportAssembler.Build(_reportSource ?? source, Title, Entries); // 저장 창이 떠 있는 사이 갱신된 재료를 쓴다
                await FileWriter(path, AiTuningReportBuilder.Build(input, format), CancellationToken.None).ConfigureAwait(true);
                AddAssistantText(AiTuningReportAssembler.SavedPrefix + path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
            {
                AddAssistantText(AiTuningReportAssembler.FailedPrefix + ex.Message);
            }
        }
        finally
        {
            _isSavingReport = false;
            NotifySavingChanged();
        }
    }

    private void NotifySavingChanged()
    {
        OnPropertyChanged(nameof(CanSaveReport));
        OnPropertyChanged(nameof(CanType));
        OnPropertyChanged(nameof(CanAttach));
        OnPropertyChanged(nameof(CanPick));
        OnPropertyChanged(nameof(WikiChipEnabled));
        OnPropertyChanged(nameof(ModelChipEnabled));
        SaveReportCommand.NotifyCanExecuteChanged();
        SendCommand.NotifyCanExecuteChanged();
        NewConversationCommand.NotifyCanExecuteChanged();
    }
}
