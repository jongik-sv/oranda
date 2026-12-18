using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Library;

/// <summary>「내 위키 쿼리」 창의 다시 생성: 고른 쿼리나 검토 대기 쿼리의 질문·설명·개념을 AI 가 새로 쓴다.</summary>
public sealed partial class MyWikiQueriesViewModel
{
    // ---- 다시 생성 ----

    private CancellationTokenSource? _regenerating;

    /// <summary>체크한 쿼리(없으면 고른 쿼리) 가운데 다시 생성할 수 있는 것.</summary>
    private List<MyWikiQueryRow> RegenerateTargets()
    {
        var picked = _allRows.Where(r => r.IsChecked).ToList();
        return [.. (picked.Count > 0 ? picked : SelectedQuery is { } row ? [row] : []).Where(r => WikiRegisterFlow.CanRegenerate(r.Document))];
    }

    /// <summary>
    /// 한꺼번에 다시 생성할 때 건너뛰는 짧은 쿼리의 코드 줄 상한(<see cref="SqlCodeLines.ShortMax"/>, 사용자 결정 2026-12-17·18: 자동 등록과 같다).
    /// 고른 쿼리를 다시 생성하는 것은 막지 않는다. 시험은 0 으로 둬 짧은 SQL 로도 확인한다.
    /// </summary>
    internal int ShortMax { get; set; } = SqlCodeLines.ShortMax;

    /// <summary>지금 목록에 보이는(찾기·모듈·상태로 거른) 「검토 대기」 쿼리 가운데 짧은 쿼리(코드 <see cref="ShortMax"/> 줄 이하)를 뺀 것.</summary>
    private List<MyWikiQueryRow> PendingTargets() => [.. Queries.Where(r => r.IsPending && !IsShort(r))];

    /// <summary>목록의 검토 대기 가운데 짧아서 한꺼번에 다시 생성하지 않는 쿼리 수.</summary>
    private int ShortPendingCount() => Queries.Count(r => r.IsPending && IsShort(r));

    private bool IsShort(MyWikiQueryRow row) => row.Document is { } doc && SqlCodeLines.Count(doc.Sql) <= ShortMax;

    /// <summary>한꺼번에 다시 생성할 때 빼는 짧은 쿼리 안내. 없으면 빈 글.</summary>
    public string RegenerateShortText => ShortPendingCount() is var count and > 0 ? WikiText.F(LibraryText.RegenerateShortSkipped, ShortMax, count) : string.Empty;

    public bool HasRegenerateShortText => RegenerateShortText.Length > 0;

    public string RegenerateSelectedText => WikiText.F(LibraryText.RegenerateSelected, RegenerateTargets().Count);

    public string RegeneratePendingText => WikiText.F(LibraryText.RegeneratePending, PendingTargets().Count);

    /// <summary>「다시 생성…」 의 고르기를 열 수 있다.</summary>
    public bool CanOpenRegenerate => Regenerate is not null && CanChange && (RegenerateTargets().Count > 0 || PendingTargets().Count > 0);

    private bool CanRegenerateSelected() => Regenerate is not null && CanChange && Model.IsValid && RegenerateTargets().Count > 0;

    private bool CanRegeneratePending() => Regenerate is not null && CanChange && Model.IsValid && PendingTargets().Count > 0;

    [RelayCommand(CanExecute = nameof(CanRegenerateSelected))]
    private Task RegenerateSelectedAsync() => RegenerateAsync(RegenerateTargets());

    [RelayCommand(CanExecute = nameof(CanRegeneratePending))]
    private Task RegeneratePendingAsync() => RegenerateAsync(PendingTargets());

    /// <summary>다시 생성을 멈춘다: 처리 중인 쿼리는 그대로 두고, 이미 쓴 것은 정리한 뒤 멈춘다.</summary>
    [RelayCommand(CanExecute = nameof(IsRegenerating))]
    private void StopRegenerate() => _regenerating?.Cancel();

    /// <summary>다시 생성하는 중(「멈추기」 를 보인다).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopRegenerateCommand))]
    private bool _isRegenerating;

    /// <summary>고른 줄·목록·바쁨이 바뀌면 다시 생성 단추의 글과 켜짐을 다시 살핀다.</summary>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(SelectedQuery) or nameof(Queries) or nameof(IsLoading) or nameof(IsBusy) or nameof(IsIngesting))
        {
            NotifyRegenerate();
        }
    }

    private void NotifyRegenerate()
    {
        OnPropertyChanged(nameof(RegenerateSelectedText));
        OnPropertyChanged(nameof(RegeneratePendingText));
        OnPropertyChanged(nameof(RegenerateShortText));
        OnPropertyChanged(nameof(HasRegenerateShortText));
        OnPropertyChanged(nameof(CanOpenRegenerate));
        RegenerateSelectedCommand.NotifyCanExecuteChanged();
        RegeneratePendingCommand.NotifyCanExecuteChanged();
    }

    private async Task RegenerateAsync(List<MyWikiQueryRow> rows)
    {
        if (rows.Count == 0 || ReadyArea is not { } area || Regenerate is not { } regenerate)
        {
            return;
        }

        if (rows.Count(r => r.IsPersonal) is var reviewed and > 0
            && (Confirm is not { } confirm || !await confirm(WikiText.F(LibraryText.ConfirmRegenerate, reviewed)).ConfigureAwait(true)))
        {
            return;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token); // 창을 닫으면 멈춘다
        _regenerating = stop;
        IsIngesting = true;
        IsRegenerating = true;
        WikiRegenerateOutcome outcome;
        try
        {
            await Model.SaveAsync(CancellationToken.None).ConfigureAwait(true);
            outcome = await regenerate(area, [.. rows.Select(r => r.RelativePath)], new StepProgress(this), stop.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            outcome = new WikiRegenerateOutcome(0, 0, null) { Stopped = true };
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            outcome = new WikiRegenerateOutcome(0, 0, ex.Message);
        }
        finally
        {
            _regenerating = null;
            IsRegenerating = false;
            IsIngesting = false;
        }

        var text = RegenerateText(outcome);
        if (_closing.IsCancellationRequested)
        {
            NotifyClosed?.Invoke(text, outcome.Failed > 0);
            return;
        }

        StatusText = text;
        await Reload().ConfigureAwait(true);
    }

    private static string RegenerateText(WikiRegenerateOutcome outcome) => string.Join(" · ", new[]
    {
        outcome.Stopped ? WikiText.L(LibraryText.RegenerateStopped) : null,
        outcome.Done + outcome.Failed > 0 || outcome.Note is null ? WikiText.F(LibraryText.RegenerateDone, outcome.Done, outcome.Failed) : null,
        outcome.Left > 0 ? WikiText.F(RegisterText.ValuesLeft, outcome.Left) : null,
        outcome.Note,
    }.Where(t => !string.IsNullOrEmpty(t)));

    /// <summary>다시 생성의 진행을 화면 스레드에서 상태줄에 쓴다. 끝난 뒤 늦게 온 것은 버린다.</summary>
    private sealed class StepProgress(MyWikiQueriesViewModel owner) : IProgress<WikiRegenerateStep>
    {
        public void Report(WikiRegenerateStep value)
        {
            if (Dispatcher.UIThread.CheckAccess()) Apply();
            else Dispatcher.UIThread.Post(Apply);

            void Apply()
            {
                if (owner.IsRegenerating)
                {
                    owner.StatusText = WikiText.F(value.Ingesting ? LibraryText.RegenerateTidying : LibraryText.Regenerating, value.Current, value.Total);
                }
            }
        }
    }
}
