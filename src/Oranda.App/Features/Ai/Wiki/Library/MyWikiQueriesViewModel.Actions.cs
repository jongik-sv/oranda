using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Library;

/// <summary>「내 위키 쿼리」 창의 단추: 새로 고침·열기·검토 완료·지우기·옮기기·다시 정리·폴더 열기·자동 등록·팀에 올리기·반영 확인.</summary>
public sealed partial class MyWikiQueriesViewModel
{
    // ---- 단추 ----

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        if (await Reload().ConfigureAwait(true) && !_missingNotice) StatusText = WikiText.L(LibraryText.Refreshed);
    }

    private bool CanRefresh() => !IsBusy && !IsLoading;

    [RelayCommand(CanExecute = nameof(CanOpenInEditor))]
    private void OpenInEditor()
    {
        if (SelectedQuery is not { Document: { } doc } || OpenSql is not { } open) return;
        StatusText = open(doc.Question, doc.Sql)
            ? WikiText.F(LibraryText.Opened, doc.Question)
            : WikiText.F(LibraryText.OpenFailed, doc.Question);
    }

    private bool CanOpenInEditor() => OpenSql is not null && SelectedQuery is { IsReadable: true };

    [RelayCommand(CanExecute = nameof(CanMarkReviewed))]
    private Task MarkReviewedAsync() => RunAsync(async (area, ct) =>
    {
        var row = SelectedQuery!;
        var outcome = await _service.MarkReviewedAsync(area, row.RelativePath, _author, ct).ConfigureAwait(true);
        StatusText = outcome.Ok ? Noted(WikiText.F(LibraryText.Reviewed, row.Question), outcome.Note) : WikiText.L(outcome.Message);
    });

    private bool CanMarkReviewed() => CanChange && SelectedQuery is { IsPending: true };

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private Task DeleteAsync() => RunAsync(async (area, ct) =>
    {
        var row = SelectedQuery!;
        if (Confirm is not { } confirm || !await confirm(WikiText.F(LibraryText.ConfirmDelete, row.Question)).ConfigureAwait(true))
        {
            return;
        }

        var outcome = await _service.DeleteAsync(area, row.RelativePath, _author, ct).ConfigureAwait(true);
        StatusText = outcome.Ok ? Noted(WikiText.F(LibraryText.Deleted, row.Question), outcome.Note) : WikiText.L(outcome.Message);
    });

    private bool CanDelete() => CanChange && SelectedQuery is not null;

    [RelayCommand(CanExecute = nameof(CanMove))]
    private Task MoveAsync(MyWikiAreaChoice? target) => RunAsync(async (area, ct) =>
    {
        if (target is null) return;
        var row = SelectedQuery!;
        var result = await _service.MoveAsync(area, target.Area, row.RelativePath, _author, ct).ConfigureAwait(true);
        StatusText = result.NewRelativePath is not null && result.Ok
            ? Noted(WikiText.F(LibraryText.Moved, target.Area.Name, row.Question), result.Note)
            : WikiText.L(result.Message);
    });

    /// <summary>성공 글 뒤에 기록 안내(git 없음 등)를 정보로 붙인다. 안내가 없으면 그대로.</summary>
    private static string Noted(string done, string? note) => string.IsNullOrEmpty(note) ? done : done + " · " + note;

    private bool CanMove(MyWikiAreaChoice? target) => CanChange && SelectedQuery is { IsReadable: true } && (target is null ? MoveTargets.Count > 0 : target.Area.Id != ReadyArea?.Id);

    [RelayCommand(CanExecute = nameof(CanReIngest))]
    private async Task ReIngestAsync()
    {
        if (ReadyArea is not { } area || ReIngest is not { } reIngest) return;
        var paths = IngestPaths();
        if (paths.Count == 0) return;
        IsIngesting = true;
        StatusText = WikiText.L(RegisterText.Ingesting);
        WikiIngestOutcome outcome;
        try
        {
            outcome = await reIngest(area, paths, new UiProgress(this), CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            outcome = new WikiIngestOutcome(WikiIngestState.Failed, ex.Message);
        }
        finally
        {
            IsIngesting = false;
        }

        var text = IngestText(outcome);
        if (_closing.IsCancellationRequested)
        {
            NotifyClosed?.Invoke(text, outcome.State == WikiIngestState.Failed);
            return;
        }

        StatusText = text;
        await Reload().ConfigureAwait(true);
    }

    private bool CanReIngest() => ReIngest is not null && !IsBusy && !IsIngesting && !IsLoading && ReadyArea is not null && IngestPaths().Count > 0;

    /// <summary>다시 정리할 쿼리: 체크한 쿼리가 있으면 그것, 없으면 고른 쿼리(읽을 수 있는 것만).</summary>
    private List<string> IngestPaths()
    {
        var checkedRows = _allRows.Where(r => r.IsChecked).Select(r => r.RelativePath).ToList();
        if (checkedRows.Count > 0) return checkedRows;
        return SelectedQuery is { IsReadable: true } row ? [row.RelativePath] : [];
    }

    private static string IngestText(WikiIngestOutcome outcome) => outcome.State switch
    {
        WikiIngestState.Running => WikiText.L(RegisterText.Ingesting),
        WikiIngestState.Done => WikiText.L(RegisterText.IngestDone),
        WikiIngestState.Failed => WikiText.F(RegisterText.IngestFailed, outcome.Message),
        _ => outcome.Message,
    };

    /// <summary>진행 알림을 화면 스레드에서 상태줄에 쓴다. 정리가 끝난 뒤 늦게 온 알림은 버린다.</summary>
    private sealed class UiProgress(MyWikiQueriesViewModel owner) : IProgress<WikiIngestOutcome>
    {
        public void Report(WikiIngestOutcome value)
        {
            if (value.State != WikiIngestState.Running) return; // 끝 결과는 돌려받은 값으로 쓴다
            if (Dispatcher.UIThread.CheckAccess()) Apply();
            else Dispatcher.UIThread.Post(Apply);

            void Apply()
            {
                if (owner.IsIngesting) owner.StatusText = WikiText.L(RegisterText.Ingesting);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenFolder))]
    private void OpenFolder()
    {
        if (ReadyArea is not { } area || OpenPath is not { } open) return;
        var folder = SelectedQuery is { } row
            ? Path.GetDirectoryName(Path.Combine(area.SqlFolder, row.RelativePath.Replace('/', Path.DirectorySeparatorChar)))!
            : area.SqlFolder;
        if (!open(folder)) StatusText = WikiText.F(LibraryText.OpenFailed, folder);
    }

    private bool CanOpenFolder() => !IsLoading && ReadyArea is not null; // 첫 읽기 전에는 업무 폴더가 있는지 모른다

    [RelayCommand(CanExecute = nameof(CanAutoRegister))]
    private Task AutoRegisterAsync() => OpenAutoRegister?.Invoke() ?? Task.CompletedTask;

    private bool CanAutoRegister() => OpenAutoRegister is not null && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanShare))]
    private Task ShareAsync() => RunAsync(async (area, _) =>
    {
        var picked = _allRows.Where(r => r.IsChecked && r.CanCheck).Select(r => r.Item).ToList();
        if (picked.Count == 0 || ShareToTeam is not { } share) return;
        await share(picked, area).ConfigureAwait(true);
    });

    private bool CanShare() => ShareToTeam is not null && CheckedCount > 0 && CanChange;

    [RelayCommand(CanExecute = nameof(CanRefreshMerged))]
    private Task RefreshMergedAsync() => RunAsync(async (area, ct) =>
    {
        if (RefreshMerged is not { } refresh) return;
        StatusText = WikiText.L(LibraryText.CheckingMerged);
        var check = await refresh(area, ct).ConfigureAwait(true);
        StatusText = Noted(WikiText.F(LibraryText.MergedChecked, check.Changed), check.Note);
    });

    private bool CanRefreshMerged() => RefreshMerged is not null && CanChange;

    /// <summary>파일을 바꾸는 일 하나: 그동안 단추를 끄고, 끝나면 목록을 다시 읽는다. 실패 글은 상태줄에.</summary>
    private async Task RunAsync(Func<SqlWikiArea, CancellationToken, Task> work)
    {
        if (IsBusy || ReadyArea is not { } area) return;
        IsBusy = true;
        try
        {
            await work(area, _closing.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }

        if (!_closing.IsCancellationRequested) await Reload().ConfigureAwait(true);
    }
}
