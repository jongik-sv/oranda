using Oranda.App.Features.SqlEditor;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>「위키에 등록…」 명령 id.</summary>
public static class WikiRegisterCommands
{
    public const string RegisterId = "oranda.ai.wikiRegister";

    /// <summary>「SQL 파일로 자동 등록…」 명령 id.</summary>
    public const string AutoRegisterId = "oranda.ai.wikiAutoRegister";
}

/// <summary>
/// SQL 메뉴·편집기 오른쪽 클릭 「위키에 등록…」(설계 2026-12-15 §5, 열린 결정 1). 활성 SQL 탭의 선택 글 또는 커서 문장을 업무 SQL 위키에 등록한다.
/// AI 설정이 없어도 켜진다(채우기·넣기만 건너뛴다). <c>Features.Ai</c> 네임스페이스라 aiTuning 기능이 꺼져 있으면 보이지 않는다.
/// 인자 없는 생성자는 아무것도 하지 않는다.
/// </summary>
[OrandaCommand(WikiRegisterCommands.RegisterId, CommandCategory.Sql, Title = "위키에 등록…", When = "sqlDocFocus",
    Placements = ["menu:sql/wikiRegister@126", "context:editor/wikiRegister@1040"])]
public sealed class WikiRegisterCommandHandler : ICommandHandler
{
    private readonly IServiceProvider? _services;

    public WikiRegisterCommandHandler()
    {
    }

    public WikiRegisterCommandHandler(IServiceProvider services) => _services = services;

    public async Task ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_services?.GetService(typeof(WikiRegisterFlow)) is not WikiRegisterFlow flow
            || context.CommandId != WikiRegisterCommands.RegisterId
            || SqlEditorHost.Current.Active is not { } editor)
        {
            return;
        }

        await flow.RunAsync(editor, cancellationToken).ConfigureAwait(true);
    }
}

/// <summary>「SQL 파일로 자동 등록…」 창 하나를 연다(비모달, 하나만 — 데이터 비교 창과 같은 형식).</summary>
public static class WikiAutoRegisterCommands
{
    private static WikiAutoRegisterWindow? _window;

    /// <summary>
    /// 이미 열린 창이 있으면 앞으로 가져온다. 없으면 활성 SQL 편집기 탭의 접속(없으면 접속 없음)으로 업무를 정하고(필요하면 SQL 위키 준비 창), 창을 연다.
    /// 업무를 정하지 않았으면(준비 창 취소) 열지 않는다. 창을 닫으면 실행 중인 등록을 멈춘다(저장한 것은 그대로 넣는다).
    /// 열린 창이 등록할 수 없는 창(AI 허용 「끔」)이고 활성 접속이 바뀌었으면 그 창을 닫고 새 접속으로 다시 연다(<see cref="Replaces"/>).
    /// </summary>
    public static async Task<WikiAutoRegisterWindow?> ShowAsync(IServiceProvider services, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (_window is { } open)
        {
            if (!Replaces(open.DataContext as WikiAutoRegisterViewModel, SqlEditorHost.Current.Active?.ConnectionProfileId))
            {
                open.Activate();
                return open;
            }

            open.Close(); // Closed 가 _window 를 비운다
            _window = null;
        }

        if (services.GetService(typeof(WikiRegisterFlow)) is not WikiRegisterFlow flow
            || await flow.CreateAutoRegisterAsync(SqlEditorHost.Current.Active?.ConnectionProfileId, ct).ConfigureAwait(true) is not { } vm)
        {
            return null;
        }

        if (_window is { } again)
        {
            again.Activate(); // 업무를 정하는 동안 다른 호출이 창을 열었다
            return again;
        }

        var window = new WikiAutoRegisterWindow { DataContext = vm };
        if (services.GetService(typeof(IWikiRegisterDialogs)) is IWikiRegisterDialogs dialogs)
        {
            vm.PickFiles = pickCt => dialogs.PickSqlFilesAsync(window, pickCt); // 고르기 창을 이 창 위에(macOS 시트가 비모달 창 뒤로 숨지 않게)
        }

        window.Closed += (_, _) =>
        {
            vm.Stop();
            _window = null;
        };
        _window = window;
        window.Show();
        return window;
    }

    /// <summary>
    /// 열린 창(<paramref name="open"/>)을 닫고 새로 열어야 하는가: 등록할 수 없는 창(<see cref="WikiAutoRegisterViewModel.Blocked"/>)이 다른 접속(<paramref name="activeConnectionId"/>)에 남아 있을 때.
    /// 등록할 수 있는 창은 진행 중인 일을 지키려고 그대로 앞으로 가져온다.
    /// </summary>
    internal static bool Replaces(WikiAutoRegisterViewModel? open, Guid? activeConnectionId) =>
        open is { Blocked: true } && open.ConnectionId != activeConnectionId;
}

/// <summary>
/// SQL 메뉴 「SQL 파일로 자동 등록…」(설계 2026-12-15 §6, 열린 결정 1). 편집기 없이도 연다. <c>Features.Ai</c> 네임스페이스라 aiTuning 기능이 꺼져 있으면 보이지 않는다.
/// 인자 없는 생성자는 아무것도 하지 않는다.
/// </summary>
[OrandaCommand(WikiRegisterCommands.AutoRegisterId, CommandCategory.Sql, Title = "SQL 파일로 자동 등록…", Placements = ["menu:sql/wikiAutoRegister@127"])]
public sealed class WikiAutoRegisterCommandHandler : ICommandHandler
{
    private readonly IServiceProvider? _services;

    public WikiAutoRegisterCommandHandler()
    {
    }

    public WikiAutoRegisterCommandHandler(IServiceProvider services) => _services = services;

    public async Task ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_services is not null && context.CommandId == WikiRegisterCommands.AutoRegisterId)
        {
            await WikiAutoRegisterCommands.ShowAsync(_services, cancellationToken).ConfigureAwait(true);
        }
    }
}
