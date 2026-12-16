using System;
using System.Linq;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.Tuning.Assistant;
using Oranda.App.Shell.Composition;
using Oranda.App.Shell.Docking;

namespace Oranda.App.Features.Ai.Assistant.Commands;

/// <summary>
/// 「튜닝 도우미」는 하나만 열리고, 다시 열면 지금 문장으로 새로 읽으면서 돌던 벤치마크를 멈추고 결과를 지운다. 메뉴를 누르는 사람은 그 화면을 보고 누르지만
/// 대화에서 부르면 뒤에 있는 것을 모른 채 버릴 수 있으므로, 남은 벤치마크가 있는지 먼저 본다. UI 스레드에서 부른다.
/// </summary>
/// <param name="Document">벤치마크가 돌고 있거나 결과가 남아 있는 열린 도우미.</param>
/// <param name="IsForFrontStatement">앞에 있는 탭의 지금 문장을 그 탭의 접속에서 잰 것이다.</param>
internal sealed record AssistantOpenBenchmark(PanelDocument Document, bool IsForFrontStatement)
{
    private const string OpenTuning = "oranda.tuning.assistant";

    /// <summary>이 명령이 다시 읽을 도우미의 벤치마크. 다른 명령이거나 남은 벤치마크가 없으면 null. 떼어 낸 창의 도우미는 다시 쓰지 않으므로 보지 않는다.</summary>
    public static AssistantOpenBenchmark? Find(string id, DockWorkspace? docking, IServiceProvider services)
    {
        if (id != OpenTuning || AssistantVisibleDocument.FrontTab(docking) is not { } tab
            || docking!.Documents.FirstOrDefault(d => d.Panel is TuningAssistantViewModel) is not { Panel: TuningAssistantViewModel vm } document
            || (!vm.IsBenchmarking && vm.BenchmarkRows.Count == 0))
        {
            return null;
        }

        var session = services is ServiceContainer container ? SessionRouter.Find(container)?.SessionFor(tab) : null;
        return new AssistantOpenBenchmark(
            document,
            vm.StatementText is { } measured && measured == tab.GetStatementAtCaret()?.Text && ReferenceEquals(vm.Input?.Session, session));
    }
}
