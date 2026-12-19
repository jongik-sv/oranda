using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Shell;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Connection;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>가리는 대화의 글·이미지 확인 창과 이미지 전송 감사 기록.</summary>
public sealed partial class AiTuningLauncher
{
    /// <summary>가리는 일반 대화에서 입력한 글이 가려지지 않고 나간다는 확인 창. 주 창이 없으면 보내지 않는다.</summary>
    private async Task<bool> ConfirmTextAsync(AiImageSendNotice notice, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (ConfirmTextOverride is { } ask)
        {
            return await ask(notice, ct).ConfigureAwait(true);
        }

        return (services.GetService(typeof(ShellController)) as ShellController)?.MainWindow is { } owner
            && await AiTextWarningDialog.ShowAsync(owner, notice).ConfigureAwait(true);
    }

    /// <summary>가리는 대화에 새 이미지를 보내기 전 확인 창(시안 ChatWarning). 주 창이 없으면 보내지 않는다.</summary>
    private async Task<bool> ConfirmImagesAsync(AiImageSendNotice notice, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return (services.GetService(typeof(ShellController)) as ShellController)?.MainWindow is { } owner
            && await AiImageWarningDialog.ShowAsync(owner, notice).ConfigureAwait(true);
    }

    /// <summary>
    /// 새 이미지를 보낸다는 사실을 감사 기록에 남긴다. 합성 도구 이름 <see cref="ImageAuditTool"/> 로 장수·크기·받는 곳만 쓰고 이미지 내용은 쓰지 않는다
    /// (게이트 밖의 경로라 게이트가 쓰는 같은 저장소의 같은 행 형식을 따른다).
    /// </summary>
    private async Task AuditImagesAsync(AiImageSendNotice notice, CancellationToken ct)
    {
        if (services.GetService(typeof(IAgentAuditStore)) is not IAgentAuditStore store)
        {
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        await store.AppendAsync(BuildImageAuditEntry(notice, _profile, DateTimeOffset.UtcNow), timeout.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(true);
    }

    /// <summary>감사 기록에 합성 도구로 남기는 이름.</summary>
    public const string ImageAuditTool = "chat_image_send";

    /// <summary>
    /// 새 이미지 전송의 감사 행. <c>Arguments</c> 는 장수·바이트·받는 곳, <c>Reason</c> 은 가리는 대화에서 사용자가 확인 창을 거쳤음(<c>unmasked_images_confirmed</c>)을 뜻한다.
    /// 이미지 내용·API 키는 담지 않는다.
    /// </summary>
    public static AgentAuditEntry BuildImageAuditEntry(AiImageSendNotice notice, ConnectionProfile? connection, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(notice);
        return new AgentAuditEntry
        {
            OccurredAt = now,
            ProfileId = connection?.Id,
            ProfileName = notice.ConnectionName,
            Client = "oranda-chat",
            RunId = Guid.NewGuid().ToString("N"),
            Tool = ImageAuditTool,
            Arguments = string.Create(CultureInfo.InvariantCulture, $"images={notice.Count}; bytes={notice.TotalBytes}; to={notice.Recipient}"),
            AccessLevel = notice.AccessLevel,
            Verdict = AiToolJudgement.Allowed,
            Reason = notice.Masking ? "unmasked_images_confirmed" : null,
        };
    }
}
