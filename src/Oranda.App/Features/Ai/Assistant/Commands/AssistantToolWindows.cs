using System;
using System.Collections.Generic;
using System.Linq;
using Oranda.App.Features.Ai.External.Commands;
using Oranda.App.Shell;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Ai.Assistant.Commands;

/// <summary>
/// 「보기 > 도구 창」 메뉴의 창(<c>oranda.panel.*</c>). 명령이 아니라 메뉴가 레지스트리에서 바로 만드는 항목이라 따로 찾는다.
/// 개발 빌드에만 있는 시험 창과 문서 탭 종류는 없는 것으로 본다.
/// </summary>
internal static class AssistantToolWindows
{
    public const string IdPrefix = "oranda.panel.";

    public static IEnumerable<ToolPanelDefinition> All(IServiceProvider services) =>
        (services.GetService(typeof(IToolPanelRegistry)) as IToolPanelRegistry)?.Panels
            .Where(p => p is { Kind: ToolPanelKind.Tool, DevBuildOnly: false }) ?? [];

    public static ToolPanelDefinition? Find(string id, IServiceProvider services) =>
        All(services).FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));

    /// <summary>「보기 > 도구 창 > 이름」.</summary>
    public static string MenuPath(ToolPanelDefinition panel, IShellText text) =>
        string.Join(CommandCatalog.PathSeparator, text.Lookup("Menu.view"), text.Lookup("Menu.view.panels"), text.Title(panel));
}
