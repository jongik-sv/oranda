using System;
using System.Collections.Generic;
using System.Linq;
using Oranda.App.Features.Ai.External.Commands;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.Execution;
using Oranda.App.Features.LockMonitor;
using Oranda.App.Features.PlsqlWorkspace;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Features.SchemaBrowser;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Composition;
using Oranda.App.Shell.Docking;
using Oranda.Core.Sessions;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Ai.Assistant.Commands;

/// <summary>
/// 확인 카드가 밝히고 붙잡는 명령의 대상(탭·결과 탭·접속·고른 객체). 카드를 남긴 뒤 「실행」 을 누를 때까지 사용자가 다른 탭으로 옮길 수 있으므로,
/// 누를 때의 대상이 같지 않으면 실행하지 않는다(설계 2026-12-16 ai-menu-help §3.3).
/// </summary>
/// <param name="Key">같은 대상인지 견주는 값.</param>
/// <param name="Name">화면 언어의 이름. 탭은 창 제목처럼 「문서 / 탭」.</param>
/// <param name="WhyAway">대상이 지금 앞에 없을 때 할 말: 앞으로 가져올 탭의 이름, 또는 닫혔다는 것.</param>
internal sealed record AssistantCommandTarget(object Key, string Name, Func<string> WhyAway)
{
    /// <summary>누르기 전에 알아야 할 것(화면 언어). 없으면 null.</summary>
    public string? Note { get; init; }

    /// <summary>카드의 대상이 지금의 대상과 다르면 실행하지 않는 까닭과 할 일. 같거나 대상이 없는 명령이면 null.</summary>
    public static string? WhyMoved(AssistantCommandTarget? asked, AssistantCommandTarget? now) =>
        asked is null || asked.Key.Equals(now?.Key) ? null : asked.WhyAway();
}

internal static partial class AssistantVisibleDocument
{
    private const string CloseTab = "oranda.file.close";
    private const string Disconnect = "oranda.conn.disconnect";
    private const string Reconnect = "oranda.conn.reconnect";

    /// <summary>보이는 접속의 세션에 켜고 끈다. 바깥 연결의 표(<see cref="CommandGradeTable"/>)에는 화면 명령으로 적혀 있다.</summary>
    private const string Statistics = "oranda.exec.toggleStatistics";

    /// <summary>지금 실행하면 이 명령이 적용될 대상. 창·설정처럼 대상이 하나뿐인 명령이거나 지금 대상이 없으면 null.</summary>
    public static AssistantCommandTarget? TargetOf(CommandDefinition command, DockWorkspace docking, IServiceProvider services)
    {
        var rule = RuleOf(command);
        if (command.Id == CloseTab)
        {
            return docking.ActiveDocument is { } closing ? DocumentTarget(docking, closing, whole: false) : null;
        }

        if (rule is { Front: not Kinds.None })
        {
            var document = docking.ActiveDocument is { } front && (rule.Front & KindOf(front.Panel)) != Kinds.None ? front
                : rule.BringsForward ? docking.Documents.FirstOrDefault(d => (rule.Front & KindOf(d.Panel)) != Kinds.None) : null;
            return document is null ? null
                : rule.Result ? ResultTarget(command.Id, docking, document, services)
                : document.Panel is LockMonitorViewModel locks && command.Id == LockMonitorCommands.ShowLockedRow ? WaiterTarget(docking, document, locks)
                : DocumentTarget(docking, document, rule.Whole);
        }

        return rule?.Tool == SchemaBrowserPanel ? NodeTarget(docking)
            : (CommandGradeTable.Scope(command.Id) != CommandScope.None || command.Id == Statistics) && services is ServiceContainer container ? ConnectionTarget(command.Id, docking, container)
            : null;
    }

    /// <param name="whole">안쪽 탭이 아니라 작업 공간 전체에 쓰는 명령이다.</param>
    private static AssistantCommandTarget DocumentTarget(DockWorkspace docking, PanelDocument document, bool whole)
    {
        var tab = whole ? null : InnerTab(document.Panel);
        return new AssistantCommandTarget(tab ?? document.Panel, PathOf(document, tab), () => TabAway(docking, document.Panel, tab));
    }

