using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Oranda.App.Features.Ai.External.Commands;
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

    /// <summary>카드를 남길 때 읽던 켬·끔을 이제 읽을 수 없어 실행하지 않았다. 카드가 그렇게 말하고 다시 묻는다.</summary>
    AskAgain,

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

    /// <summary><see cref="Reason"/> 이 앞 화면 규칙의 까닭이면 모델에게 줄 영어 꼴(<see cref="AssistantMenuCommands.ForAgent"/>). 아니면 null.</summary>
    public FrontRefusal? Front { get; init; }
}

/// <summary>
/// 앱 안 대화가 메뉴 항목을 찾고, 쓸 수 있는지 보고, 실행하는 길. 도구(<see cref="RunMenuCommandHandler"/>)와 확인 카드(<see cref="AssistantCommandCard"/>)가 같이 쓴다.
/// 쓸 수 있다 = 모달 창이 떠 있지 않고 메뉴가 보이고(<see cref="MenuVisibility.InScope"/>) 앞에 있는 문서에 쓰는 명령이며(<see cref="AssistantVisibleDocument"/>)
/// 회색이 아니다(<see cref="ICommandRegistry.CanExecute"/>). UI 스레드에서 부른다.
/// </summary>
internal sealed partial class AssistantMenuCommands(CommandShell shell, IServiceProvider services, bool named)
{
    /// <summary>도구 창을 모두 기본 배치로 되돌리는 명령.</summary>
    internal const string ResetLayout = "oranda.view.resetLayout";

    private const string ChatPanel = "oranda.panel.aiChat";

