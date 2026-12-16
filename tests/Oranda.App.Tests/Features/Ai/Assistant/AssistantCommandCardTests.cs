using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Localization;
using Oranda.App.Tests.Features.Ai.External.Commands;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Rig = Oranda.App.Tests.Features.Ai.Assistant.AssistantCommandTests.Rig;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>확인 카드: 한 번만 실행, 누를 때 다시 검사, 대화가 바쁜 중에도 눌림, 그려짐, 영어 글(설계 2026-12-16 ai-menu-help §3.3).</summary>
[ResetUiLanguage]
// 실행한 명령이 ResultGridCommands.Active 를 읽는다: 다른 시험이 놓아 둔 결과가 끼어들지 않게 한다.
[Collection("GridEditStatics")]
public class AssistantCommandCardTests
{
    private const string CountRows = "oranda.grid.countRows";

    private static async Task<AssistantCommandCard> CardAsync(Rig rig, string id = CommandIds.Save)
    {
        var output = await rig.Call(id);
        Assert.Equal("needs_user", AssistantCommandTests.Text(output, "status"));
        return Assert.IsType<AssistantCommandCard>(rig.Cards[^1]);
    }

    private static void AssertButtons(AssistantCommandCard card, bool on)
    {
        Assert.Equal(on, card.RunCommand.CanExecute(null));
        Assert.Equal(on, card.DismissCommand.CanExecute(null));
    }

    [Fact]
    public async Task Run_works_once()
    {
        var rig = new Rig();
        var card = await CardAsync(rig);
        AssertButtons(card, on: true);
        Assert.False(card.HasStatus);

        await card.RunCommand.ExecuteAsync(null);
        await card.RunCommand.ExecuteAsync(null);

        Assert.Equal(1, rig.Runs(CommandIds.Save));
        Assert.True(card.IsFinished);
        Assert.Equal(AssistantCommandText.L(AssistantCommandText.Ran), card.Status);
        AssertButtons(card, on: false);
    }

    [Fact]
    public async Task While_the_command_is_running_neither_button_works()
    {
        var rig = new Rig();
        var gate = new TaskCompletionSource();
        rig.Commands.Add(CountRows, body: () => gate.Task);
        var card = await CardAsync(rig, CountRows);

        var run = card.RunCommand.ExecuteAsync(null);
        AssertButtons(card, on: false);
        gate.SetResult();
        await run;

        Assert.Equal(1, rig.Runs(CountRows));
        AssertButtons(card, on: false);
    }

    [Fact]
    public async Task Dismiss_does_not_run()
    {
        var rig = new Rig();
        var card = await CardAsync(rig);

        card.DismissCommand.Execute(null);
        await card.RunCommand.ExecuteAsync(null);

        Assert.Equal(0, rig.Runs(CommandIds.Save));
        Assert.True(card.IsFinished);
        Assert.Equal(AssistantCommandText.L(AssistantCommandText.Dismissed), card.Status);
        AssertButtons(card, on: false);
    }

    /// <summary>카드를 남긴 뒤 탭을 닫거나 접속을 끊고 「실행」: 실행하지 않고 까닭을 보인다. 다시 쓸 수 있게 되면 눌러서 실행할 수 있다.</summary>
    [Fact]
    public async Task A_changed_condition_stops_the_run_and_shows_why()
    {
        var rig = new Rig();
        rig.Commands.Add(CountRows, enablement: "hasSession", placements: ["context:grid/count@10"]);
        rig.Commands.Keys.Set("hasSession", true);
        var card = await CardAsync(rig, CountRows);

        rig.Commands.Keys.Set("hasSession", false);
        await card.RunCommand.ExecuteAsync(null);

        Assert.Equal(0, rig.Runs(CountRows));
        Assert.Contains(rig.Commands.Text.TryLookup("Menu.disabled.hasSession")!, card.Status, StringComparison.Ordinal);
        Assert.False(card.IsFinished);
        AssertButtons(card, on: true);

        rig.Commands.Keys.Set("hasSession", true);
        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal(1, rig.Runs(CountRows));
        Assert.True(card.IsFinished);
    }

    [Fact]
    public async Task A_command_that_is_gone_by_now_does_not_run()
    {
        var rig = new Rig();
        var handler = new Counting();
        var registration = rig.Commands.Registry.Register(
            new Oranda.Core.Shell.CommandDefinition { Id = CountRows, Title = "Cmd." + CountRows, Category = Oranda.Core.Shell.CommandCategory.Result },
            handler);
        var card = await CardAsync(rig, CountRows);

        registration.Dispose();
        await card.RunCommand.ExecuteAsync(null);

        Assert.Equal(0, handler.Runs);
        Assert.True(card.HasStatus);
        Assert.False(card.IsFinished);
    }

    [Fact]
    public async Task A_failing_command_shows_that_it_failed()
    {
        var rig = new Rig();
        rig.Commands.Add(CountRows, body: () => throw new InvalidOperationException("boom"));
        var card = await CardAsync(rig, CountRows);

        await card.RunCommand.ExecuteAsync(null);

        Assert.Equal(AssistantCommandText.L(AssistantCommandText.Failed), card.Status);
        AssertButtons(card, on: false);
    }

