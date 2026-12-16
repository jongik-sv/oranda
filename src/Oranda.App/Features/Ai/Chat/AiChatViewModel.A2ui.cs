using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Ai.Chat.A2ui;
using Oranda.App.Features.DataTransfer;
using Oranda.Core.Ai.A2ui;
using Oranda.Core.Ai.Contracts;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>AI 가 만든 화면(A2UI, 설계 2026-12-16 ai-chat-a2ui): 대화 하나의 화면들과, 화면에서 이어 말하기로 가는 길.</summary>
public sealed partial class AiChatViewModel
{
    private A2uiConversation _surfaces = new();
    private ChatA2uiHost? _surfaceHost;

    /// <summary>화면이 앱에 부탁하는 길(이어 말하기·링크 열기뿐).</summary>
    internal IA2uiHost SurfaceHost => _surfaceHost ??= new ChatA2uiHost(this);

    /// <summary>링크를 여는 쪽. 시험이 바꿔 낀다.</summary>
    internal Func<string, bool> OpenUrl { get; set; } = FileLauncher.Open;

    /// <summary>글을 이어 붙인 줄. A2UI 블록이 보이기 시작하면 그때부터 조각으로 나눠 그린다.</summary>
    private ChatAssistantEntry WithSurfaces(ChatAssistantEntry entry)
    {
        if (entry.Ui is not null || !A2uiSplitter.MayHaveBlock(entry.Text))
        {
            return entry;
        }

        var ui = new ChatA2uiContent(_surfaces, SurfaceHost, entry.Vault, entry.SqlActions);
        ui.Append(entry.Text);
        return entry with { Ui = ui };
    }

    /// <summary>더 이어 붙지 않을 답의 블록을 마무리한다(끊긴 블록을 「만드는 중」 으로 남기지 않는다).</summary>
    private void CompleteSurfaces()
    {
        foreach (var entry in Entries)
        {
            (entry as ChatAssistantEntry)?.Ui?.Complete();
        }
    }

    private void ForgetSurfaces()
    {
        _surfaces.CloseAll();
        _surfaces = new A2uiConversation();
    }

    private sealed class ChatA2uiHost : ObservableObject, IA2uiHost
    {
        private readonly AiChatViewModel _chat;

        public ChatA2uiHost(AiChatViewModel chat)
        {
            _chat = chat;
            chat.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(IsRunning) or nameof(IsBusy) or nameof(IsPreparing))
                {
                    OnPropertyChanged(nameof(CanSend));
                }
            };
        }

        public event Action<A2uiSurface>? RevealRequested;

        public bool CanSend => !_chat.IsRunning && !_chat.IsBusy && !_chat.IsPreparing;

        public void Send(A2uiOutbound message)
        {
            if (CanSend)
            {
                _chat.SubmitFollowUp(new ChatFollowUp(message.Text, []) { Shown = message.Display, Panel = message.Panel });
            }
        }

        public bool OpenUrl(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && _chat.OpenUrl(uri.AbsoluteUri);

        public void Reveal(A2uiSurface surface) => RevealRequested?.Invoke(surface);
    }
}
