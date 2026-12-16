using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Tuning.Assistant;
using Oranda.App.Shell.Docking;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using static Oranda.App.Tests.Features.Ai.Assistant.AssistantCommandTests;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 대화에서 부른 「튜닝 도우미」는 열려 있는 도우미의 벤치마크를 말없이 버리지 않는다: 같은 문장이면 앞으로만 가져오고, 아니면 사라지는 것을 카드로 말한다.
/// </summary>
[ResetUiLanguage]
[Collection("GridEditStatics")]
public class AssistantTuningBenchmarkTests
{
    private const string Tuning = "oranda.tuning.assistant";

    [Fact]
    public Task The_same_statement_only_brings_the_assistant_forward() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        await desk.ConnectAsync("a");
        var tab = desk.OpenTab("A");
        var (document, vm) = await OpenAsync(desk);
        AddRow(vm);
        desk.Show(desk.DocumentOf(tab));

        var output = await desk.Call(Tuning);

        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Equal("done", Text(output, "status"));
        Assert.Empty(desk.Cards);
        Assert.Same(document, desk.Docking.ActiveDocument);
        Assert.Single(vm.BenchmarkRows);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Another_statement_asks_before_the_benchmark_is_lost(bool running) => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        await desk.ConnectAsync("a");
        var tab = desk.OpenTab("A");
        var (_, vm) = await OpenAsync(desk);
        if (running)
        {
            vm.IsBenchmarking = true;
        }
        else
        {
            AddRow(vm);
        }

        tab.Document.Text = "SELECT * FROM DEPT";
        desk.Show(desk.DocumentOf(tab));

        var card = await desk.AskAsync(Tuning);
        Assert.Equal(AssistantCommandText.ClearsBenchmark, card.Note);
        Assert.Contains("EMP", vm.Input!.Statement!.Text, StringComparison.Ordinal);
        Assert.Equal(running ? 0 : 1, vm.BenchmarkRows.Count);

        await card.RunCommand.ExecuteAsync(null);
        Assert.True(card.IsFinished, card.Status);
        Assert.Contains("DEPT", vm.Input!.Statement!.Text, StringComparison.Ordinal);
        Assert.Empty(vm.BenchmarkRows);
    });

    /// <summary>같은 글이어도 다른 접속에서 잰 것은 다른 벤치마크다.</summary>
    [Fact]
    public Task The_same_text_on_another_connection_asks_too() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        await desk.ConnectAsync("a");
        var tab = desk.OpenTab("A");
        var (_, vm) = await OpenAsync(desk);
        AddRow(vm);
        desk.Show(desk.DocumentOf(tab));
        var other = await desk.ConnectAsync("b");
        Assert.Same(other, desk.Router.SessionFor(tab)); // 시험의 전제

        var card = await desk.AskAsync(Tuning);
        Assert.Equal(AssistantCommandText.ClearsBenchmark, card.Note);
        Assert.Single(vm.BenchmarkRows);
    });

    /// <summary>버릴 벤치마크가 없으면 지금까지처럼 묻지 않고 새 문장으로 연다.</summary>
    [Fact]
    public Task Without_a_benchmark_it_opens_at_once() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        await desk.ConnectAsync("a");
        var tab = desk.OpenTab("A");
        var (_, vm) = await OpenAsync(desk);
        tab.Document.Text = "SELECT * FROM DEPT";
        desk.Show(desk.DocumentOf(tab));

        Assert.Equal("done", Text(await desk.Call(Tuning), "status"));
        Assert.Empty(desk.Cards);
        Assert.Contains("DEPT", vm.Input!.Statement!.Text, StringComparison.Ordinal);
    });

    private static async Task<(PanelDocument Document, TuningAssistantViewModel Vm)> OpenAsync(ResultDesk desk)
    {
        Assert.Equal("done", Text(await desk.Call(Tuning), "status"));
        HeadlessHost.Pump(6);
        var document = desk.Docking.Documents.Single(d => d.Panel is TuningAssistantViewModel);
        var vm = (TuningAssistantViewModel)document.Panel;
        Assert.Contains("EMP", vm.Input!.Statement!.Text, StringComparison.Ordinal);
        return (document, vm);
    }

    private static void AddRow(TuningAssistantViewModel vm) =>
        vm.BenchmarkRows.Add(new BenchmarkRowItem(1, "원문", vm.Input!.Statement!.Text, BenchmarkSource.Original));
}
