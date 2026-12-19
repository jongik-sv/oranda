using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>SQL 위키 준비 창: 주 위키에서 모듈·업무 규칙 채우기.</summary>
public sealed partial class SqlWikiSetupViewModel
{
    // ---- 주 위키에서 채우기 --------------------------------------------------------------------------

    /// <summary>주 위키를 읽는 중.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FillHint), nameof(HasFillHint))]
    [NotifyCanExecuteChangedFor(nameof(FillFromMainCommand), nameof(CancelFillCommand))]
    private bool _isFilling;

    /// <summary>마지막 채우기의 결과 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FillHint), nameof(HasFillHint))]
    private string _fillStatus = string.Empty;

    /// <summary>단추 아래 글: 쓸 수 없는 까닭, 읽는 중, 마지막 결과 순.</summary>
    public string FillHint => _request.FillFromMain is null || _request.FillBlocked is not null ? _request.FillBlocked ?? string.Empty
        : SelectedMainWiki.Id is null ? WikiText.L(SetupText.FillNeedsMain)
        : IsFilling ? WikiText.L(SetupText.Filling)
        : FillStatus;

    public bool HasFillHint => FillHint.Length > 0;

    private bool CanFillFromMain() => !IsFilling && Result is null && _request is { FillFromMain: not null, FillBlocked: null } && SelectedMainWiki.Id is not null;

    /// <summary>
    /// 「주 위키에서 채우기」: 주 위키를 AI 로 읽어 모듈·업무 규칙을 채운다(접속이 없으면 DB 도). 적어 둔 글은 지우지 않고 없는 것만 뒤에 더한다.
    /// 질문 방식·시간 제한은 건드리지 않는다.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanFillFromMain))]
    private async Task FillFromMainAsync()
    {
        if (_request.FillFromMain is not { } fill || SelectedMainWiki.Id is not { } wiki)
        {
            return;
        }

        using var run = new CancellationTokenSource();
        _fill = run;
        IsFilling = true;
        FillStatus = string.Empty;
        try
        {
            var folders = _source is null ? [] : SqlSourceScan.Modules(_source.Files);
            var outcome = await fill(wiki, new SqlSetupInput(ResolveAreaName(), SplitModules(ModulesText), folders), run.Token).ConfigureAwait(true);
            if (!run.IsCancellationRequested)
            {
                FillStatus = outcome.Result is { } values ? Merge(values) : outcome.Error ?? string.Empty;
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
            // 멈췄거나 창을 닫았다
        }
        finally
        {
            _fill = null;
            IsFilling = false;
        }
    }

    private bool CanCancelFill() => IsFilling;

    [RelayCommand(CanExecute = nameof(CanCancelFill))]
    private void CancelFill() => _fill?.Cancel();

    /// <summary>창을 닫을 때: 뒤에서 돌던 폴더 찾기와 채우기를 멈춘다.</summary>
    public void StopWork()
    {
        _sourceScan?.Cancel();
        _sourceScan = null;
        _connectProbe?.Cancel();
        _fill?.Cancel();
    }

    /// <summary>받은 값 가운데 없는 것만 더하고 알릴 글을 돌려준다.</summary>
    private string Merge(SqlSetupResult values)
    {
        var modules = SplitModules(ModulesText);
        var newModules = values.Modules.Where(m => !modules.Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();
        if (newModules.Count > 0)
        {
            ModulesText = string.Join(", ", modules.Concat(newModules));
        }

        var newRules = values.Rules.Where(r => !Rules.Contains(r, StringComparison.Ordinal)).ToList();
        if (newRules.Count > 0)
        {
            var kept = Rules.TrimEnd();
            Rules = (kept.Length == 0 ? "" : kept + "\n") + string.Join('\n', newRules.Select(r => "- " + r));
        }

        if (!HasConnection && values.Db is { } db)
        {
            Db = db; // 접속이 있으면 그 접속의 DB 가 맞다
        }

        return newModules.Count + newRules.Count == 0 ? WikiText.L(SetupText.FillNothing) : WikiText.F(SetupText.FillDone, newModules.Count, newRules.Count);
    }
}
