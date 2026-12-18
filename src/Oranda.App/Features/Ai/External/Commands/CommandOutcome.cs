using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.Execution;
using Oranda.App.Features.Localization;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Ai.External.Commands;

/// <summary>
/// 처리기가 남긴 「하지 않았다」·「실패했다」(<see cref="INotDoneListener"/>)를 듣는 문맥 키. 계산과 포커스 자리는 감싼 키 그대로다.
/// 바깥 에이전트의 <c>run_command</c> 가 실행할 때 쓴다: 처리기가 조용히 끝낸 명령을 「했다」 고 답하지 않게.
/// </summary>
internal sealed class CommandOutcomeKeys(IContextKeys inner) : IContextKeys, IFocusSlotSource, INotDoneListener
{
    /// <summary>처리기가 남긴 까닭(한국어 원문). 남기지 않았으면 null.</summary>
    public string? Reason { get; private set; }

    /// <summary><see cref="Reason"/> 이 실패(서버 오류)다. 아니면 하지 않은 것이다.</summary>
    public bool HasFailed { get; private set; }

    public string? FocusSlot => (inner as IFocusSlotSource)?.FocusSlot;

    public bool Evaluate(string? expression) => inner.Evaluate(expression);

    public void NotDone(string reason) => (Reason, HasFailed) = (reason, false);

    public void Failed(string reason) => (Reason, HasFailed) = (reason, true);
}

/// <summary>
/// 바깥 에이전트의 <c>run_command</c> 가 「했다」 고 답하기 전에 보는 것(ai-menu-help 후속 「바깥 연결」). 앱 안 대화(<see cref="AssistantMenuCommands"/>)와 같은 판정을 쓰고,
/// 까닭은 에이전트가 읽는 영어로 바꾼다(<see cref="CommandsText"/>). DB 오류 글처럼 표에 없는 글은 보내지 않는다. UI 스레드에서 쓴다.
/// </summary>
internal static class CommandOutcome
{
    private const string Disconnect = "oranda.conn.disconnect";

    /// <summary>결과 그리드가 시작만 시킨 일을 기다리는 시간(앱 안 대화와 같다).</summary>
    private static readonly TimeSpan WorkWait = TimeSpan.FromSeconds(2);

    /// <summary>주 창 위에 모달 창이 떠 있다: 사람도 메뉴를 쓸 수 없으니 실행하지 않는다(탭도 옮기지 않는다).</summary>
    public static bool IsModalOpen(IServiceProvider services) =>
        (services.GetService(typeof(ShellController)) as ShellController)?.MainWindow is { } window && HasModal(window);

    private static bool HasModal(Window window) => window.OwnedWindows.Any(w => w.IsVisible && (w.IsDialog || HasModal(w)));

    /// <summary>모달 창 때문에 실행하지 않았다는 거절.</summary>
    public static AgentToolOutput ModalRefusal() => NotRun(AssistantCommandText.ModalOpen);

    /// <summary>하지 않았다는 거절(<c>command_disabled</c>). <paramref name="reason"/> 은 한국어 원문이나 화면 언어의 글.</summary>
    public static AgentToolOutput NotRun(string reason) =>
        AppToolOutputs.Deny(AgentErrorCodes.CommandDisabled, CommandsText.NotRunBecause(English(reason)));

