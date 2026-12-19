using System.IO;
using CommunityToolkit.Mvvm.Input;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>「팀에 올리기」 창의 「바뀐 파일 미리 보기」: 전용 worktree 에 바꾸고 검사·diff 를 보인다.</summary>
public sealed partial class TeamShareViewModel
{
    private bool CanPreview() =>
        !IsBusy && !Pushed && _target is not null && SelectedMethod is not null && _items.Count > 0 && !HasBranchError && !_closed;

    /// <summary>「바뀐 파일 미리 보기」: 전용 worktree 에 바꾸고 검사·diff 를 본다. UI 문맥에서 서비스를 바로 부른다(AI 맞춤 사용 확인 창).</summary>
    [RelayCommand(CanExecute = nameof(CanPreview))]
    private async Task PreviewAsync()
    {
        if (IsBusy || _closed || Pushed || _target is not { } target || SelectedMethod is not { } method)
        {
            return; // 이미 도는 중(같은 명령을 겹쳐 불렀다)
        }

        Invalidate();
        Notice = string.Empty;
        IsBusy = true;
        Status = WikiText.L(TeamShareWindowText.Preparing); // AI 맞춤이면 사용 확인 창이 먼저 뜬다: 받기는 Fetching 알림 뒤에

        // 앞선 미리 보기의 worktree·브랜치를 다 지운 뒤 준비한다(같은 이름을 두고 다투지 않게). 지우기는 던지지 않는다.
        await CancelTask.ConfigureAwait(true);
        var progress = new StageProgress(stage => Status = stage == TeamShareStage.Converting ? TeamShareLabels.Converting : WikiText.L(TeamShareWindowText.Fetching));
        TeamSharePlan plan;
        try
        {
            plan = await _actions.PrepareAsync(target with { Method = method.Method }, _area, _items, _author, Branch, progress, _lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return; // 창을 닫았다: 서비스가 worktree 를 지웠다
        }
#pragma warning disable CA1031 // 서비스는 뜻밖의 실패를 다시 던진다(worktree 는 지운 뒤): 창이 까닭을 보이고 다시 미리 볼 수 있게 한다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            ShowNotice(WikiText.F(TeamText.PrepareFailed, TeamShareNames.ScrubText(ex.Message)), error: true);
            return;
        }
        finally
        {
            IsBusy = false;
            Status = string.Empty;
        }

        if (_closed)
        {
            CancelInBackground(plan); // 준비가 끝나기 전에 창을 닫았다
            return;
        }

        ApplyPlan(plan);
    }

    private void ApplyPlan(TeamSharePlan plan)
    {
        Plan = plan;
        _applying = true;
        try
        {
            Branch = plan.Branch; // 겹치면 서비스가 -2… 를 붙였다
        }
        finally
        {
            _applying = false;
        }

        Checks.Clear();
        foreach (var check in plan.Checks)
        {
            Checks.Add(new TeamCheckRow(check.Level, Badge(check.Level), check.Message, QuestionOf(check.Source)));
        }

        OnPropertyChanged(nameof(HasChecks));
        ResetRows();
        ChangesHeader = WikiText.F(TeamShareWindowText.ChangesHeader, plan.Changes.Count);
        ChangesText = string.Join("\n", plan.Changes.Select(c => $"{c.Status}  {c.Path}"));
        Diff = plan.Diff;
        if (plan.Refusal is { Length: > 0 } refusal)
        {
            ShowNotice(refusal, error: true);
        }
    }

    private static string Badge(string level) => level switch
    {
        "ok" => TeamShareLabels.BadgeOk,
        "warn" => TeamShareLabels.BadgeWarn,
        _ => TeamShareLabels.BadgeError,
    };

    private string? QuestionOf(string? source) =>
        source is null ? null : _items.FirstOrDefault(i => string.Equals(i.RelativePath, source, StringComparison.Ordinal)) is { } item
            ? item.Document?.Question ?? item.RelativePath
            : source;
}
