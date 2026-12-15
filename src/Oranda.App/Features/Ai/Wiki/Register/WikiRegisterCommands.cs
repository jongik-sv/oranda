using Oranda.App.Features.SqlEditor;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>「위키에 등록…」 명령 id.</summary>
public static class WikiRegisterCommands
{
    public const string RegisterId = "oranda.ai.wikiRegister";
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
