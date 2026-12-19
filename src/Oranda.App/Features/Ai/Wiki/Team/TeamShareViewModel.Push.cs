using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>「팀에 올리기」 창의 「올리고 머지 요청 열기」: 기록·push 뒤 머지 요청을 열고 올림 표시를 마친다.</summary>
public sealed partial class TeamShareViewModel
{
    private bool CanPush() => !IsBusy && !Pushed && !_closed && Plan is { CanPush: true };

    /// <summary>「올리고 머지 요청 열기」: 기록·push 뒤 머지 요청 주소를 열고 창을 닫는다. 실패면 까닭을 보이고 창을 남겨 다시 올릴 수 있다.</summary>
    [RelayCommand(CanExecute = nameof(CanPush))]
    private async Task PushAsync()
    {
        if (_pushing || IsBusy || Pushed || Plan is not { CanPush: true } plan)
        {
            return; // 이미 올리는 중(같은 명령을 겹쳐 불렀다)
        }

        Notice = string.Empty;
        _pushing = true;
        IsBusy = true;
        Status = TeamShareLabels.Pushing;
        TeamShareResult result;
        try
        {
            // 원격에 올리는 중에는 창을 닫아도 멈추지 않는다(반쯤 올린 채 남기지 않는다).
            result = await _actions.PushAsync(plan, _area, _author, CancellationToken.None).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 어떤 실패도 창을 남겨 다시 올릴 수 있게 한다(토큰을 쓰지 않으므로 취소 예외도 뜻밖의 실패다).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            result = new TeamShareResult(false, WikiText.F(TeamText.PushFailed, TeamShareNames.ScrubText(ex.Message)), null);
        }
        finally
        {
            _pushing = false;
            IsBusy = false;
            Status = string.Empty;
        }

        if (!result.Ok)
        {
            if (_closed)
            {
                Notify?.Invoke(result.Message, true);
                CancelInBackground(plan);
                return;
            }

            ShowNotice(result.Message, error: true);
            return;
        }

        Pushed = true;
        Plan = null; // 서비스가 worktree 를 지웠다: 닫을 때 다시 지우지 않는다
        var url = result.MergeRequestUrl;
        var opened = url is not null && OpenUrl(url);
        var text = opened ? result.Message
            : url is not null ? WikiText.F(TeamShareWindowText.UrlNotOpened, url) // 열지 못한 주소는 복사할 수 있게 창에 남긴다
            : WikiText.F(TeamShareWindowText.NoUrl, plan.Branch);
        var marking = result.Marking;
        if (marking is not null && !marking.IsCompleted)
        {
            await Task.WhenAny(marking, Task.Delay(MarkGrace)).ConfigureAwait(true);
        }

        if (marking is null || marking.IsCompleted)
        {
            var mark = marking is null ? null : await marking.ConfigureAwait(true);
            var extra = MarkText(mark);
            var failed = mark is { Ok: false };
            if (extra is not null)
            {
                text += "\n" + extra;
            }

            ShowNotice(text, error: failed);
            Notify?.Invoke(text, failed);
            if (AfterPush is { } after)
            {
                AfterPushTask = AfterPushQuietlyAsync(after);
            }
        }
        else
        {
            // 정리(AI)가 업무 잠금을 쥐고 있다: 올림은 끝났다고 먼저 알리고, 표시는 끝나면 알린 뒤 목록을 새로 고친다.
            text += "\n" + WikiText.L(TeamText.MarkPending);
            ShowNotice(text, error: false);
            Notify?.Invoke(text, false);
            AfterPushTask = FinishMarkingAsync(marking);
        }

        if (!_closed && (opened || url is null))
        {
            Close?.Invoke();
        }
    }

    /// <summary>올림 표시 결과의 덧붙일 글: 실패면 까닭, 기록만 못 남겼으면 안내, 그 밖에는 null.</summary>
    private static string? MarkText(WikiFileOutcome? mark) =>
        mark is null ? null : !mark.Ok ? mark.Message : string.IsNullOrEmpty(mark.Note) ? null : mark.Note;

    /// <summary>기다리던 올림 표시가 끝나면 알리고(창이 열려 있으면 안내에도 붙인다) 내 위키 쿼리 목록을 새로 고친다.</summary>
    private async Task FinishMarkingAsync(Task<WikiFileOutcome> marking)
    {
        var mark = await marking.ConfigureAwait(true); // 서비스는 던지지 않는다
        var text = MarkText(mark) ?? WikiText.L(TeamText.MarkDone);
        Notify?.Invoke(text, !mark.Ok);
        if (!_closed)
        {
            ShowNotice(Notice + "\n" + text, error: NoticeIsError || !mark.Ok);
        }

        if (AfterPush is { } after)
        {
            await AfterPushQuietlyAsync(after).ConfigureAwait(true);
        }
    }

    private static async Task AfterPushQuietlyAsync(Func<Task> after)
    {
        try
        {
            await after().ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 올린 뒤 목록 새로 고침: 실패해도 올림은 끝났다. 기록만 남긴다.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            System.Diagnostics.Trace.TraceWarning("팀에 올린 뒤 내 위키 쿼리 목록을 새로 고치지 못했습니다: {0}", ex.GetType().Name);
        }
    }
}
