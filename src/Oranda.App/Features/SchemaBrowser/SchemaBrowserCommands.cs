using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Shell;
using Oranda.Core.Shell;

namespace Oranda.App.Features.SchemaBrowser;

/// <summary>
/// TSK-07-02 스키마 브라우저 명령 처리기 (commands.md 7장 「데이터베이스」). 동작은 <see cref="SchemaBrowserViewModel"/> 에 있다.
/// 스키마 브라우저 ViewModel 은 DI 에 등록된 서비스가 아니라 도킹 도구 창이 만든다. 그래서 처리기는 서비스 공급자를 받아
/// 명령을 실행할 때마다 도킹 트리에서 도구 창의 ViewModel 을 찾는다(<see cref="ObjectDetail.ObjectDetailCommandHandler.FindSchemaBrowser"/>).
/// 인자 없는 생성자(기본 <c>Activator</c>)는 아무것도 하지 않는다.
/// </summary>
[OrandaCommand("oranda.schema.refresh", CommandCategory.Database, When = "schemaFocus", Enablement = "hasSession && !noImplMetadata",
    Placements = ["context:schema/refresh@10"])]
// 이 접속(DbKey)의 객체 목록 캐시를 비우고 전체 목록을 다시 받는다(MC1). 어느 노드에서 불러도 접속 전체가 대상이다.
[OrandaCommand("oranda.schema.resetMetadataCache", CommandCategory.Database, When = "schemaFocus", Enablement = "hasSession && !noImplMetadata",
    Placements = ["context:schema/refresh@12"])]
[OrandaCommand("oranda.schema.filter", CommandCategory.Database, When = "schemaFocus", Enablement = "hasSession && !noImplMetadata")]
[OrandaCommand("oranda.schema.editFilters", CommandCategory.Database, Placements = ["context:schema/refresh@15"])]
[OrandaCommand("oranda.schema.toggleFavorite", CommandCategory.Database, When = "schemaFocus", Enablement = "schemaNodeSelected",
    Placements = ["context:schema/favorite@20"])]
[OrandaCommand("oranda.schema.newSqlWithSelect", CommandCategory.Database, When = "schemaFocus", Enablement = "tableNodeSelected",
    Placements = ["context:schema/insert@29"])]
[OrandaCommand("oranda.schema.insertName", CommandCategory.Database, When = "schemaFocus", Enablement = "schemaNodeSelected && sqlDocOpen",
    Placements = ["context:schema/insert@30"])]
[OrandaCommand("oranda.schema.insertSelect", CommandCategory.Database, When = "schemaFocus", Enablement = "schemaNodeSelected && sqlDocOpen",
    Placements = ["context:schema/insert@31"])]
[OrandaCommand("oranda.schema.insertColumns", CommandCategory.Database, When = "schemaFocus", Enablement = "schemaNodeSelected && sqlDocOpen",
    Placements = ["context:schema/insert@32"])]
public sealed class SchemaBrowserCommandHandler : ICommandHandler
{
    private readonly SchemaBrowserViewModel? _vm;
    private readonly IServiceProvider? _services;

    public SchemaBrowserCommandHandler()
    {
    }

    /// <summary>셸의 처리기 팩터리(DI)가 쓰는 생성자.</summary>
    public SchemaBrowserCommandHandler(IServiceProvider services) => _services = services;

    /// <summary>시험용: 뷰 모델을 바로 지정한다.</summary>
    public SchemaBrowserCommandHandler(SchemaBrowserViewModel vm) => _vm = vm;

    public async Task ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var vm = _vm ?? ObjectDetail.ObjectDetailCommandHandler.FindSchemaBrowser(_services);
        if (vm is null)
        {
            Trace.TraceWarning("스키마 브라우저 명령 {0} 을 건너뜀: 스키마 브라우저 도구 창이 아직 만들어지지 않았다.", context.CommandId);
            context.NotDone(SchemaBrowserCommands.BrowserClosed);
            return;
        }

