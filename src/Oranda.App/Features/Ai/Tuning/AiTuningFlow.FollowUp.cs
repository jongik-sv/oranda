using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Chat;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>이어 말하기: 확인·감사를 거쳐 앞 요청의 이어받기 id 로 다음 요청을 보낸다.</summary>
public sealed partial class AiTuningFlow
{
    /// <summary>글만 이어 말한다(<see cref="FollowUpAsync(ChatFollowUp, CancellationToken)"/> 의 이미지 없는 형태).</summary>
    public Task FollowUpAsync(string text, CancellationToken ct = default) => FollowUpAsync(new ChatFollowUp(text, []), ct);

    /// <summary>
    /// 앞 대화에 이어 말한다(<see cref="AiChatViewModel.ResumeId"/> 가 없으면 새 대화로 보낸다). 아무것도 보내지 않고 끝나면(보낼 곳이 바뀜·허용 수준 변경·확인 창 취소·
    /// 준비 중 예외 등) 입력칸이 이미 비워졌으므로 글과 첨부를 <see cref="AiChatViewModel.RestoreFollowUp"/> 으로 되돌린다. 요청을 시작한 뒤의 실패는 대화 줄이 남으므로 되돌리지 않는다.
    /// </summary>
    public async Task FollowUpAsync(ChatFollowUp followUp, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(followUp);
        if (!chat.IsTuning)
        {
            await GeneralFollowUpAsync(followUp, ct).ConfigureAwait(true); // 튜닝 없이 시작한 일반 대화
            return;
        }

        if (_preparing)
        {
            chat.AddAssistantText("앞서 보낸 이어 말하기를 준비하는 중입니다. 끝난 뒤 다시 보내세요.");
            chat.RestoreFollowUp(followUp); // 앞 이어 말하기가 확인·감사 중이다: 겹쳐 보내지 않는다
            return;
        }

        string? prompt;
        var conversation = chat.ConversationGeneration;
        var route = FollowUpRoute(); // 확인 창에 적는 받는 곳: 기다리는 사이 바뀌지 않았는지 보고, 실제 요청의 기대값도 이것으로 채운다
        _preparing = true;
        chat.IsBusy = true; // 준비하는 동안(확인 창·감사) 새 대화로 바뀌지 않게
        try
        {
            try
            {
                await OfferWikiForCommandRunAsync(followUp.Text, ct).ConfigureAwait(true); // 실행·저장 요청이면 위키로 가는 길을 한 번 알린다
                prompt = await PrepareFollowUpAsync(followUp, route, ct).ConfigureAwait(true);
            }
            catch
            {
                chat.RestoreFollowUp(followUp);
                throw;
            }
            finally
            {
                _preparing = false;
            }

            if (prompt is null)
            {
                chat.RestoreFollowUp(followUp);
                return;
            }

            if (conversation != chat.ConversationGeneration)
            {
                chat.RestoreFollowUp(followUp); // 준비하는 사이 대화가 바뀌었다: 옛 대화의 요청을 새 대화로 보내지 않는다
                return;
            }

            await RunAsync(prompt, chat.ResumeId, followUp.DisplayText, followUp.Images, ct, route).ConfigureAwait(true);
        }
        finally
        {
            chat.IsBusy = false;
        }
    }

    /// <summary>
    /// 명령·튜닝 대화에 이어 친 글을 보낼 곳. 사람이 친 글은 무엇을 물을지 모르므로 일반 대화 등급(작업 모델을 골랐으면 그 등급)으로 보낸다
    /// (사용자 문제 제보 2026-12-21: 「SQL 설명」 뒤의 「실행해서 엑셀로」 가 끝까지 가벼운 일 모델로 갔다).
    /// 등급만 다른 같은 Claude Code 일 때만 바꾼다: 다른 곳(프로필·다른 CLI)이면 앞 대화를 이어 갈 수 없으므로 시작할 때의 곳 그대로 둔다.
    /// 시작한 뒤 설정이 바뀌었으면 바꾸지 않고 둔다(아래 확인이 「보낼 곳이 바뀜」 을 알린다).
    /// </summary>
    private AiConversationTarget? FollowUpRoute()
    {
        if (_route is not { } started
            || CurrentTarget(TierFor(AiCommandTiers.General)) is not { } wanted
            || started.Tier == wanted.Tier
            || !started.IsSameClaudeCodeAs(wanted)
            || CurrentTarget(started.Tier) is not { } still
            || !started.IsSameAs(still))
        {
            return _route;
        }

        _route = wanted;
        return wanted;
    }