    private const string FlashbackAsOf = "oranda.grid.flashback.asOf";
    private const string FlashbackHistory = "oranda.grid.flashback.history";

    [Flags]
    private enum CellPart
    {
        Column = 1,
        Row = 2,
    }

    /// <summary>결과 전체가 아니라 고른 칸에 쓰는 확인 명령과, 그 칸에서 보는 것. 정렬은 열만 본다(<see cref="AssistantStartedWork.IsSort"/>).</summary>
    private static readonly Dictionary<string, CellPart> CellParts = new(StringComparer.Ordinal)
    {
        ["oranda.grid.filterByValue"] = CellPart.Column | CellPart.Row,
        ["oranda.grid.filterExcludeValue"] = CellPart.Column | CellPart.Row,
        ["oranda.grid.filterNullRows"] = CellPart.Column,
        ["oranda.grid.followForeignKey"] = CellPart.Column | CellPart.Row,
        ["oranda.grid.showReferencingRows"] = CellPart.Column | CellPart.Row,
        [FlashbackHistory] = CellPart.Row,
    };

    /// <param name="Session">명령이 조회를 돌릴 접속. 조회하지 않는 명령이거나 접속이 없으면 null.</param>
    /// <param name="Cell">결과 전체에 쓰는 명령이거나 고른 칸이 없으면 null.</param>
    private sealed record ResultKey(ResultTabItem Result, ISession? Session, CellKey? Cell);

    /// <summary>화면의 자리가 아니라 데이터의 칸: 정렬·거르기·열 숨기기로 자리가 바뀌어도 같은 칸이다.</summary>
    /// <param name="Column">열 ordinal. 행만 쓰면 null.</param>
    /// <param name="Row">행과, 그 번호가 뜻을 갖는 모델(다시 조회하면 바뀐다). 열만 쓰면 null.</param>
    private sealed record CellKey(int? Column, (ResultGridModel Grid, long Row)? Row);

    private static AssistantCommandTarget? ResultTarget(string id, DockWorkspace docking, PanelDocument document, IServiceProvider services)
    {
        if (VisibleResult(docking) is not { } result || FrontTab(docking) is not { } tab)
        {
            return null;
        }

        // 접속 서비스가 아직 없으면 접속도 없다. 여기서 만들지 않는다(시작 때 Oracle 을 깨우지 않게).
        var router = services is ServiceContainer container ? SessionRouter.Find(container) : null;
        var session = QuerySession();
        var (cell, cellName) = CellOf(id, result.Pane!.Model!);
        var name = PathOf(document, tab) + PathSeparator + result.Title
            + (cellName is null ? string.Empty : PathSeparator + cellName)
            + (session is null ? string.Empty : ConnectionSeparator + router!.LabelOf(session));
        return new AssistantCommandTarget(new ResultKey(result, session, cell), name, () =>
            !ReferenceEquals(FrontTab(docking), tab) ? TabAway(docking, document.Panel, tab)
            : (tab.ResultPane as ResultTabsViewModel)?.Tabs.Contains(result) != true ? Gone()
            : !ReferenceEquals(VisibleResult(docking), result) ? Away(result.Title)
            : ReferenceEquals(QuerySession(), session) ? AssistantCommandText.L(AssistantCommandText.TargetCellChanged)
            : session is not null && (services.GetService(typeof(IConnectionService)) as IConnectionService)?.IsOpen(session) == true
                ? AssistantCommandText.L(AssistantCommandText.TargetConnectionChanged)
            : Gone());

        // 조회는 누를 때 탭이 묶인 접속에서 돈다. 이어 읽기만 하는 「모두 가져오기」 는 열어 둔 조회를 쓰고, 편집 모드 결과의 「N분 전 값」 은 편집하는 접속에서 읽는다.
        ISession? QuerySession() =>
            id == AssistantStartedWork.FetchAll || (CommandGradeTable.Scope(id) != CommandScope.DataRead && !AssistantStartedWork.IsSort(id)) || router is null ? null
            : id == FlashbackAsOf && result.EditSession is { } edit ? edit.Session
            : router.SessionFor(tab);
    }

