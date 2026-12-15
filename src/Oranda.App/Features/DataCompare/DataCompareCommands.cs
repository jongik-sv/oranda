using Oranda.App.Features.ObjectDetail;
using Oranda.Core.Shell;

namespace Oranda.App.Features.DataCompare;

/// <summary>데이터 비교 창 하나를 연다(비모달, 하나만). 서비스는 창이 처음 쓸 때 <see cref="IServiceProvider"/> 에서 꺼낸다(D-006).</summary>
public static class DataCompareCommands
{
    public const string OpenCommandId = "oranda.tools.dataCompare";

    private static DataCompareWindow? _window;

    /// <summary>
    /// 이미 열린 창이 있으면 앞으로 가져온다. 없으면 새로 열어 접속 목록을 읽고, 스키마 브라우저에서 테이블을 고른 채였으면 그 테이블·접속을 원본으로 채운다.
    /// (스키마 브라우저 오른쪽 클릭 메뉴에는 넣지 않았다: 데이터베이스 메뉴가 15줄을 넘어 R1 메뉴 폭 목표(PRD 13.5)를 깬다.)
    /// </summary>
    public static async Task<DataCompareWindow> ShowAsync(IServiceProvider services, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (_window is { } open)
        {
            open.Activate();
            return open;
        }

        var vm = new DataCompareViewModel(new DataCompareServices(services));
        var window = new DataCompareWindow { DataContext = vm };
        window.Closed += (_, _) =>
        {
            vm.Cancel();
            _window = null;
        };
        _window = window;
        window.Show();
        await vm.InitializeAsync(ct).ConfigureAwait(true);
        var schema = ObjectDetailCommandHandler.FindSchemaBrowser(services);
        if (schema?.SelectedNode?.Ref is { ObjectType: "TABLE" } table)
        {
            vm.Prefill(table, schema.CurrentSession?.Profile);
        }

        return window;
    }
}

/// <summary>도구 「데이터 비교…」. 인자 없는 생성자는 아무것도 하지 않는다.</summary>
[OrandaCommand(DataCompareCommands.OpenCommandId, CommandCategory.Tools, Title = "데이터 비교…", Enablement = "!noImplDataCopy", Placements = ["menu:tools/dataCopy@42"])]
public sealed class DataCompareCommandHandler : ICommandHandler
{
    private readonly IServiceProvider? _services;

    public DataCompareCommandHandler()
    {
    }

    public DataCompareCommandHandler(IServiceProvider services) => _services = services;

    public async Task ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_services is not null && context.CommandId == DataCompareCommands.OpenCommandId)
        {
            await DataCompareCommands.ShowAsync(_services, cancellationToken).ConfigureAwait(true);
        }
    }
}