    /// <summary>
    /// 커서 자리의 이름으로 DB 객체를 찾는 명령. 찾기는 DB 를 읽어 2초를 넘길 수 있고 대화상자를 열지 않으므로 <see cref="LookupWait"/> 까지 기다린다:
    /// 늦게 「찾지 못했다」·「오류」 로 끝나도 대화가 듣는다(ai-menu-help 후속).
    /// </summary>
    private static readonly FrozenSet<string> LooksUpObjects = new[]
    {
        "oranda.nav.goToDefinition", "oranda.nav.describeObject", "oranda.schema.reveal",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>객체를 찾는 명령(<see cref="LooksUpObjects"/>)을 기다리는 시간. 넘기면 「시작했다」 로 답한다(시험이 바꾼다).</summary>
    internal TimeSpan LookupWait { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>늦게 바뀌는 상태(결과 열 필터처럼 처리기가 기다리지 않는 것)를 기다리는 시간.</summary>
    private static readonly TimeSpan StateWait = TimeSpan.FromSeconds(1);

    /// <summary>처리기가 시작만 시킨 일(<see cref="AssistantStartedWork"/>)이 끝나기를 기다리는 시간. 처리기를 기다리는 시간과 같다.</summary>
    private static readonly TimeSpan WorkWait = TimeSpan.FromSeconds(2);

    /// <summary>주 창 위에 모달 창이 떠 있다: 사람도 메뉴를 쓸 수 없다.</summary>
    private bool IsModalOpen => (services.GetService(typeof(ShellController)) as ShellController)?.MainWindow is { } window && HasModal(window);

    private static bool HasModal(Window window) => window.OwnedWindows.Any(w => w.IsVisible && (w.IsDialog || HasModal(w)));

    private DockWorkspace? Docking => (services.GetService(typeof(IShellUi)) as IShellUi)?.Docking;

    /// <summary>앞에 있는 문서에 포커스가 있는 것처럼 답하는 문맥 키(활성 조건과 처리기가 같이 본다).</summary>
    private IContextKeys Keys => Docking is { } docking ? AssistantVisibleDocument.Keys(shell.Keys, docking) : shell.Keys;

    /// <summary>셸이 아직 안 붙었으면 null.</summary>
    /// <param name="services">앱의 서비스.</param>
    /// <param name="named">쓸 수 없는 까닭에 탭의 제목을 적는다. 사람만 보는 카드만 켠다: 도구의 결과는 허용 수준과 상관없이 AI 로 나간다.</param>
    public static AssistantMenuCommands? From(IServiceProvider services, bool named = false) =>
        CommandShell.From(services) is { } shell ? new AssistantMenuCommands(shell, services, named) : null;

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
        if (IsModalOpen)
        {
            return AssistantCommandText.L(AssistantCommandText.ModalOpen);
        }

        if (item.Command is not { } command)
        {
            return null;
        }

        // 메뉴의 이유보다 먼저: 메뉴는 화면이 열려 있는지를 화면마다 가르지 않는다(모니터 셋).
        var keys = Keys;
        if (Docking is { } docking && (AssistantVisibleDocument.WhyNot(command, docking, named) ?? AssistantVisibleDocument.WhyNotConnected(command, keys, docking)) is { } document)
        {
            return document;
        }

        var phrase = DbmsServiceKeys.WrapPhrase(DbmsFeatureKeys.WrapPhrase(shell.Text.TryLookup));
        if (!MenuVisibility.InScope(command.When, keys))
        {
            // 포커스 키마다 정해 둔 탭 조건(MenuVisibility.TabScopes) 가운데 지금 거짓인 것의 문구: 「SQL 편집기 탭에서 쓸 수 있습니다」
            var where = Words().Matches(command.When!).Select(m => MenuVisibility.TabScopes.GetValueOrDefault(m.Value))
                .Select(scope => MenuVisibility.Reason(scope, keys, phrase)).FirstOrDefault(r => r is not null);
            return where is null ? AssistantCommandText.L(AssistantCommandText.TabNotOpen) : AssistantCommandText.F(AssistantCommandText.TabNotOpenWhere, where);
        }

        return !shell.Registry.CanExecute(command.Id, keys)
            ? MenuVisibility.Reason(command.Enablement, keys, phrase) ?? AssistantCommandText.L(AssistantCommandText.NotUsableNow)
            : AssistantIdleCommands.Why(command.Id, Docking, services) is { } idle ? AssistantCommandText.L(idle) : null;
    }

    /// <summary>앞에 있는 문서에 쓸 수 없는 명령이면 그 까닭과 앞으로 가져올 탭. 아니면 null.</summary>
    public string? WhyNotOnFrontDocument(AssistantMenuItem item) =>
        item.Command is { } command && Docking is { } docking ? AssistantVisibleDocument.WhyNot(command, docking, named) : null;

    /// <summary>
    /// 쓸 수 없는 까닭(<paramref name="reason"/>, 화면 언어)이 지금 앞 화면 규칙의 것(<see cref="WhyNotOnFrontDocument"/>)이면 모델에게 줄 영어 꼴(<see cref="FrontRefusal"/>).
    /// 모달 창·접속·메뉴 조건 같은 다른 까닭이면 null. 까닭을 구한 바로 그때 부른다(맞추기·실행이 앞에 있는 것을 바꾼다).
    /// </summary>
    public FrontRefusal? ForAgent(AssistantMenuItem item, string? reason) =>
        reason is not null && item.Command is { } command && Docking is { } docking && reason == AssistantVisibleDocument.WhyNot(command, docking, named)
            ? AssistantVisibleDocument.WhyNotForAgent(command, docking)
            : null;

    /// <summary>켜고 끄는 명령의 지금 상태(<see cref="AssistantToggleStates"/>). 아니면 null.</summary>
    public string? State(AssistantMenuItem item) => AssistantToggleStates.Read(item.Id, services);

    /// <summary>이미 원하는 상태이거나 이미 그렇게 정렬되어 있어 실행할 것이 없다.</summary>
    public bool IsAlreadyThere(AssistantMenuItem item, string? wanted) =>
        (wanted is not null && State(item) == wanted) || AssistantIdleCommands.IsAlreadySorted(item.Id, AssistantVisibleDocument.VisibleResult(Docking)?.Pane?.Model);

    /// <summary>실행하면 열려 있는 튜닝 도우미의 다른 문장의 벤치마크가 사라진다. 바로 실행하는 명령이어도 먼저 묻는다.</summary>
    public bool ClearsBenchmark(AssistantMenuItem item) => AssistantOpenBenchmark.Find(item.Id, Docking, services) is { IsForFrontStatement: false };

    /// <summary>지금 실행하면 적용될 대상(<see cref="AssistantVisibleDocument.TargetOf"/>). 대상이 하나뿐인 명령이면 null.</summary>
    public AssistantCommandTarget? Target(AssistantMenuItem item) =>
        item.Command is { } command && Docking is { } docking ? AssistantVisibleDocument.TargetOf(command, docking, services) : null;

    /// <summary>
    /// 카드의 「실행」: 카드를 남긴 뒤 바뀌었을 수 있으므로 id 로 다시 찾고 등급·대상·지금 상태·쓸 수 있는지를 다시 본다.
    /// 대상이 카드의 것(<paramref name="target"/>)과 다르면 다른 것은 보지 않고 실행하지 않는다.
    /// </summary>
    private static Task<AssistantRunResult> RunConfirmedAsync(
        IServiceProvider services, string id, string? wanted, bool askIfUnknown, AssistantCommandTarget? target, CancellationToken ct)
    {
        if (From(services, named: true) is not { } menu || menu.Find(id) is not { Grade: not AssistantCommandGrade.UserOnly } item)
        {
            return Task.FromResult(NotUsable(null));
        }

        return AssistantCommandTarget.WhyMoved(target, menu.Target(item)) is { } moved
            ? Task.FromResult(NotUsable(moved))
            : askIfUnknown && menu.State(item) == AssistantToggleStates.Unknown && menu.WhyNotUsable(item) is null
            ? Task.FromResult(new AssistantRunResult(AssistantRunStatus.AskAgain))
            : menu.RunAsync(item, wanted, confirmed: true, ct);
    }

    /// <summary>카드의 「실행」 이 부를 일. 상태를 읽지 못하게 되었다고 한 번 말한 뒤 다시 누르면 실행한다.</summary>
    /// <param name="stateKnown">카드를 남길 때 켜고 끄는 상태를 읽었다(읽지 못했으면 카드가 이미 그렇게 말했다).</param>
    public static Func<CancellationToken, Task<AssistantRunResult>> OnConfirm(IServiceProvider services, string id, string? wanted, bool stateKnown, AssistantCommandTarget? target)
    {
        var askIfUnknown = stateKnown && wanted is not null;
        return async token =>
        {
            var result = await RunConfirmedAsync(services, id, wanted, askIfUnknown, target, token).ConfigureAwait(true);
            askIfUnknown &= result.Status != AssistantRunStatus.AskAgain;
            return result;
        };
    }

    /// <summary>쓸 수 있는지 보고 메뉴와 같은 길로 실행한다. 도구 창은 열기만 하고 닫지 않는다.</summary>
    /// <param name="item"><see cref="Find"/> 가 준 항목.</param>
    /// <param name="wanted">켜고 끄는 명령의 원하는 상태(켬·끔). 이미 그 상태면 실행하지 않는다. 말하지 않았으면 null(메뉴처럼 뒤집기만 한다).</param>
    /// <param name="confirmed">사람이 카드에서 「실행」 을 눌렀다. 아니면 확인 등급은 실행하지 않는다.</param>
    /// <param name="ct">기다림을 끊는다. 이미 시작한 명령은 끊지 않는다.</param>
    public async Task<AssistantRunResult> RunAsync(AssistantMenuItem item, string? wanted, bool confirmed, CancellationToken ct)
    {
        try
        {
            if (IsAlreadyThere(item, wanted))
            {
                return new AssistantRunResult(AssistantRunStatus.AlreadyThere, State: wanted);
            }

            if (WhyNotUsable(item) is { } reason)
            {
                return NotUsable(reason) with { Front = ForAgent(item, reason) };
            }

            var docking = Docking;
            if (item.Command is not { } command)
            {
                return docking?.ShowTool(item.Id) == true ? new AssistantRunResult(AssistantRunStatus.Done) : NotUsable(null);
            }

            if (AssistantOpenBenchmark.Find(command.Id, docking, services) is { IsForFrontStatement: true } open)
            {
                docking!.Activate(open.Document); // 같은 문장의 벤치마크가 있다: 다시 읽으면 지워지므로 앞으로 가져오기만 한다
                return new AssistantRunResult(AssistantRunStatus.Done);
            }

            if (docking is not null)
            {
                AssistantVisibleDocument.Align(command, docking);
                if (!await AssistantVisibleDocument.IsToolReadyAsync(command, services).ConfigureAwait(true))
                {
                    return NotUsable(AssistantCommandText.L(AssistantCommandText.BrowserNotOpen));
                }
            }

            var before = State(item);
            var work = AssistantStartedWork.Watch(command.Id, AssistantVisibleDocument.WorksOnResult(command) ? AssistantVisibleDocument.VisibleResult(docking)?.Pane : null);
            var run = await ExecuteAsync(command.Id, confirmed, ct).ConfigureAwait(true);
            if (!run.Ran)
            {
                work?.Dispose();
                var after = WhyNotUsable(item);
                return NotUsable(after) with { Front = ForAgent(item, after) };
            }

            if (command.Id == ResetLayout)
            {
                docking?.ShowTool(ChatPanel); // 기본 배치에는 대화 창이 없다. 창의 뷰 모델은 남아 있어 같은 대화가 이어진다
            }

            if (run.Pending is { } pending)
            {
                var now = State(item);
                return new AssistantRunResult(AssistantRunStatus.Done, State: SameState(now, before) ? AssistantToggleStates.Unknown : now, Running: true)
                {
                    Pending = work is null ? pending : ThenAsync(pending, work),
                };
            }

            if (work is not null)
            {
                var rest = work.Finish();
                if (await Task.WhenAny(rest, Task.Delay(WorkWait, CancellationToken.None)).ConfigureAwait(true) != rest)
                {
                    return new AssistantRunResult(AssistantRunStatus.Done, Running: true) { Pending = rest };
                }

                await rest.ConfigureAwait(true); // 되지 않았으면 예외: 아래에서 까닭이나 실패로 알린다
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
                ? new AssistantRunResult(AssistantRunStatus.Done, State: AssistantToggleStates.Unknown, Running: true) // 열 필터를 지우는 중일 수 있다
                : new AssistantRunResult(AssistantRunStatus.Unchanged, State: state);
        }
        catch (AssistantNotDoneException ex)
        {
            return NotUsable(ex.Message);
        }
        catch (AssistantFailedException)
        {
            return new AssistantRunResult(AssistantRunStatus.Failed); // 오류는 화면에 보였다
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Trace.TraceError("AI 대화가 부른 명령 '{0}' 실행 중 예외: {1}", item.Id, ex);
            return new AssistantRunResult(AssistantRunStatus.Failed);
        }
    }

    /// <summary>
    /// 메뉴와 같은 길로 한 번 실행한다. <c>Ran</c> = 그 사이 쓸 수 없게 되어 실행하지 않았으면 거짓, <c>Pending</c> = 아직 끝나지 않은 실행.
    /// 처리기가 되지 않았다고 하면(<see cref="INotDoneListener"/>) <see cref="AssistantNotDoneException"/>, 서버 오류로 실패했다고 하면 <see cref="AssistantFailedException"/> 이다.
    /// 늦게 그러면 <c>Pending</c> 이 그 예외로 끝난다.
    /// </summary>
    private async Task<(bool Ran, Task? Pending)> ExecuteAsync(string id, bool confirmed, CancellationToken ct)
    {
        var keys = Keys;
        var runner = LooksUpObjects.Contains(id)
            ? new AgentCommandRunner(shell.Registry, keys, AssistantCommandGrades.ForRunner) { StartWait = LookupWait }
            : new AgentCommandRunner(shell.Registry, keys, AssistantCommandGrades.ForRunner);
        var run = await runner.RunAsync(
            id,
            (_, _) => Task.FromResult(confirmed ? CommandConfirmAnswer.Accepted : CommandConfirmAnswer.Rejected),
            ct).ConfigureAwait(true);
        if (run.Running is null)
        {
            ThrowIfNotDone(keys);
        }

        return (run.Refusal == CommandRefusal.None && run.Status is CommandRunStatus.Done or CommandRunStatus.Confirmed, run.Running is { } running ? CheckAsync(running, keys) : null);
    }

    private static async Task CheckAsync(Task running, IContextKeys keys)
    {
        await running.ConfigureAwait(true);
        ThrowIfNotDone(keys);
    }

    private static void ThrowIfNotDone(IContextKeys keys)
    {
        if (AssistantVisibleDocument.NotDoneReason(keys) is { } reason)
        {
            throw AssistantVisibleDocument.HasFailed(keys) ? new AssistantFailedException(reason) : new AssistantNotDoneException(reason);
        }
    }

    /// <summary>처리기가 끝난 뒤 시킨 일까지 끝나기를 기다린다. 둘 가운데 하나라도 실패하면 예외로 끝난다.</summary>
    private static async Task ThenAsync(Task pending, AssistantStartedWork work)
    {
        using (work)
        {
            await pending.ConfigureAwait(true);
            await work.Finish().ConfigureAwait(true);
        }
    }

    private static AssistantRunResult NotUsable(string? reason) =>
        new(AssistantRunStatus.NotUsable, reason ?? AssistantCommandText.L(AssistantCommandText.NotUsableNow));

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
