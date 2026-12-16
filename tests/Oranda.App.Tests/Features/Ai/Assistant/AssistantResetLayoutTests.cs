using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>대화에서 부른 「기본 배치로」: 카드가 무엇이 바뀌는지 밝히고, 실행한 뒤에도 같은 대화가 열려 있다.</summary>
[ResetUiLanguage]
[Collection("GridEditStatics")]
public class AssistantResetLayoutTests
{
    private const string Chat = "oranda.panel.aiChat";

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // 대화 창을 사이드바로 접어 두었거나 옮겼어도
    public Task The_chat_is_open_again_with_the_same_conversation(bool moved) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.Docking.ShowTool(Chat);
        HeadlessHost.Settle(desk.Shell.Window);
        var chat = Assert.IsType<AiChatViewModel>(desk.Docking.CreatedToolPanel(Chat));
        if (moved)
        {
            var factory = desk.Docking.Factory;
            factory.PinDockable(factory.FindDockable(desk.Docking.Layout!, d => d.Id == Chat)!);
            HeadlessHost.Settle(desk.Shell.Window);
        }

        chat.BeginTurn("창 배치를 처음으로 돌려줘");
        var card = await desk.AskAsync(AssistantMenuCommands.ResetLayout);
        Assert.Equal(AssistantCommandText.ResetsLayout, card.Note);
        Assert.Null(card.TargetText);
        chat.AddCard(card);
        chat.Draft = "다음 질문";
        var entries = chat.Entries.ToList();

        await card.RunCommand.ExecuteAsync(null);
        HeadlessHost.Settle(desk.Shell.Window);

        Assert.Equal((AssistantCommandText.Ran, true), (card.Status, card.IsFinished));
        Assert.True(desk.Docking.IsToolVisible(Chat));
        Assert.Same(chat, desk.Docking.CreatedToolPanel(Chat));
        Assert.Equal(entries, chat.Entries);
        Assert.Equal("다음 질문", chat.Draft);
    });
}
