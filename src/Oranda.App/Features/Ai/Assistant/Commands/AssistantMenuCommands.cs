using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.External.Commands;
using Oranda.App.Features.SessionMonitor;
using Oranda.App.Features.Tuning.Assistant;
using Oranda.App.Shell;
using Oranda.App.Shell.Docking;
using Oranda.App.Shell.Features;
using Oranda.App.Shell.Keymaps;
using Oranda.App.Shell.Menus;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Ai.Assistant.Commands;

/// <summary>대화가 부른 메뉴 항목 하나: 명령이거나 도구 창(<see cref="Command"/> = null).</summary>
/// <param name="Id">정식 id(별칭을 푼 것).</param>
/// <param name="Title">지금 화면 언어의 이름.</param>
/// <param name="MenuPath">메뉴 막대의 자리(<c>파일 > 저장</c>). 메뉴에 없으면 null.</param>
internal sealed record AssistantMenuItem(string Id, string Title, string? MenuPath, AssistantCommandGrade Grade, CommandDefinition? Command);

internal enum AssistantRunStatus
{
    /// <summary>실행했다. 아직 끝나지 않았으면 <see cref="AssistantRunResult.Running"/>.</summary>
    Done,

    /// <summary>지금 쓸 수 없어 실행하지 않았다. <see cref="AssistantRunResult.Reason"/> 에 까닭.</summary>
    NotUsable,

    /// <summary>이미 원하는 상태라 실행하지 않았다.</summary>
    AlreadyThere,

    /// <summary>실행했지만 켜고 끄는 상태가 그대로이거나 원하는 상태가 되지 않았다.</summary>
    Unchanged,

    /// <summary>실행하다 예외가 났다.</summary>
    Failed,
}

/// <param name="Reason">쓸 수 없는 까닭(화면 언어).</param>
/// <param name="State">실행한 뒤의 켬·끔(<see cref="AssistantToggleStates"/>). 켜고 끄는 명령이 아니면 null.</param>
/// <param name="Running">시작했지만 기다리는 시간 안에 끝나지 않았다(<see cref="AssistantRunStatus.Done"/> 일 때만).</param>
internal sealed record AssistantRunResult(AssistantRunStatus Status, string? Reason = null, string? State = null, bool Running = false)
{
    /// <summary>아직 끝나지 않은 실행. 나중에 실패하면 예외로 끝난다. 지켜볼 것이 없으면 null.</summary>
    public Task? Pending { get; init; }
}

/// <summary>
/// 앱 안 대화가 메뉴 항목을 찾고, 쓸 수 있는지 보고, 실행하는 길. 도구(<see cref="RunMenuCommandHandler"/>)와 확인 카드(<see cref="AssistantCommandCard"/>)가 같이 쓴다.
/// 쓸 수 있다 = 메뉴가 보이고(<see cref="MenuVisibility.InScope"/>) 앞에 있는 문서에 쓰는 명령이며(<see cref="AssistantVisibleDocument"/>)
/// 회색이 아니다(<see cref="ICommandRegistry.CanExecute"/>). UI 스레드에서 부른다.
/// </summary>
internal sealed partial class AssistantMenuCommands(CommandShell shell, IServiceProvider services)
{
    /// <summary>도구 창을 모두 기본 배치로 되돌리는 명령.</summary>
    internal const string ResetLayout = "oranda.view.resetLayout";

    /// <summary>늦게 바뀌는 상태(결과 열 필터처럼 처리기가 기다리지 않는 것)를 기다리는 시간.</summary>
    private static readonly TimeSpan StateWait = TimeSpan.FromSeconds(1);

    /// <summary>처리기가 시작만 시킨 일(<see cref="AssistantStartedWork"/>)이 끝나기를 기다리는 시간. 처리기를 기다리는 시간과 같다.</summary>
    private static readonly TimeSpan WorkWait = TimeSpan.FromSeconds(2);