    /// <summary>명령이 쓰는 칸과 그 이름. 결과 전체에 쓰는 명령이거나 고른 칸이 없으면 null.</summary>
    private static (CellKey? Cell, string? Name) CellOf(string id, ResultGridModel grid)
    {
        if (AssistantStartedWork.IsSort(id))
        {
            // 정렬은 머리글을 오른쪽 클릭한 열이 고른 칸보다 먼저다. 정렬을 푸는 명령은 열이 없다.
            return AssistantStartedWork.SortOf(id, grid) is { Column: >= 0 and var sorted }
                ? (new CellKey(sorted, null), AssistantCommandText.F(AssistantCommandText.TargetColumn, Short(grid.Columns[sorted].Name)))
                : default;
        }

        var (row, col) = (grid.Active.Row, grid.Active.Col);
        if (!CellParts.TryGetValue(id, out var part) || !grid.HasSelection || col < 0 || col >= grid.VisibleColumns.Count)
        {
            return default;
        }

        var source = grid.SourceRowOf(row);
        var ordinal = grid.VisibleColumns[col];
        var column = Short(grid.Columns[ordinal].Name);
        var number = ResultGridControl.RowNumberText(row);
        var rowKey = (grid, source >= 0 ? source : -1 - row); // 편집 모드에서 더한 행은 질의 결과에 없다
        return part switch
        {
            CellPart.Column => (new CellKey(ordinal, null), AssistantCommandText.F(AssistantCommandText.TargetColumn, column)),
            CellPart.Row => (new CellKey(null, rowKey), AssistantCommandText.F(AssistantCommandText.TargetRow, number)),
            _ => (new CellKey(ordinal, rowKey), AssistantCommandText.F(AssistantCommandText.TargetCell, column, number)),
        };
    }

    /// <summary>「잠긴 행」: 고른 대기 세션이 기다리는 행을 모니터의 접속에서 읽는다.</summary>
    private static AssistantCommandTarget WaiterTarget(DockWorkspace docking, PanelDocument document, LockMonitorViewModel locks)
    {
        var waiter = locks.SelectedPair.Waiter;
        var screen = DocumentTarget(docking, document, whole: false);
        return new AssistantCommandTarget(
            (document.Panel, locks.MonitorSession?.Profile.Id, waiter?.Key),
            screen.Name + (waiter is null ? string.Empty : PathSeparator + waiter.KeyText)
                + (locks.MonitorSession?.Profile is { } profile ? ConnectionSeparator + profile.User + "@" + profile.Name : string.Empty),
            () => docking.Documents.Contains(document) || ReferenceEquals(docking.ActiveDocument, document)
                ? AssistantCommandText.L(AssistantCommandText.TargetWaiterChanged)
                : Gone());
    }

    /// <summary>스키마 브라우저에서 고른 객체. 창이 닫혀 있어도 고른 것은 남아 있고, 실행할 때 창을 먼저 연다.</summary>
    private static AssistantCommandTarget? NodeTarget(DockWorkspace docking) =>
        docking.CreatedToolPanel(SchemaBrowserPanel) is SchemaBrowserViewModel { SelectedNode.Ref: { } node }
            ? new AssistantCommandTarget(node, node.Owner + "." + node.Name, () => AssistantCommandText.L(AssistantCommandText.TargetNodeChanged))
            : null;