    /// <summary>기다리는 시간을 넘기면 「시작했습니다」. 나중에 실패하면 그 글이 실패로 바뀐다. 어느 쪽이든 다시 누를 수 없다.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_long_command_shows_that_it_started_and_a_later_failure(bool fails)
    {
        const string fetchAll = "oranda.grid.fetchAll";
        var rig = new Rig();
        var gate = new TaskCompletionSource();
        rig.Commands.Add(fetchAll, body: () => gate.Task);
        var card = await CardAsync(rig, fetchAll);

        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal(AssistantCommandText.L(AssistantCommandText.Started), card.Status);
        AssertButtons(card, on: false);

        if (fails)
        {
            var changed = new TaskCompletionSource();
            card.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(card.Status))
                {
                    changed.TrySetResult();
                }
            };
            gate.SetException(new InvalidOperationException("boom"));
            await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(AssistantCommandText.L(AssistantCommandText.Failed), card.Status);
        }
        else
        {
            gate.SetResult();
            await Task.Delay(100);
            Assert.Equal(AssistantCommandText.L(AssistantCommandText.Started), card.Status);
        }

        AssertButtons(card, on: false);
        Assert.Equal(1, rig.Runs(fetchAll));
    }

    [Fact]
    public Task The_card_is_drawn_in_the_chat_and_its_button_works_while_the_chat_is_busy() => HeadlessHost.Run(async () =>
    {
        var rig = new Rig();
        var card = await CardAsync(rig);
        var chat = new AiChatViewModel();
        chat.BeginTurn("이 탭 저장해줘");
        chat.AddCard(card);
        chat.IsBusy = true;
        var window = new Window { Width = 460, Height = 760, Content = new AiChatView { DataContext = chat } };
        window.Show();
        try
        {
            HeadlessHost.Pump(4);
            window.UpdateLayout();
            T Part<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

            Assert.True(chat.IsRunning);
            Assert.Equal(card.Title, Part<TextBlock>("CommandCardTitle").Text);
            Assert.Equal(card.MenuPath, Part<TextBlock>("CommandCardPath").Text);
            Assert.True(Part<TextBlock>("CommandCardTitle").Bounds.Height > 0);
            Assert.False(Part<TextBlock>("CommandCardStatus").IsVisible);
            Assert.False(Part<TextBlock>("CommandCardState").IsVisible);
            var run = Part<Button>("CommandCardRun");
            Assert.True(run.IsEffectivelyEnabled);
            Assert.True(Part<Button>("CommandCardDismiss").IsEffectivelyEnabled);

            var at = run.TranslatePoint(new Point(run.Bounds.Width / 2, run.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            await HeadlessHost.WaitUntil(() => card.IsFinished);
            HeadlessHost.Pump(2);

            Assert.Equal(1, rig.Runs(CommandIds.Save));
            Assert.False(run.IsEffectivelyEnabled);
            Assert.True(Part<TextBlock>("CommandCardStatus").IsVisible);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task The_card_says_in_the_screen_language_that_pressing_reverses_an_unknown_state() => HeadlessHost.Run(async () =>
    {
        var rig = new Rig();
        rig.Commands.Add("oranda.exec.toggleStatistics");
        Assert.Equal("needs_user", AssistantCommandTests.Text(await rig.Call("oranda.exec.toggleStatistics", state: "on"), "status"));
        var chat = new AiChatViewModel();
        chat.BeginTurn("실행 통계 켜줘");
        chat.AddCard(rig.Cards[^1]);
        var window = new Window { Width = 460, Height = 760, Content = new AiChatView { DataContext = chat } };
        window.Show();
        try
        {
            HeadlessHost.Pump(4);
            window.UpdateLayout();
            var note = window.GetVisualDescendants().OfType<TextBlock>().Single(c => c.Name == "CommandCardState");
            Assert.True(note.IsVisible);
            Assert.True(note.Bounds.Height > 0);
            Assert.Equal(AssistantCommandText.L(AssistantCommandText.StateUnknown), note.Text);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>카드를 남길 때는 읽던 상태를 누를 때 읽지 못하면, 거꾸로 뒤집지 않고 그렇다고 말한 뒤 다시 누르기를 기다린다.</summary>
    [Fact]
    public async Task A_state_that_cannot_be_read_any_more_is_asked_again()
    {
        const string delta = "oranda.monitor.toggleDelta";
        var rig = new Rig();
        rig.Commands.Add(delta); // 모니터가 없어 읽지 못한다
        var run = AssistantMenuCommands.OnConfirm(rig, delta, AssistantToggleStates.On, stateKnown: true, target: null);
        var card = new AssistantCommandCard("증분 보기", null, run);

        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal((AssistantCommandText.StateUnknown, false), (card.Status, card.IsFinished));
        Assert.Equal(0, rig.Runs(delta));

        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal((AssistantCommandText.Ran, true), (card.Status, card.IsFinished));
        Assert.Equal(1, rig.Runs(delta));
    }

    /// <summary>처음부터 읽지 못한 상태는 카드가 이미 말했으므로 한 번에 된다.</summary>
    [Fact]
    public async Task A_state_that_was_never_known_is_not_asked_twice()
    {
        const string statistics = "oranda.exec.toggleStatistics";
        var rig = new Rig();
        rig.Commands.Add(statistics);
        Assert.Equal("needs_user", AssistantCommandTests.Text(await rig.Call(statistics, state: "on"), "status"));
        var card = Assert.IsType<AssistantCommandCard>(rig.Cards[^1]);

        await card.RunCommand.ExecuteAsync(null);
        Assert.True(card.IsFinished, card.Status);
        Assert.Equal(1, rig.Runs(statistics));
    }

    [Fact]
    public void Every_text_has_an_english_entry()
    {
        foreach (var text in AssistantCommandText.All)
        {
            Assert.True(LiteralTranslator.Table.TryGetValue(text, out var english), "literals-en 없음: " + text);
            Assert.All(["{0}", "{1}"], hole => Assert.Equal(text.Contains(hole, StringComparison.Ordinal), english!.Contains(hole, StringComparison.Ordinal)));
        }
    }
}