    /// <summary>
    /// 처리기가 활성 문서의 이 화면에만 동작하는 명령. 화면이 다른 탭 뒤에 있으면 처리기는 아무 일도 하지 않고 끝나므로, 먼저 그 탭을 앞으로 가져온다.
    /// </summary>
    private static readonly Dictionary<string, Type> NeedsActiveScreen = new(StringComparer.Ordinal)
    {
        ["oranda.monitor.refresh"] = typeof(SessionMonitorViewModel),
        ["oranda.monitor.toggleAutoRefresh"] = typeof(SessionMonitorViewModel),
        ["oranda.monitor.toggleDelta"] = typeof(SessionMonitorViewModel),
        ["oranda.monitor.blockingTree"] = typeof(SessionMonitorViewModel),
        ["oranda.monitor.sessionDetail"] = typeof(SessionMonitorViewModel),
        ["oranda.tuning.indexCandidates"] = typeof(TuningAssistantViewModel),
        ["oranda.tuning.rewriteCandidates"] = typeof(TuningAssistantViewModel),
    };

    private DockWorkspace? Docking => (services.GetService(typeof(IShellUi)) as IShellUi)?.Docking;

    /// <summary>앞에 있는 문서에 포커스가 있는 것처럼 답하는 문맥 키(활성 조건과 처리기가 같이 본다).</summary>
    private IContextKeys Keys => Docking is { } docking ? AssistantVisibleDocument.Keys(shell.Keys, docking) : shell.Keys;

    /// <summary>셸이 아직 안 붙었으면 null.</summary>
    public static AssistantMenuCommands? From(IServiceProvider services) =>
        CommandShell.From(services) is { } shell ? new AssistantMenuCommands(shell, services) : null;

    /// <summary>id·별칭으로 명령을, 없으면 도구 창을 찾는다.</summary>
    public AssistantMenuItem? Find(string idOrAlias)
    {
        var id = idOrAlias.Trim();
        if (shell.Registry.Find(id) is { } command)
        {
            return new AssistantMenuItem(command.Id, shell.Text.Title(command), MenuPath(command, shell.Text), AssistantCommandGrades.Grade(command.Id), command);
        }

        return AssistantToolWindows.Find(id, services) is { } panel
            ? new AssistantMenuItem(panel.Id, shell.Text.Title(panel), AssistantToolWindows.MenuPath(panel, shell.Text), AssistantCommandGrades.Grade(panel.Id), null)
            : null;
    }

    /// <summary>메뉴 막대의 자리. 오른쪽 클릭에만 놓여 「결과」·「데이터베이스」 메뉴에 비치는 명령도 그 자리를 준다. 메뉴에 없으면 null.</summary>
    public static string? MenuPath(CommandDefinition command, IShellText text) =>
        CommandCatalog.MenuPath(command, text) ?? PathIn(MenuModelBuilder.BuildMenuBar([command], text, _ => null, []), command.Id);

    /// <summary>화면에 보이는 단축키 글. 없으면 null.</summary>
    public string? Shortcut(AssistantMenuItem item) =>
        KeyBindingTable.ForScreen((services.GetService(typeof(KeymapService)) as KeymapService)?.ShortcutText(item.Id));

    /// <summary>지금 쓸 수 없는 까닭(메뉴의 이유 툴팁과 같은 문구). 쓸 수 있으면 null.</summary>
    public string? WhyNotUsable(AssistantMenuItem item)
    {
        if (item.Command is not { } command)
        {
            return null;
        }

        var keys = Keys;
        var phrase = DbmsServiceKeys.WrapPhrase(DbmsFeatureKeys.WrapPhrase(shell.Text.TryLookup));
        if (!MenuVisibility.InScope(command.When, keys))
        {
            // 포커스 키마다 정해 둔 탭 조건(MenuVisibility.TabScopes) 가운데 지금 거짓인 것의 문구: 「SQL 편집기 탭에서 쓸 수 있습니다」
            var where = Words().Matches(command.When!).Select(m => MenuVisibility.TabScopes.GetValueOrDefault(m.Value))
                .Select(scope => MenuVisibility.Reason(scope, keys, phrase)).FirstOrDefault(r => r is not null);
            return where is null ? AssistantCommandText.L(AssistantCommandText.TabNotOpen) : AssistantCommandText.F(AssistantCommandText.TabNotOpenWhere, where);
        }

        if (WhyNotOnFrontDocument(item) is { } document)
        {
            return document;
        }

        return shell.Registry.CanExecute(command.Id, keys)
            ? null
            : MenuVisibility.Reason(command.Enablement, keys, phrase) ?? AssistantCommandText.L(AssistantCommandText.NotUsableNow);
    }

