using System;
using System.Linq;
using Oranda.App.Features.Ai.External.Commands;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.Execution;
using Oranda.App.Features.PlsqlWorkspace;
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
                : rule.Result ? ResultTarget(docking, document)
                : DocumentTarget(docking, document, rule.Whole);
        }

        return rule?.Tool == SchemaBrowserPanel ? NodeTarget(docking)
            : CommandGradeTable.Scope(command.Id) != CommandScope.None && services is ServiceContainer container ? ConnectionTarget(command.Id, docking, container)
            : null;
    }

    /// <param name="whole">안쪽 탭이 아니라 작업 공간 전체에 쓰는 명령이다.</param>
    private static AssistantCommandTarget DocumentTarget(DockWorkspace docking, PanelDocument document, bool whole)
    {
        var tab = whole ? null : InnerTab(document.Panel);
        return new AssistantCommandTarget(tab ?? document.Panel, PathOf(document, tab), () => TabAway(docking, document.Panel, tab));
    }

    private static AssistantCommandTarget? ResultTarget(DockWorkspace docking, PanelDocument document)
    {
        if (VisibleResult(docking) is not { } result || FrontTab(docking) is not { } tab)
        {
            return null;
        }

        return new AssistantCommandTarget(result, PathOf(document, tab) + PathSeparator + result.Title, () =>
            !ReferenceEquals(FrontTab(docking), tab) ? TabAway(docking, document.Panel, tab)
            : (tab.ResultPane as ResultTabsViewModel)?.Tabs.Contains(result) == true ? Away(result.Title)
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
                ? new AssistantCommandTarget(profile, router.ProfileName(profile) ?? "?", () => AssistantCommandText.L(AssistantCommandText.TargetConnectionChanged))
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
