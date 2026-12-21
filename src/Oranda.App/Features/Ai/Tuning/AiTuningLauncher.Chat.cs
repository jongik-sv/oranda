using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Oranda.App.Features.Ai.Agent;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Events;
using Oranda.Core.Features;
using Oranda.Core.Extensibility;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>대화 창 잇기: 이미지 입구·모델 이름·사용 불가 원인 표시와, 튜닝 없이 쓰는 일반 대화의 보내기.</summary>
public sealed partial class AiTuningLauncher
{
    /// <summary>
    /// 대화 창 모델을 AI 에 잇는다(창당 한 번, 되풀이해도 된다): 설정을 따르는 이미지 입구·모델 이름·사용 불가 원인 표시, 그리고 튜닝 없이 쓰는 일반 대화의 보내기.
    /// 대화 창이 처음 그려질 때 부른다 — 튜닝을 시작하지 않아도 입력칸이 처음부터 열려 있게.
    /// </summary>
    public void EnsureChat(AiChatViewModel chat)
    {
        ArgumentNullException.ThrowIfNull(chat);
        if (ReferenceEquals(_wiredChat, chat))
        {
            return;
        }

        _wiredChat = chat;
        chat.SettingsProvider = CurrentAiSettings; // 이미지 입구·모델 이름이 지금 설정의 활성 프로필을 따른다
        chat.UnavailableProvider = UnavailableReason;
        if (services.GetService(typeof(SettingsService)) is SettingsService settingsService)
        {
            // 작업 모델 칩: 저장하면 「ai」 구역 변경 알림이 칩·모델 이름을 다시 그린다
            chat.SaveChatModel = value => settingsService.UpdateAsync(s => s with { Ai = s.Ai with { ChatModel = value } });
        }

        chat.ProblemReportConnectionProvider = new Oranda.App.Features.Ai.ProblemReport.ProblemReportContextSource(services).ReadAsync; // 문제 보고서: 접속 라벨과 가릴 값
        chat.RefreshActiveModel();
        if (services.GetService(typeof(IEventBus)) is IEventBus bus)
        {
            _settingsSubscription?.Dispose();
            _settingsSubscription = bus.Subscribe<SettingsChanged>(this, e =>
            {
                if (e.Section == "ai")
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        chat.RefreshActiveModel();
                        _flow?.StopIfLocalAiLapsed();
                    });
                }
            });
        }

        chat.FollowUpRequested += async (_, followUp) => await FollowUpAsync(chat, followUp).ConfigureAwait(true);
    }

    /// <summary>
    /// AI 를 쓸 수 없는 원인(없으면 null). 입력칸은 이 원인이 있어도 열려 있지만, 보내면 이 원인을 대화 창에 남기고 글을 입력칸에 돌려 둔다.
    /// </summary>
    private string? UnavailableReason()
    {
        if (services.GetService(typeof(IFeatureGate)) is IFeatureGate gate && !gate.IsEnabled(FeatureIds.AiTuning))
        {
            return "AI 기능이 꺼져 있습니다. 기능 설정에서 AI 튜닝을 켜면 보낼 수 있습니다.";
        }

        if (services.GetService(typeof(IAiDriver)) is null)
        {
            return "AI 드라이버를 쓸 수 없습니다(이 빌드에 없습니다).";
        }

        return CurrentAiSettings() is { } settings
            ? AiActiveProfile.Find(settings).Kind switch
            {
                AiActiveKind.None => "AI 모델이 「선택 안 함」 입니다. 설정에서 AI 모델을 고르면 보낼 수 있습니다.",
                AiActiveKind.ProfileMissing => "선택한 AI 프로필을 찾을 수 없습니다. 설정에서 다른 프로필을 고르십시오.",
                AiActiveKind.ProfileInvalid => "선택한 AI 프로필의 형식을 이 버전이 알지 못합니다. 설정에서 다른 프로필을 고르십시오.",
                AiActiveKind.CustomCliUnavailable => AiTuningCustomCli.UnavailableText,
                _ => null,
            }
            : null;
    }

    /// <summary>
    /// 보내기 전에 파일의 AI 설정을 다시 읽는다: 다른 앱 창이 저장했어도 확인 창·기대값과 라우터가 같은 설정을 본다.
    /// 읽지 못하면 앞의 값을 두고 넘어간다(라우터가 같은 파일을 읽어 <c>settings_unreadable</c> 로 막는다).
    /// </summary>
    private async Task ReloadAiSettingsAsync(CancellationToken ct)
    {
        if (services.GetService(typeof(SettingsService)) is not SettingsService settings)
        {
            return;
        }

        try
        {
            await settings.ReloadAiAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("AI 설정을 다시 읽지 못했습니다: {0}", AiErrorText.Redact(ex.GetType().Name + ": " + ex.Message));
            return;
        }

        _wiredChat?.RefreshActiveModel();
    }

    /// <summary>대화 창에서 보낸 글(일반 대화 또는 튜닝 이어 말하기)을 흐름으로 넘긴다. 못 보내면 원인을 남기고 글을 입력칸에 돌려 둔다.</summary>
    private async Task FollowUpAsync(AiChatViewModel chat, ChatFollowUp followUp)
    {
        try
        {
            await ReloadAiSettingsAsync(CancellationToken.None).ConfigureAwait(true);
            if (chat.UnavailableReason is { } reason)
            {
                chat.AddAssistantText("오류: " + reason); // 「선택 안 함」 이면 입력칸 위 원인 줄에 도우미 단추가 이미 있다
                chat.RestoreFollowUp(followUp);
                return;
            }

            if (services.GetService(typeof(IEditorContext)) is not IEditorContext editor || services.GetService(typeof(IAiDriver)) is not IAiDriver driver)
            {
                chat.AddAssistantText("오류: AI 를 쓸 수 없습니다(편집기나 AI 드라이버가 없습니다).");
                chat.RestoreFollowUp(followUp);
                return;
            }

            AgentBridgeStartup.Start(services); // 시작 작업이 이미 열었으면 아무 일도 없다
            await FlowFor(chat, editor, driver).FollowUpAsync(followUp).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 이벤트 처리기라 예외를 밖으로 내면 앱 전역 미처리 예외가 된다: 대화 창에 알린다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            Trace.TraceError("이어 말하기 중 예외: {0}", AiErrorText.Redact(ex.GetType().Name + ": " + ex.Message));
            chat.AddAssistantText(AiTuningFlow.FollowUpFailedText);
        }
    }
}
