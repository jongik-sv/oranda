using System;
using System.IO;
using CommunityToolkit.Mvvm.Input;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>대화 창의 명령: 보내기, 멈춤, 제안 다시 보기·보기.</summary>
public sealed partial class AiChatViewModel
{
    // 글이나 이미지 중 하나는 있어야 한다. 이미지를 붙인 뒤 지원하지 않는 프로필로 바뀌었으면 막는다(글만 보내려면 이미지를 뺀다).
    // 파일은 이미지 지원과 무관하다(글 파일은 프롬프트에 넣고, PDF 는 보낼 때 보낼 곳을 따로 본다).
    private bool CanSend() => CanType && (!string.IsNullOrWhiteSpace(Draft) || Attachments.Count > 0 || FileAttachments.Count > 0) && (Attachments.Count == 0 || ImagesAllowed);

    [RelayCommand(CanExecute = nameof(CanSend))]
    private void Send()
    {
        if (Owner is { } owner)
        {
            var mine = new ChatFollowUp(Draft.Trim(), [.. Attachments]) { Files = [.. FileAttachments] };
            Draft = string.Empty; // 취소되면 흐름이 RestoreFollowUp 으로 되돌린다
            Attachments.Clear();
            FileAttachments.Clear();
            AttachNotice = null;
            _ = SendToOwnerAsync(owner, mine);
            return;
        }

        if (FollowUpRequested is null)
        {
            AddAssistantText("AI 연결이 아직 준비되지 않아 보내지 못했습니다. 잠시 뒤 다시 보내세요."); // 입력을 비우지 않는다: 받는 쪽이 없으면 글이 사라진다
            return;
        }

        var followUp = new ChatFollowUp(Draft.Trim(), [.. Attachments]) { Files = [.. FileAttachments] };
        Draft = string.Empty; // 이벤트 전에 비운다. 취소되면 호출 쪽이 RestoreFollowUp 으로 되돌린다
        Attachments.Clear();
        FileAttachments.Clear();
        AttachNotice = null;
        FollowUpRequested?.Invoke(this, followUp);
    }

    /// <summary>
    /// 입력칸을 거치지 않고 이어 말하기 하나를 보내기와 같은 길로 넘긴다(대화를 가진 흐름 또는 <see cref="FollowUpRequested"/>).
    /// 진단 카드의 「시간 늘려 다시 보내기」 가 같은 질문을 다시 보낼 때 쓴다. 입력칸·첨부는 건드리지 않는다.
    /// </summary>
    internal void SubmitFollowUp(ChatFollowUp followUp)
    {
        ArgumentNullException.ThrowIfNull(followUp);
        if (Owner is { } owner)
        {
            _ = SendToOwnerAsync(owner, followUp);
            return;
        }

        if (FollowUpRequested is null)
        {
            AddAssistantText("AI 연결이 아직 준비되지 않아 보내지 못했습니다. 잠시 뒤 다시 보내세요.");
            return;
        }

        FollowUpRequested.Invoke(this, followUp);
    }

    /// <summary>대화를 가진 흐름에 이어 말하기를 넘긴다. 예외는 밖으로 내지 않고 대화 창에 고정 글로 알린다(이벤트 처리기와 같은 규칙).</summary>
    private async Task SendToOwnerAsync(IAiChatConversation owner, ChatFollowUp followUp)
    {
        try
        {
            await owner.FollowUpAsync(followUp, CancellationToken.None).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 보내기 단추 처리라 예외를 밖으로 내면 앱 전역 미처리 예외가 된다: 대화 창에 알린다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            System.Diagnostics.Trace.TraceError("이어 말하기 중 예외: {0}", AiErrorText.Redact(ex.GetType().Name + ": " + ex.Message));
            AddAssistantText("이어 말하는 중 오류가 났습니다. 자세한 원인은 로그에 남겼습니다.");
        }
    }

    private bool CanStop() => IsRunning || IsPreparing;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop()
    {
        _turnStopped = true;
        Owner?.CancelRun();
        StopRequested?.Invoke(this, EventArgs.Empty);
    }

    private bool CanReviewProposal(ChatProposalEntry? entry) => entry is { Applied: false, Reopen: not null } && !IsRunning && !IsReviewing;

    /// <summary>「다시 보기」: 제안 비교 창을 다시 연다. 받아들이면 카드를 「적용함」 으로 바꾼다. 실행 중에는 열지 않는다.</summary>
    [RelayCommand(CanExecute = nameof(CanReviewProposal))]
    private async Task ReviewProposalAsync(ChatProposalEntry? entry)
    {
        if (entry?.Reopen is not { } reopen)
        {
            return;
        }

        IsReviewing = true;
        try
        {
            if (await reopen().ConfigureAwait(true) == true && Entries.IndexOf(entry) is >= 0 and var i)
            {
                Entries[i] = entry with { Applied = true };
            }
        }
        finally
        {
            IsReviewing = false;
        }
    }

    private bool CanViewProposal(ChatProposalEntry? entry) => entry is { CanView: true } && !IsReviewing;

    /// <summary>「비교 보기」: 적용한 제안의 원본과 적용한 글을 비교 창으로 다시 본다(닫기만 있음).</summary>
    [RelayCommand(CanExecute = nameof(CanViewProposal))]
    private async Task ViewProposalAsync(ChatProposalEntry? entry)
    {
        if (entry?.View is not { } view)
        {
            return;
        }

        IsReviewing = true;
        try
        {
            await view().ConfigureAwait(true);
        }
        finally
        {
            IsReviewing = false;
        }
    }
}