        // 메뉴·단축키는 선택 노드, 시험·확장은 Parameter 로 노드를 넘길 수 있다.
        var node = context.Parameter as SchemaNode;
        switch (context.CommandId)
        {
            case "oranda.schema.refresh":
                // 유형 범주 노드(함수 등)면 그 유형만 서버에서 다시 받고, 그 밖에는 트리를 다시 만든다.
                if (!await vm.RefreshAsync(node, cancellationToken))
                {
                    ReportNotRefreshed(context, vm);
                }

                break;
            case "oranda.schema.resetMetadataCache":
                if (!await vm.ResetMetadataCacheAsync(cancellationToken))
                {
                    ReportNotRefreshed(context, vm);
                }

                break;
            case "oranda.schema.filter":
                vm.RequestFilterFocus();
                break;
            case "oranda.schema.editFilters":
                vm.RequestFilterEditor();
                break;
            case "oranda.schema.toggleFavorite":
                if ((node ?? vm.SelectedNode)?.Ref is null)
                {
                    context.NotDone(SchemaBrowserCommands.NoObjectSelected);
                }
                else if (!vm.HasSession)
                {
                    context.NotDone(SchemaBrowserCommands.NotConnected);
                }
                else
                {
                    await vm.ToggleFavoriteAsync(node, cancellationToken);
                }

                break;
            case "oranda.schema.newSqlWithSelect":
                if (!await vm.NewSqlWithSelectAsync(node, cancellationToken))
                {
                    context.NotDone(SchemaBrowserCommands.NoTableSelected);
                }

                break;
            case "oranda.schema.insertName":
                await vm.InsertAsync(node, SchemaInsertMode.Name, cancellationToken);
                break;
            case "oranda.schema.insertSelect":
                await vm.InsertAsync(node, SchemaInsertMode.Select, cancellationToken);
                break;
            case "oranda.schema.insertColumns":
                await vm.InsertAsync(node, SchemaInsertMode.Columns, cancellationToken);
                break;
        }
    }

    /// <summary>다시 받지 못했다: 접속이 있었으면 서버 오류(상태 줄에 보인다), 없었으면 할 수 없었다.</summary>
    private static void ReportNotRefreshed(CommandContext context, SchemaBrowserViewModel vm)
    {
        if (vm.HasSession)
        {
            context.Failed(NotDoneContext.RefreshFailed);
        }
        else
        {
            context.NotDone(SchemaBrowserCommands.NotConnected);
        }
    }
}

/// <summary>자리 표시 클래스(ui-contract 소유 파일 규약). 실제 처리기는 <see cref="SchemaBrowserCommandHandler"/>.</summary>
public static class SchemaBrowserCommands
{
    /// <summary>스키마 브라우저를 쓰는 명령인데 그 창이 닫혀 있다(처리기가 찾지 못한다). 되지 않은 까닭(<see cref="NotDoneContext"/>).</summary>
    internal const string BrowserClosed = "스키마 브라우저 창이 열려 있지 않습니다. 보기 > 도구 창 > 스키마 브라우저로 연 뒤 다시 하세요.";

    /// <summary>스키마 브라우저에 접속이 없어 다시 받을 것이 없다.</summary>
    internal const string NotConnected = "스키마 브라우저에 열린 접속이 없습니다. 접속한 뒤 다시 하세요.";

    /// <summary>스키마 브라우저에서 고른 객체에 쓰는 명령인데 고른 것이 없다.</summary>
    internal const string NoObjectSelected = "스키마 브라우저에서 객체를 고른 뒤 다시 하세요.";

    /// <summary>스키마 브라우저에서 고른 테이블에 쓰는 명령인데 테이블을 고르지 않았다.</summary>
    internal const string NoTableSelected = "스키마 브라우저에서 테이블을 고른 뒤 다시 하세요.";

    /// <summary>스키마 브라우저에서 고른 소유자에 새 테이블을 만드는 명령인데 소유자를 고르지 않았다.</summary>
    internal const string NoOwnerSelected = "스키마 브라우저에서 소유자나 「테이블」 폴더를 고른 뒤 다시 하세요.";

    /// <summary>고른 것이 없을 때의 까닭: 창이 닫혀 있으면 여는 법, 열려 있으면 <paramref name="whenOpen"/>.</summary>
    internal static string WhyNoTarget(SchemaBrowserViewModel? browser, string whenOpen) => browser is null ? BrowserClosed : whenOpen;
}