    /// <summary>앞에 있는 문서에 쓸 수 없는 명령이면 그 까닭과 앞으로 가져올 탭. 아니면 null.</summary>
    public string? WhyNotOnFrontDocument(AssistantMenuItem item) =>
        item.Command is { } command && Docking is { } docking ? AssistantVisibleDocument.WhyNot(command, docking) : null;

    /// <summary>켜고 끄는 명령의 지금 상태(<see cref="AssistantToggleStates"/>). 아니면 null.</summary>
    public string? State(AssistantMenuItem item) => AssistantToggleStates.Read(item.Id, services);

    /// <summary>카드의 「실행」: 카드를 남긴 뒤 바뀌었을 수 있으므로 id 로 다시 찾고 등급·지금 상태·쓸 수 있는지를 다시 본다.</summary>
    public static Task<AssistantRunResult> RunConfirmedAsync(IServiceProvider services, string id, string? wanted, CancellationToken ct) =>
        From(services) is { } menu && menu.Find(id) is { Grade: not AssistantCommandGrade.UserOnly } item
            ? menu.RunAsync(item, wanted, confirmed: true, ct)
            : Task.FromResult(NotUsable(null));

    /// <summary>쓸 수 있는지 보고 메뉴와 같은 길로 실행한다. 도구 창은 열기만 하고 닫지 않는다.</summary>
    /// <param name="item"><see cref="Find"/> 가 준 항목.</param>
    /// <param name="wanted">켜고 끄는 명령의 원하는 상태(켬·끔). 이미 그 상태면 실행하지 않는다. 말하지 않았으면 null(메뉴처럼 뒤집기만 한다).</param>
    /// <param name="confirmed">사람이 카드에서 「실행」 을 눌렀다. 아니면 확인 등급은 실행하지 않는다.</param>
    /// <param name="ct">기다림을 끊는다. 이미 시작한 명령은 끊지 않는다.</param>
    public async Task<AssistantRunResult> RunAsync(AssistantMenuItem item, string? wanted, bool confirmed, CancellationToken ct)
    {
        try
        {
            if (wanted is not null && State(item) == wanted)
            {
                return new AssistantRunResult(AssistantRunStatus.AlreadyThere, State: wanted);
            }

            if (WhyNotUsable(item) is { } reason)
            {
                return NotUsable(reason);
            }

            var docking = Docking;
            if (item.Command is not { } command)
            {
                return docking?.ShowTool(item.Id) == true ? new AssistantRunResult(AssistantRunStatus.Done) : NotUsable(null);
            }

            if (docking is not null)
            {
                if (!BringForward(command.Id, docking))
                {
                    return NotUsable(null);
                }

                AssistantVisibleDocument.Align(command, docking);
            }

            var before = State(item);
            var watch = AssistantStartedWork.Watch(command.Id, AssistantVisibleDocument.VisibleResult(docking)?.Pane);
            var run = await ExecuteAsync(command.Id, confirmed, ct).ConfigureAwait(true);
            if (!run.Ran)
            {
                return NotUsable(WhyNotUsable(item));
            }

            if (run.Pending is { } pending)
            {
                var now = State(item);
                return new AssistantRunResult(AssistantRunStatus.Done, State: SameState(now, before) ? AssistantToggleStates.Unknown : now, Running: true)
                {
                    Pending = watch is null ? pending : ThenAsync(pending, watch),
                };
            }

            if (watch is not null)
            {
                if (watch() is not { } rest)
                {
                    return new AssistantRunResult(AssistantRunStatus.Done, Running: true); // 알 수 없으면 끝났다고 하지 않는다
                }

                if (await Task.WhenAny(rest, Task.Delay(WorkWait, CancellationToken.None)).ConfigureAwait(true) != rest)
                {
                    return new AssistantRunResult(AssistantRunStatus.Done, Running: true) { Pending = rest };
                }

                await rest.ConfigureAwait(true); // 되지 않았으면 예외: 아래에서 실패로 알린다
                return new AssistantRunResult(AssistantRunStatus.Done);
            }

            var state = await StateAfterAsync(command.Id, before).ConfigureAwait(true);
            if (command.Id == AssistantToggleStates.FreezeColumns)
            {
                // 다른 열을 고른 채 풀면 고정한 자리만 그 열로 옮겨진다. 같은 열에서 한 번 더 부르면 풀린다.
                if (wanted == AssistantToggleStates.Off && state == AssistantToggleStates.On && (await ExecuteAsync(command.Id, confirmed, ct).ConfigureAwait(true)).Ran)
                {
                    state = State(item);
                }

                var missed = wanted is not null && state is AssistantToggleStates.On or AssistantToggleStates.Off && state != wanted;
                return new AssistantRunResult(missed ? AssistantRunStatus.Unchanged : AssistantRunStatus.Done, State: state);
            }

            if (!SameState(state, before))
            {
                return new AssistantRunResult(AssistantRunStatus.Done, State: state);
            }

            return command.Id == AssistantToggleStates.ColumnFilter
                ? new AssistantRunResult(AssistantRunStatus.Done, State: AssistantToggleStates.Unknown) // 아직 바뀌는 중일 수 있다
                : new AssistantRunResult(AssistantRunStatus.Unchanged, State: state);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Trace.TraceError("AI 대화가 부른 명령 '{0}' 실행 중 예외: {1}", item.Id, ex);
            return new AssistantRunResult(AssistantRunStatus.Failed);
        }
    }

