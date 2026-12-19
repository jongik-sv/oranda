using System;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.Input;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>대화 창의 첨부: 이미지·파일 붙이기와 빼기, 취소한 이어 말하기 되돌리기.</summary>
public sealed partial class AiChatViewModel
{
    private void OnAttachmentsChanged()
    {
        OnPropertyChanged(nameof(HasAttachments));
        OnPropertyChanged(nameof(HasFileAttachments));
        OnPropertyChanged(nameof(CanPick));
        OnPropertyChanged(nameof(CanAttach));
        OnPropertyChanged(nameof(CanPick));
        OnPropertyChanged(nameof(FooterText));
        SendCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// 이미지 바이트를 정규화해 붙인다(디코딩은 백그라운드). 입구가 닫혔거나 5장을 넘기거나 읽지 못한 것은 붙이지 않고 <see cref="AttachNotice"/> 에 이유를 남긴다.
    /// 붙인 장수를 돌려준다.
    /// </summary>
    public async Task<int> AddImagesAsync(IEnumerable<byte[]> blobs)
    {
        ArgumentNullException.ThrowIfNull(blobs);
        AttachNotice = null;
        if (!CanType)
        {
            return 0;
        }

        if (ImagesBlockedReason is { } blocked)
        {
            AttachNotice = blocked;
            return 0;
        }

        var added = 0;
        var notices = new List<string>();
        foreach (var blob in blobs)
        {
            if (Attachments.Count >= AiImageNormalizer.MaxCount)
            {
                notices.Add(string.Create(CultureInfo.CurrentCulture, $"이미지는 한 번에 {AiImageNormalizer.MaxCount}장까지 붙일 수 있습니다."));
                break;
            }

            var result = await Task.Run(() => AiImageNormalizer.Normalize(blob)).ConfigureAwait(true);

            // 디코딩하는 사이 다른 입구(붙여 넣기·끌어 놓기)가 장수를 채우거나 보내기가 눌렸을 수 있다: 붙이기 직전에 다시 확인한다.
            if (!CanType)
            {
                notices.Add("이어 말하는 중이라 이미지를 붙이지 못했습니다. 끝난 뒤 다시 붙여 주세요.");
                break;
            }

            if (Attachments.Count >= AiImageNormalizer.MaxCount)
            {
                notices.Add(string.Create(CultureInfo.CurrentCulture, $"이미지는 한 번에 {AiImageNormalizer.MaxCount}장까지 붙일 수 있습니다."));
                break;
            }

            if (result.Image is { } image)
            {
                Attachments.Add(new ChatImage(image));
                added++;
            }
            else
            {
                notices.Add(result.Error ?? "이미지를 붙이지 못했습니다.");
            }
        }

        OnAttachmentsChanged();
        AttachNotice = notices.Count == 0 ? null : string.Join(' ', notices.Distinct());
        return added;
    }

    /// <summary>
    /// 파일을 붙인다(사용자 요청 2026-12-11). 읽은 결과(<see cref="AiFileReader.Read"/>)를 받아, 입력이 닫혔거나 5개를 넘기거나 글 파일 합이 2 MB 를 넘거나
    /// 같은 경로를 이미 붙였거나 읽지 못한 것은 붙이지 않고 <see cref="AttachNotice"/> 에 이유를 남긴다. 붙인 개수를 돌려준다.
    /// </summary>
    public int AddFiles(IEnumerable<AiFileReadResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        AttachNotice = null;
        if (!CanType)
        {
            AttachNotice = AiFileText.L(AiFileText.Busy);
            return 0;
        }

        var added = 0;
        var notices = new List<string>();
        foreach (var result in results)
        {
            if (result.File is not { } file)
            {
                notices.Add(result.Error ?? AiFileText.F(AiFileText.Unreadable, string.Empty));
                continue;
            }

            if (FileAttachments.Count >= AiFileReader.MaxCount)
            {
                notices.Add(AiFileText.F(AiFileText.TooMany, AiFileReader.MaxCount));
                break;
            }

            if (FileAttachments.Any(f => f.FullPath == file.FullPath && f.Attachment.SizeBytes == file.Attachment.SizeBytes && file.FullPath != file.Name))
            {
                continue; // 같은 파일을 두 번 붙이지 않는다
            }

            if (FileAttachments.Sum(f => f.TextBytes) + file.TextBytes > AiFileReader.MaxTotalTextBytes)
            {
                notices.Add(AiFileText.F(AiFileText.TotalTooLarge, file.Name));
                continue;
            }

            FileAttachments.Add(file);
            added++;
        }

        OnAttachmentsChanged();
        AttachNotice = notices.Count == 0 ? null : string.Join(' ', notices.Distinct());
        return added;
    }

    [RelayCommand]
    private void RemoveFile(ChatFile? file)
    {
        if (file is not null && FileAttachments.Remove(file))
        {
            AttachNotice = null;
        }
    }

    [RelayCommand]
    private void RemoveAttachment(ChatImage? image)
    {
        if (image is not null && Attachments.Remove(image))
        {
            AttachNotice = null;
        }
    }

    /// <summary>
    /// 취소한 이어 말하기를 입력칸으로 되돌린다: 글은 입력칸이 비어 있으면 그대로, 그 사이 새 글이 있으면 원래 글을 앞에 두고 줄을 바꿔 잇는다(어느 쪽도 잃지 않는다).
    /// 이미지는 앞쪽에 다시 붙이고, 장수 상한 때문에 못 붙인 것이 있으면 <see cref="AttachNotice"/> 로 알린다.
    /// </summary>
    public void RestoreFollowUp(ChatFollowUp followUp)
    {
        ArgumentNullException.ThrowIfNull(followUp);
        if (followUp.Text.Length > 0 && !followUp.IsFromSurface) // 화면에서 누른 것은 그 화면에 값이 그대로 있다: 다시 누르면 된다
        {
            Draft = string.IsNullOrWhiteSpace(Draft) ? followUp.Text : followUp.Text + Environment.NewLine + Draft;
        }

        var pending = followUp.Images.Where(i => !Attachments.Contains(i)).ToList();
        var room = RemainingSlots;
        foreach (var (image, index) in pending.Take(room).Select((i, n) => (i, n)))
        {
            Attachments.Insert(index, image);
        }

        if (pending.Count > room)
        {
            AttachNotice = string.Create(CultureInfo.CurrentCulture, $"이미지는 한 번에 {AiImageNormalizer.MaxCount}장까지 붙일 수 있어 일부를 되돌리지 못했습니다.");
        }

        var files = followUp.Files.Where(f => !FileAttachments.Contains(f)).ToList();
        var fileRoom = RemainingFileSlots;
        foreach (var (file, index) in files.Take(fileRoom).Select((f, n) => (f, n)))
        {
            FileAttachments.Insert(index, file);
        }

        if (files.Count > fileRoom)
        {
            AttachNotice = AiFileText.F(AiFileText.RestoreOverflow, AiFileReader.MaxCount);
        }

        OnAttachmentsChanged();
    }
}
