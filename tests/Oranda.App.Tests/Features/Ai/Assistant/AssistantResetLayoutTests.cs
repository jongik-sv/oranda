using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.LockMonitor;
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

    /// <summary>창을 새로 그려도 카드가 있던 맨 아래가 보인다. 차례는 카드를 남기고 이미 끝났을 때가 많다.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_conversation_stays_at_the_end(bool running) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var chat = OpenLongChat(desk);
        chat.BeginTurn("창 배치를 처음으로 돌려줘");
        var card = await desk.AskAsync(AssistantMenuCommands.ResetLayout);
        chat.AddCard(card);
        if (!running)
        {
            chat.EndTurn();
        }

        Scroll(desk).ScrollToEnd();
        HeadlessHost.Settle(desk.Shell.Window);

        await card.RunCommand.ExecuteAsync(null);
        HeadlessHost.Settle(desk.Shell.Window);

        var scroll = Scroll(desk);
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height + 100); // 시험의 전제: 넘친다
        Assert.InRange(scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y, 0, 24);
    });

    /// <summary>위로 올려 둔 채 눌렀으면 그 자리가 보인다.</summary>
    [Fact]
    public Task A_conversation_read_further_up_stays_there() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        OpenLongChat(desk);
        var card = await desk.AskAsync(AssistantMenuCommands.ResetLayout);
        HeadlessHost.Settle(desk.Shell.Window);
        Scroll(desk).Offset = new Vector(0, 200);
        HeadlessHost.Settle(desk.Shell.Window);

        await card.RunCommand.ExecuteAsync(null);
        HeadlessHost.Settle(desk.Shell.Window);

        Assert.Equal(200, Scroll(desk).Offset.Y);
    });

    /// <summary>창을 떼었다 붙여도(탭 옮기기) 위로 올려 읽던 자리는 건드리지 않는다.</summary>
    [Fact]
    public Task The_same_view_attached_again_keeps_its_place() => HeadlessHost.Run(() =>
    {
        var chat = new AiChatViewModel();
        Fill(chat);
        var view = new AiChatView { DataContext = chat };
        var window = new Window { Width = 460, Height = 760, Content = view };
        window.Show();
        try
        {
            HeadlessHost.Settle(window);
            var scroll = view.FindControl<ScrollViewer>("ConversationScroll")!;
            scroll.Offset = new Vector(0, 200);
            HeadlessHost.Settle(window);

            window.Content = null;
            HeadlessHost.Settle(window);
            window.Content = view;
            HeadlessHost.Settle(window);
            Assert.Equal(200, scroll.Offset.Y);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>나눈 문서 영역과 떼어 낸 문서가 하나로 모이는 것도 카드가 말한 대로다.</summary>
    [Fact]
    public Task Split_and_detached_documents_are_gathered_as_the_card_says() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var first = desk.DocumentOf(desk.OpenTab("A"));
        var split = desk.OpenPlsql();
        var detached = desk.Docking.OpenDocument(LockMonitorCommands.PanelId)!;
        desk.Docking.Factory.FloatDockable(detached);
        desk.Docking.Factory.NewHorizontalDocumentDock(split);
        HeadlessHost.Pump(6);
        Assert.NotSame(first.Owner, split.Owner); // 시험의 전제
        Assert.DoesNotContain(detached, desk.Docking.Documents);

        var card = await desk.AskAsync(AssistantMenuCommands.ResetLayout);
        Assert.Contains("나눈 문서 영역과 떼어 낸 문서는 한 영역으로 모입니다", card.Note, StringComparison.Ordinal);
        await card.RunCommand.ExecuteAsync(null);
        HeadlessHost.Settle(desk.Shell.Window);

        Assert.All(new[] { split, detached }, d => Assert.Same(first.Owner, d.Owner));
        Assert.Contains(detached, desk.Docking.Documents);
    });

    private static AiChatViewModel OpenLongChat(ResultDesk desk)
    {
        desk.Docking.ShowTool(Chat);
        HeadlessHost.Settle(desk.Shell.Window);
        var chat = Assert.IsType<AiChatViewModel>(desk.Docking.CreatedToolPanel(Chat));
        Fill(chat);
        return chat;
    }

    private static void Fill(AiChatViewModel chat)
    {
        for (var i = 0; i < 40; i++)
        {
            chat.BeginTurn("질문 " + i);
            chat.EndTurn();
        }
    }

    private static ScrollViewer Scroll(ResultDesk desk) =>
        Assert.Single(desk.Shell.Window.GetVisualDescendants().OfType<AiChatView>()).FindControl<ScrollViewer>("ConversationScroll")!;
}