    private static AssistantCommandTarget? ConnectionTarget(string id, DockWorkspace docking, ServiceContainer container)
    {
        // 접속 서비스가 아직 없으면 접속도 없다. 여기서 만들지 않는다(시작 때 Oracle 을 깨우지 않게).
        if (SessionRouter.Find(container) is not { } router || container.GetService<IConnectionService>() is not { } connections)
        {
            return null;
        }

        if (id == Reconnect)
        {
            return ConnectionManagerCommands.ReconnectTarget(router) is { } profile
                ? new AssistantCommandTarget(profile, router.ProfileName(profile) ?? "?", () => AssistantCommandText.L(
                    connections.SessionOf(profile) is { } open && !connections.IsSessionBroken(open.Id) ? AssistantCommandText.TargetConnected : AssistantCommandText.TargetConnectionChanged))
                : null;
        }

        if ((id == Disconnect ? ConnectionManagerCommands.DisconnectTarget(router, connections) : router.ShownSession) is not { } session)
        {
            return null;
        }

        string WhyAway() => !connections.IsOpen(session) ? Gone()
            : SqlEditorHost.Current.Tabs.FirstOrDefault(t => ReferenceEquals(router.SessionFor(t), session)) is { } tab && !ReferenceEquals(FrontTab(docking), tab)
                ? Away(tab.Title)
                : AssistantCommandText.L(AssistantCommandText.TargetConnectionChanged);

        var name = router.LabelOf(session);
        if (id != Disconnect)
        {
            return new AssistantCommandTarget(session, name, WhyAway);
        }

        // 접속의 첫 세션이면 더 연 세션까지 모두, 작업 공간이 따로 연 세션이면 그것만 닫힌다(SessionRouter.DisconnectAsync).
        var all = ReferenceEquals(connections.SessionOf(session.Profile.Id), session);
        return new AssistantCommandTarget((session, all), name, WhyAway)
        {
            Note = all
                ? AssistantCommandText.F(AssistantCommandText.DisconnectsAll, connections.SessionsOf(session.Profile.Id).Count)
                : AssistantCommandText.L(AssistantCommandText.DisconnectsOne),
        };
    }

    private const string PathSeparator = " / ";

    /// <summary>대상 이름과 그 일을 할 접속 사이.</summary>
    private const string ConnectionSeparator = " · ";

    /// <summary>안쪽 활성 탭. 안쪽 탭이 없는 문서면 null.</summary>
    private static object? InnerTab(object? panel) => panel switch
    {
        SqlWorkspaceViewModel workspace => workspace.ActiveTab,
        PlsqlWorkspaceViewModel workspace => workspace.ActiveTab,
        _ => null,
    };

    private static string? TitleOf(object? tab) => tab switch
    {
        SqlEditorViewModel sql => sql.Title,
        PlsqlEditor.PlsqlEditorViewModel plsql => plsql.Title,
        _ => null,
    };

    /// <summary>문서 탭의 이름(저장하지 않은 표시 빼고).</summary>
    private static string TitleOf(PanelDocument document) => Short(document.Title.StartsWith("* ", StringComparison.Ordinal) ? document.Title[2..] : document.Title);

    private static string PathOf(PanelDocument document, object? tab) =>
        TitleOf(tab) is { } inner ? TitleOf(document) + PathSeparator + Short(inner) : TitleOf(document);

    /// <summary>대상 탭이 앞에 없다: 앞으로 가져올 탭의 이름, 닫혔으면 닫혔다는 말.</summary>
    private static string TabAway(DockWorkspace docking, object panel, object? tab)
    {
        // 안쪽 탭은 그 사이 다른 작업 공간으로 옮겼을 수 있다.
        var home = tab is SqlEditorViewModel sql ? SqlEditorHost.Current.WorkspaceOf(sql) : panel;
        var document = home is null ? null : docking.Documents.FirstOrDefault(d => ReferenceEquals(d.Panel, home));
        return document is null || (tab is not null && home is PlsqlWorkspaceViewModel plsql && !plsql.Tabs.Contains(tab)) ? Gone()
            : Away(ReferenceEquals(document, docking.ActiveDocument) && TitleOf(tab) is { } inner ? Short(inner) : PathOf(document, tab));
    }

    private static string Away(string tab) => AssistantCommandText.F(AssistantCommandText.TargetBehind, tab);

    private static string Gone() => AssistantCommandText.L(AssistantCommandText.TargetGone);
}