    /// <summary>이어 말하기를 보내도 되는지 확인하고(보낼 곳·허용 수준·가림·새 이미지 확인) 요청 글을 만든다. 보내면 안 되면 사유를 대화 창에 남기고 null.</summary>
    private async Task<string?> PrepareFollowUpAsync(ChatFollowUp followUp, AiConversationTarget? route, CancellationToken ct)
    {
        var generation = _generation;
        if (_context is null || _choice is null || IsRunning)
        {
            return null;
        }

        if (followUp.Images.Count > AiImageNormalizer.MaxCount)
        {
            chat.AddAssistantText(string.Create(CultureInfo.CurrentCulture, $"이미지는 한 번에 {AiImageNormalizer.MaxCount}장까지 보낼 수 있습니다."));
            return null;
        }

        // 파일 첨부는 일반 대화·위키만 받는다(사용자 요청 2026-12-11). 튜닝·AI 명령 대화는 결과 형식(구조 결과·제안)이 정해져 있어 받지 않고 되돌린다.
        if (followUp.Files.Count > 0)
        {
            chat.AddAssistantText(AiFileText.L(AiFileText.FeatureRefused));
            return null;
        }

        // 보낼 곳(프로필·주소·형식·모델)이 대화를 시작할 때와 다르면 앞 대화의 ResumeId 를 쓸 수 없고, 앞서 보낸 이미지가 경고 없이 새로운 곳으로 가면 안 된다.
        if (route is { } started && CurrentTarget(started.Tier) is { } now && !started.IsSameAs(now))
        {
            chat.AddAssistantText(ProfileChangedTextFor(now));
            return null;
        }

        // 기타 CLI 는 이미지를 받지 않는다. 입구를 닫아도 설정을 바꾸기 전에 붙인 첨부가 남을 수 있어 보내기 직전에 다시 막는다.
        if (AiTuningCustomCli.IsCustom(route) && followUp.Images.Count > 0)
        {
            chat.AddAssistantText(AiTuningCustomCli.ImagesText);
            return null;
        }

        if (refreshContext is not null)
        {
            var fresh = await refreshContext(_context, ct).ConfigureAwait(true);
            if (fresh is null || fresh.AccessLevel == AiAccessLevel.Off)
            {
                chat.AddAssistantText("이 접속의 AI 허용 수준이 바뀌어 이어 말할 수 없습니다. 「AI 튜닝」 으로 다시 시작하세요.");
                return null;
            }

            fresh = fresh with { LocalAi = _context.LocalAi }; // 보낼 곳이 시작 때와 같음을 위에서 확인했다

            // 이어 말하는 사이 접속이 운영으로 바뀌었는데 이 대화는 사전 없이 시작했다면, 앞서 보낸 글에 원래 값이 이미 실려 있다: 새로 시작하게 한다.
            if (_vault is null && maskRequired?.Invoke(fresh) == true)
            {
                chat.AddAssistantText("이 접속은 이제 리터럴 값을 가려서 보내야 해 이어 말할 수 없습니다. 「AI 튜닝」 으로 다시 시작하세요.");
                return null;
            }

            // 대화마다 고른 값을 이어 말하기에도 쓴다. 명령 대화는 접속의 지금 수준으로 되돌아온 값에 명령의 상한을 다시 건다(안 걸면 이어 말하기에서 벤치마크가 열린다).
            _context = fresh with { AllowRiskyFunctions = _choice!.RunRiskyFunctions, AccessLevel = Cap(Command, fresh.AccessLevel) };
        }

        // 기타 CLI 는 값을 가려 보낼 수 없다: 이어 말하는 사이 접속이 운영으로 바뀌었거나 가림 설정이 켜졌으면 보내지 않는다.
        if (AiTuningCustomCli.IsCustom(route) && MaskingRequiredFor(_context, _vault))
        {
            chat.AddAssistantText(AiTuningCustomCli.MaskingBlockedText);
            return null;
        }

        // 새 이미지를 보낼 때만(글만 보내는 이어 말하기·이미 보낸 이미지는 해당 없음): 가리는 대화면 확인을 거치고, 보낸다는 사실을 감사에 남긴다.
        if (followUp.Images.Count > 0
            && !await ConfirmAndAuditImagesAsync(followUp, route, _context, _vault is not null || maskRequired?.Invoke(_context) == true, ct).ConfigureAwait(true))
        {
            return null;
        }

        // 기다리는 동안(접속 새로 고침·확인 창·감사) 대화가 바뀌었거나 보낼 곳이 달라졌으면 확인한 곳과 다른 곳으로 나가지 않도록 접는다.
        if (generation != _generation || IsRunning || (route is { } confirmed && CurrentTarget(confirmed.Tier) is { } latest && !confirmed.IsSameAs(latest)))
        {
            chat.AddAssistantText(ProfileChangedTextFor(CurrentTarget(route?.Tier ?? AiTier.Main)));
            return null;
        }

        // 이어 말하기 글은 가리지 않고(사용자가 쓴 글) 자리표시를 그대로 쓰라는 안내만 덧붙인다.
        var text = followUp.Text.Length == 0 ? "Look at the attached image(s) and continue." : followUp.Text;
        var rules = Command is { } command ? CommandRules(command, JoinSyntax) : ResponseStyle + Environment.NewLine + KeepCommentsRule + Environment.NewLine + TuningJoinRule(JoinSyntax);
        return text + Environment.NewLine + Environment.NewLine + rules
            + (_vault is null ? string.Empty : Environment.NewLine + PlaceholderReminder(_vault));
    }