    /// <summary>메뉴와 같은 길로 한 번 실행한다. <c>Ran</c> = 그 사이 쓸 수 없게 되어 실행하지 않았으면 거짓, <c>Pending</c> = 아직 끝나지 않은 실행.</summary>
    private async Task<(bool Ran, Task? Pending)> ExecuteAsync(string id, bool confirmed, CancellationToken ct)
    {
        var run = await new AgentCommandRunner(shell.Registry, Keys, AssistantCommandGrades.ForRunner).RunAsync(
            id,
            (_, _) => Task.FromResult(confirmed ? CommandConfirmAnswer.Accepted : CommandConfirmAnswer.Rejected),
            ct).ConfigureAwait(true);
        return (run.Refusal == CommandRefusal.None && run.Status is CommandRunStatus.Done or CommandRunStatus.Confirmed, run.Running);
    }

    /// <summary>처리기가 끝난 뒤 시킨 일까지 끝나기를 기다린다. 둘 가운데 하나라도 실패하면 예외로 끝난다.</summary>
    private static async Task ThenAsync(Task pending, Func<Task?> watch)
    {
        await pending.ConfigureAwait(true);
        await (watch() ?? Task.CompletedTask).ConfigureAwait(true);
    }

    private static AssistantRunResult NotUsable(string? reason) =>
        new(AssistantRunStatus.NotUsable, reason ?? AssistantCommandText.L(AssistantCommandText.NotUsableNow));

    private static bool BringForward(string id, DockWorkspace docking)
    {
        if (!NeedsActiveScreen.TryGetValue(id, out var screen) || screen.IsInstanceOfType(docking.ActiveDocument?.Panel))
        {
            return true;
        }

        if (docking.Documents.FirstOrDefault(d => screen.IsInstanceOfType(d.Panel)) is not { } document)
        {
            return false;
        }

        docking.Activate(document);
        return true;
    }

    /// <summary>켬·끔을 읽었는데 실행 전과 같다.</summary>
    private static bool SameState(string? state, string? before) => state is AssistantToggleStates.On or AssistantToggleStates.Off && state == before;

    private async Task<string?> StateAfterAsync(string id, string? before)
    {
        var started = Stopwatch.GetTimestamp();
        var state = AssistantToggleStates.Read(id, services);
        while (SameState(state, before) && id != AssistantToggleStates.FreezeColumns && Stopwatch.GetElapsedTime(started) < StateWait)
        {
            await Task.Delay(25, CancellationToken.None).ConfigureAwait(true);
            state = AssistantToggleStates.Read(id, services);
        }

        return state;
    }

    private static string? PathIn(IEnumerable<MenuNode> nodes, string id)
    {
        foreach (var node in nodes)
        {
            if (node.CommandId == id)
            {
                return node.Title;
            }

            if (PathIn(node.Children, id) is { } rest)
            {
                return node.Title + CommandCatalog.PathSeparator + rest;
            }
        }

        return null;
    }

    [GeneratedRegex(@"\w+", RegexOptions.CultureInvariant)]
    private static partial Regex Words();
}
