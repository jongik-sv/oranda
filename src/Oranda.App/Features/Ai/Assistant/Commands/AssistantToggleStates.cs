using System;
using System.Collections.Generic;
using System.Linq;
using Oranda.App.Features.Execution;
using Oranda.App.Features.LockMonitor;
using Oranda.App.Features.SessionMonitor;
using Oranda.App.Shell;
using Oranda.Core.Events;

namespace Oranda.App.Features.Ai.Assistant.Commands;

/// <summary>
/// 켜고 끄는 명령의 지금 상태. 화면이 쓰는 값을 그대로 읽고, 읽을 수 없으면 짐작하지 않고 <see cref="Unknown"/> 이다.
/// <para>
/// <c>oranda.exec.toggleStatistics</c> 는 앱이 마지막으로 부탁한 방향만 기억하고(세션이 거절하거나 스크립트의 <c>SET STATISTICS</c> 로 바뀔 수 있다)
/// 세션의 실제 값을 내주지 않으므로, <c>oranda.plsql.toggleSpecBody</c> 는 켬·끔이 아니라 명세·본문 오가기이므로 <see cref="Unknown"/> 이다.
/// </para>
/// UI 스레드에서 부른다(결과 그리드·도킹 상태를 읽는다).
/// </summary>
public static class AssistantToggleStates
{
    public const string On = "on";
    public const string Off = "off";
    public const string Unknown = "unknown";

    /// <summary>이름과 달리 켜고 끄는 명령: 고른 열까지 고정하고, 같은 열에서 다시 부르면 푼다. 다른 열에서 부르면 켜진 채 자리만 바뀐다.</summary>
    internal const string FreezeColumns = "oranda.grid.freezeColumns";

    /// <summary>끌 때 걸린 열 필터를 먼저 지우므로 늦게 바뀌고, 반영하지 않은 편집이 있으면 바뀌지 않는다.</summary>
    internal const string ColumnFilter = "oranda.grid.toggleColumnFilter";

    private static readonly Dictionary<string, Func<IServiceProvider, bool?>> Readers = new(StringComparer.Ordinal)
    {
        ["oranda.exec.toggleDbmsOutput"] = s => Execution(s)?.DbmsOutputEnabled,
        ["oranda.exec.toggleBlankLineDelimiter"] = s => Execution(s)?.BlankLineDelimiter,
        // 사람만 켜고 끈다(AssistantCommandGrade.UserOnly). 지금 켜져 있는지는 찾기 결과로 답할 수 있게 읽는다.
        ["oranda.txn.toggleAutoCommit"] = s => Execution(s)?.AutoCommit,
        ["oranda.window.toggleResultPane"] = s => Docking(s)?.IsToolVisible(ExecutionController.ResultsPanelId), // 메뉴의 체크 표시와 같은 값
        ["oranda.grid.toggleTextMode"] = s => Result(s)?.Pane?.Model?.IsTextMode,
        ["oranda.grid.toggleRepeatHide"] = s => Result(s)?.Pane?.Model?.HideRepeatedValues,
        ["oranda.grid.toggleFilterBar"] = s => Result(s)?.Pane?.IsFilterBarVisible,
        ["oranda.grid.toggleQuickFilter"] = s => Result(s)?.Pane?.IsQuickFilterVisible,
        [FreezeColumns] = s => Result(s)?.Pane?.Model is { } grid ? grid.FrozenCount > 0 : null,
        [ColumnFilter] = s => Result(s)?.Pane?.ColumnFilterEnabled,
        ["oranda.grid.pinResultTab"] = s => Result(s)?.IsPinned,
        ["oranda.monitor.toggleAutoRefresh"] = s => OpenPanel<SessionMonitorViewModel>(s)?.AutoRefresh,
        ["oranda.monitor.toggleDelta"] = s => OpenPanel<SessionMonitorViewModel>(s)?.DeltaMode,
        [LockMonitorCommands.ToggleAutoRefresh] = s => OpenPanel<LockMonitorViewModel>(s)?.AutoRefresh,
        [LockMonitorCommands.ShowHistory] = s => OpenPanel<LockMonitorViewModel>(s)?.ShowHistoryStrip, // 이름과 달리 이력 띠를 보였다 감췄다 한다
    };

    /// <summary><see cref="On"/>·<see cref="Off"/>·<see cref="Unknown"/>. 켜고 끄는 명령이 아니면 null. 정식 id 로 묻는다.</summary>
    public static string? Read(string id, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(services);
        if (Readers.TryGetValue(id, out var read))
        {
            return read(services) switch
            {
                true => On,
                false => Off,
                null => Unknown,
            };
        }

        return id[(id.LastIndexOf('.') + 1)..].StartsWith("toggle", StringComparison.Ordinal) ? Unknown : null;
    }

    private static ExecutionState? Execution(IServiceProvider services) =>
        services.GetService(typeof(IEventBus)) is IEventBus bus ? ExecutionState.For(bus) : null;

    private static Shell.Docking.DockWorkspace? Docking(IServiceProvider services) => (services.GetService(typeof(IShellUi)) as IShellUi)?.Docking;

    /// <summary>모니터 명령이 적용될 화면: 앞에 있는 것, 없으면 앞으로 가져올 것.</summary>
    private static T? OpenPanel<T>(IServiceProvider services)
        where T : class =>
        Docking(services) is { } docking ? AssistantVisibleDocument.FrontFirst(docking).Select(d => d.Panel).OfType<T>().FirstOrDefault() : null;

    /// <summary>그리드 명령이 적용될 보이는 결과.</summary>
    private static ResultTabItem? Result(IServiceProvider services) => AssistantVisibleDocument.VisibleResult(Docking(services));
}