    /// <summary>
    /// 새 이미지의 확인(가리는 대화만)과 감사 기록. 보내도 되면 true. 확인 창을 취소하면 false 이고 아무것도 보내지 않으며 감사에도 남기지 않는다(보내지 않았으므로).
    /// 감사 기록 실패는 보내기를 막지 않는다(게이트의 감사와 같은 규칙).
    /// </summary>
    private async Task<bool> ConfirmAndAuditImagesAsync(ChatFollowUp followUp, AiConversationTarget? route, AiContext context, bool masking, CancellationToken ct)
    {
        var notice = new AiImageSendNotice(
            context.ConnectionName ?? string.Empty, context.Environment ?? Oranda.Core.Connection.ConnectionEnvironment.Development, route?.Label ?? "AI", route?.RecipientUrl,
            followUp.Images.Count, ChatImage.TotalBytes(followUp.Images), masking, context.AccessLevel);
        if (masking)
        {
            if (confirmImages is null)
            {
                chat.AddAssistantText(ImageConfirmMissingText);
                return false;
            }

            if (!await confirmImages(notice, ct).ConfigureAwait(true))
            {
                return false;
            }
        }

        if (auditImages is not null)
        {
            try
            {
                await auditImages(notice, ct).ConfigureAwait(true);
            }
#pragma warning disable CA1031 // 감사 저장 실패가 이어 말하기를 막지 않는다(저장소 계약). 시간 제한으로 취소된 것도 실패다: 호출 쪽이 취소한 것만 밖으로 낸다.
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
#pragma warning restore CA1031
            {
                chat.AddAssistantText("이미지를 보낸다는 기록을 감사 기록에 남기지 못했습니다.");
            }
        }

        return true;
    }
}
