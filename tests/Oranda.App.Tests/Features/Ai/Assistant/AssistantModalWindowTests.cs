using Avalonia.Controls;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Protocol;
using static Oranda.App.Tests.Features.Ai.Assistant.AssistantCommandTests;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>모달 창이 떠 있으면 사람이 메뉴를 쓸 수 없듯이 대화도 실행하지 않는다(설계 2026-12-16 ai-menu-help §3.3).</summary>
[ResetUiLanguage]
[Collection("GridEditStatics")]
public class AssistantModalWindowTests
{
    private const string Browser = "oranda.panel.schemaBrowser";

    private static Window Open(Window owner, bool modal)
    {
        var window = new Window { Width = 200, Height = 100 };
        if (modal)
        {
            _ = window.ShowDialog(owner);
        }
        else
        {
            window.Show(owner);
        }

        HeadlessHost.Pump(4);
        return window;
    }

    /// <summary>바로 하는 명령·확인하는 명령·도구 창 모두. 창을 닫으면 된다.</summary>
    [Theory]
    [InlineData("oranda.window.toggleResultPane")]
    [InlineData("oranda.file.save")]
    [InlineData(Browser)]
    public Task Nothing_runs_while_a_modal_window_is_open(string id) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.OpenTab("A");
        var results = desk.Docking.IsToolVisible("oranda.panel.results");
        desk.Docking.HideTool(Browser);
        var dialog = Open(desk.Shell.Window, modal: true);

        var output = await desk.Call(id);

        AssertRefused(output, AgentErrorCodes.CommandDisabled);
        Assert.Contains(AssistantCommandText.ModalOpen, output.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(desk.Cards);
        Assert.False(desk.Docking.IsToolVisible(Browser));
        Assert.Equal(results, desk.Docking.IsToolVisible("oranda.panel.results"));

        dialog.Close();
        HeadlessHost.Pump(4);
        Assert.Null((await desk.Call(id)).ErrorCode);
    });

    /// <summary>모달이 아닌 창은 메뉴를 막지 않는다. 그 창 위에 뜬 모달은 막는다.</summary>
    [Fact]
    public Task Only_a_modal_window_blocks() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var tool = Open(desk.Shell.Window, modal: false);
        Assert.Null((await desk.Call(Browser)).ErrorCode);

        var dialog = Open(tool, modal: true);
        AssertRefused(await desk.Call(Browser), AgentErrorCodes.CommandDisabled);
        dialog.Close();
        tool.Close();
    });

    /// <summary>카드를 남긴 뒤 모달 창이 떴으면 눌러도 하지 않고, 닫은 뒤 다시 누르면 된다.</summary>
    [Fact]
    public Task The_card_waits_until_the_modal_window_is_closed() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var a = desk.OpenTab("A");
        a.MarkSaved();
        var card = await desk.AskAsync("oranda.file.close");
        var dialog = Open(desk.Shell.Window, modal: true);

        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal(AssistantCommandText.F(AssistantCommandText.NotRun, AssistantCommandText.ModalOpen), card.Status);
        Assert.False(card.IsFinished);
        Assert.Contains(a, ResultDesk.Host.Tabs);

        dialog.Close();
        HeadlessHost.Pump(4);
        await card.RunCommand.ExecuteAsync(null);
        Assert.True(card.IsFinished, card.Status);
        Assert.DoesNotContain(a, ResultDesk.Host.Tabs);
    });
}
