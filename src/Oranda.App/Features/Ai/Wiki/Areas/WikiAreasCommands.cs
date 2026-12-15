using Avalonia.Controls;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Composition;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Ai.Wiki.Areas;

/// <summary>「업무 관리…」 명령 id.</summary>
public static class WikiAreasCommandIds
{
    public const string AreasId = "oranda.ai.wikiAreas";
}

/// <summary>「업무 관리」 창 하나를 연다(비모달, 하나만).</summary>
public static class WikiAreasCommands
{
    private static WikiAreasWindow? _window;

    /// <summary>이미 열린 창이 있으면 앞으로 가져온다. 없으면 만들어 연다. 설정을 알 수 없으면 null.</summary>
    public static Task<WikiAreasWindow?> ShowAsync(IServiceProvider services, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ct.ThrowIfCancellationRequested();
        if (_window is { } open)
        {
            open.Activate();
            return Task.FromResult<WikiAreasWindow?>(open);
        }

        if (services.GetService(typeof(SettingsService)) is not SettingsService settings)
        {
            return Task.FromResult<WikiAreasWindow?>(null);
        }

        var vm = new WikiAreasViewModel(settings) { ConnectionId = () => SqlEditorHost.Current.Active?.ConnectionProfileId };
        var window = new WikiAreasWindow { DataContext = vm };
        var dialogs = services.GetService(typeof(IWikiDialogs)) as IWikiDialogs;
        if (services.GetService(typeof(WikiRegisterFlow)) is WikiRegisterFlow register)
        {
            vm.AddArea = register.AddAreaAsync;
        }

        if (services.GetService(typeof(WikiAttachFlow)) is WikiAttachFlow attach)
        {
            vm.AddReference = attach.AddReferenceAsync;
        }

        if (dialogs is not null)
        {
            vm.PickHome = pickCt => dialogs.PickFolderAsync(pickCt, WikiText.L(WikiAreasText.PickHomeTitle));

            // 이름 입력은 위키 이름 바꾸기 창을 그대로 쓴다(겹침 검사는 「다른 이름들」 을 위키 항목으로 흉내 내 넘긴다). 길이는 창이 아니라 VM 이 다시 본다.
            vm.AskName = (title, current, others) => WikiNameDialog.ShowAsync(window, new WikiRenameRequest(
                Guid.NewGuid(),
                current,
                [.. others.Select(o => new AiWikiEntry(Guid.NewGuid(), o, string.Empty, WikiMode.Index, null, WikiAgentKind.ClaudeCode, null))],
                title,
                WikiAreasViewModel.MaxNameLength));
        }

        vm.Confirm = message => ConnectionDialogs.ConfirmAsync(window, message);
        window.Closed += (_, _) => _window = null;
        _window = window;
        window.Show();
        return Task.FromResult<WikiAreasWindow?>(window);
    }
}

/// <summary>SQL 메뉴 「업무 관리…」. <c>Features.Ai</c> 네임스페이스라 aiTuning 기능이 꺼져 있으면 보이지 않는다. 인자 없는 생성자는 아무것도 하지 않는다.</summary>
[OrandaCommand(WikiAreasCommandIds.AreasId, CommandCategory.Sql, Title = "업무 관리…", Placements = ["menu:sql/wikiAreas@129"])]
public sealed class WikiAreasCommandHandler : ICommandHandler
{
    private readonly IServiceProvider? _services;

    public WikiAreasCommandHandler()
    {
    }

    public WikiAreasCommandHandler(IServiceProvider services) => _services = services;

    public async Task ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_services is not null && context.CommandId == WikiAreasCommandIds.AreasId)
        {
            await WikiAreasCommands.ShowAsync(_services, cancellationToken).ConfigureAwait(true);
        }
    }
}