    /// <summary>실행했지만 실패했다는 오류(<c>tool_failed</c>). 오류 글은 화면에만 있다.</summary>
    public static AgentToolOutput Failed(string? reason) =>
        AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, CommandsText.FailedBecause(reason is null ? null : English(reason)));

    /// <summary>
    /// 한국어 원문(또는 영어 화면의 글)을 에이전트가 읽는 영어로. 문구 표에 없는 글(객체 이름·DB 오류가 섞인 글)은 내보내지 않고 일반 문장으로 바꾼다.
    /// </summary>
    internal static string English(string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        var table = LiteralTranslator.Table;
        return table.TryGetValue(reason, out var english) ? english
            : table.Values.Contains(reason, StringComparer.Ordinal) ? reason
            : CommandsText.UnlistedReason;
    }

    /// <summary>
    /// 결과 그리드 명령을 지켜본다(<see cref="AssistantStartedWork"/>): 상태 줄에만 남기는 거절(정렬·거르기·플래시백)과 결과 영역이 나중에 끝내는 일.
    /// 처리기가 볼 그리드(<see cref="ResultGridCommands.Active"/>)를 실행 바로 전에 잡는다. 결과에 쓰는 명령이 아니거나 그 그리드의 결과 영역을 못 찾으면 null.
    /// </summary>
    public static AssistantStartedWork? Watch(CommandDefinition command) =>
        AssistantVisibleDocument.WorksOnResult(command) && PaneOf(ResultGridCommands.Active) is { } pane ? AssistantStartedWork.Watch(command.Id, pane) : null;

    /// <summary>그리드를 보이는 결과 영역. 열린 SQL 탭의 결과 탭에서 찾는다.</summary>
    internal static SqlResultPaneViewModel? PaneOf(ResultGridModel? grid) =>
        grid is null ? null
        : SqlEditorHost.Current.Tabs.Select(t => t.ResultPane).OfType<ResultTabsViewModel>()
            .SelectMany(r => r.Tabs).Select(t => t.Pane).FirstOrDefault(p => ReferenceEquals(p?.Model, grid));

    /// <summary>
    /// 실행이 기다리는 시간 안에 끝난 뒤: 처리기가 남긴 까닭, 결과 영역이 거절하거나 실패한 일을 본다. 「했다」 고 답해도 되면 null.
    /// 결과 영역의 일이 <see cref="WorkWait"/> 안에 끝나지 않으면 시작한 것으로 본다(앱 안 대화와 같다).
    /// </summary>
    public static async Task<AgentToolOutput?> AfterRunAsync(CommandOutcomeKeys keys, AssistantStartedWork? work)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Reason is { } reason)
        {
            work?.Dispose();
            return keys.HasFailed ? Failed(reason) : NotRun(reason);
        }

        if (work is null)
        {
            return null;
        }

        var rest = work.Finish();
        if (await Task.WhenAny(rest, Task.Delay(WorkWait, CancellationToken.None)).ConfigureAwait(true) != rest)
        {
            _ = rest.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return null;
        }

        try
        {
            await rest.ConfigureAwait(true);
            return null;
        }
        catch (AssistantNotDoneException ex)
        {
            return NotRun(ex.Message);
        }
        catch (Exception)
        {
            return Failed(null); // 결과의 상태 줄에 오류가 보인다
        }
    }

    /// <summary>
    /// 확인 띠에 적을 대상: 연결 끊기면 끊을 접속의 이름(툴바 콤보의 이름과 같다)과 그 세션. 대상이 하나뿐인 명령이거나 접속이 없으면 null.
    /// </summary>
    public static (string Name, object Key)? ConfirmTarget(string id, IServiceProvider services)
    {
        if (id != Disconnect || SessionRouter.Find(services) is not { } router || services.GetService(typeof(IConnectionService)) is not IConnectionService connections)
        {
            return null;
        }

        return ConnectionManagerCommands.DisconnectTarget(router, connections) is { } session ? (router.LabelOf(session), session) : null;
    }

    /// <summary>띠에서 받아들인 뒤: 모달 창이 떴거나 띠에 적은 대상이 바뀌었으면 실행하지 않는다는 거절. 실행해도 되면 null.</summary>
    /// <param name="asked">띠에 적은 대상(<see cref="ConfirmTarget"/>). 적지 않았으면 null.</param>
    public static AgentToolOutput? RefusalAfterConfirm(string id, (string Name, object Key)? asked, IServiceProvider services)
    {
        if (IsModalOpen(services))
        {
            return ModalRefusal();
        }

        return asked is { } before && (ConfirmTarget(id, services) is not { } after || !ReferenceEquals(before.Key, after.Key))
            ? AppToolOutputs.Deny(AgentErrorCodes.CommandDisabled, CommandsText.TargetChanged)
            : null;
    }
}

/// <summary>
/// <c>run_command</c> 한 번의 앞뒤(<see cref="CommandOutcome"/>): 띠에 적을 대상, 받아들인 뒤 다시 볼 것, 실행한 뒤 「했다」 고 답해도 되는지.
/// 결과 그리드는 실행 바로 전(확인 등급은 받아들인 뒤)에 지켜보기 시작한다.
/// </summary>
internal sealed class CommandRunOutcome
{
    private readonly IServiceProvider _services;
    private readonly CommandOutcomeKeys _keys;
    private readonly CommandDefinition _command;
    private AssistantStartedWork? _work;
    private AgentToolOutput? _refusal;

    public CommandRunOutcome(IServiceProvider services, CommandOutcomeKeys keys, CommandDefinition command, CommandGrade grade)
    {
        (_services, _keys, _command) = (services, keys, command);
        Target = CommandOutcome.ConfirmTarget(command.Id, services);
        if (grade != CommandGrade.Confirm)
        {
            _work = CommandOutcome.Watch(command);
        }
    }

    /// <summary>띠에 적을 대상(끊을 접속 등). 없으면 null.</summary>
    public (string Name, object Key)? Target { get; }

    /// <summary>띠의 답. 받아들였어도 그 사이 모달 창이 떴거나 띠의 대상이 바뀌었으면 버린 것으로 돌려주고 <see cref="RefusalAsync"/> 가 까닭을 낸다.</summary>
    public async Task<CommandConfirmAnswer> AfterConfirmAsync(Task<CommandConfirmAnswer> asking)
    {
        var answer = await asking.ConfigureAwait(true);
        if (answer != CommandConfirmAnswer.Accepted)
        {
            return answer;
        }

        if ((_refusal = CommandOutcome.RefusalAfterConfirm(_command.Id, Target, _services)) is not null)
        {
            return CommandConfirmAnswer.Rejected;
        }

        _work = CommandOutcome.Watch(_command);
        return answer;
    }

    /// <summary>「했다」 고 답하면 안 되는 까닭. 답해도 되거나 실행기가 이미 거절했으면 null.</summary>
    public async Task<AgentToolOutput?> RefusalAsync(CommandRunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (_refusal is not null || result.Refusal != CommandRefusal.None || result.Running is not null
            || result.Status is not (CommandRunStatus.Done or CommandRunStatus.Confirmed))
        {
            _work?.Dispose();
            return _refusal;
        }

        return await CommandOutcome.AfterRunAsync(_keys, _work).ConfigureAwait(true);
    }
}
