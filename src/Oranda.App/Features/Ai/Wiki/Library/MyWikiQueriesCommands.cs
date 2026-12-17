using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Features.Ai.Wiki.Team;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.DataTransfer;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Ai.Wiki.Library;

/// <summary>「내 위키 쿼리」 창 하나를 연다(비모달, 하나만 — 자동 등록 창과 같은 형식).</summary>
public static class MyWikiQueriesCommands
{
    /// <summary>「내 위키 쿼리…」 명령 id.</summary>
    public const string Id = "oranda.ai.wikiMyQueries";

    private static MyWikiQueriesWindow? _window;

    /// <summary>
    /// 이미 열린 창이 있으면 앞으로 가져온다. 없으면 설정의 업무들로 창을 연다(처음 업무 = 활성 SQL 편집기 탭 접속의 업무, 없으면 첫 업무).
    /// 업무가 하나도 없어도 창은 열고 안내를 보인다. 등록 서비스가 없는 빌드면 열지 않는다(null).
    /// </summary>
    public static async Task<MyWikiQueriesWindow?> ShowAsync(IServiceProvider services, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (_window is { } open)
        {
            open.Activate();
            return open;
        }

        if (services.GetService(typeof(SettingsService)) is not SettingsService settings
            || services.GetService(typeof(WikiRegisterService)) is not WikiRegisterService service)
        {
            return null;
        }

        var flow = services.GetService(typeof(WikiRegisterFlow)) as WikiRegisterFlow;
        var git = services.GetService(typeof(ILocalGit)) as ILocalGit;
        var author = (git is null ? null : await git.UserNameAsync(ct).ConfigureAwait(true)) ?? Environment.UserName;
        if (_window is { } again)
        {
            again.Activate(); // 이름을 읽는 동안 다른 호출이 창을 열었다
            return again;
        }

        var wiki = settings.Current.Ai.Wiki;
        var vm = new MyWikiQueriesViewModel(service, wiki.Areas, wiki.AreaFor(SqlEditorHost.Current.Active?.ConnectionProfileId) /* 처음 고를 업무만, 다시 정리는 접속을 보지 않는다 */, author);
        var window = new MyWikiQueriesWindow { DataContext = vm };
        var tabs = services.GetService(typeof(IWikiSqlTabs)) as IWikiSqlTabs ?? new HostWikiSqlTabs(services); // 시험은 가짜를 넣는다
        vm.OpenSql = (title, sql) => tabs.Open(title, sql, null, new Dictionary<string, string>(), question: null) is not null;
        vm.OpenPath = FileLauncher.Open;
        vm.Confirm = message => ConnectionDialogs.ConfirmAsync(window, message);
        vm.OpenAutoRegister = () => WikiAutoRegisterCommands.ShowAsync(services);
        if (flow is not null)
        {
            vm.Model = flow.CreateModelChoice();
            vm.Regenerate = flow.RegenerateAsync;
            vm.ReIngest = (area, paths, progress, token) => flow.ReIngestAsync(area, paths, progress, token); // 접속에 기대지 않는 엄격한 길(늘 값 가림)
        }

        if (services.GetService(typeof(IWikiRegisterDialogs)) is IWikiRegisterDialogs dialogs)
        {
            vm.NotifyClosed = dialogs.Message;
        }

        // 업무 목록은 읽기마다 설정에서 다시 읽는다(「업무 관리」 에서 바꾼 이름·홈). 접속은 읽기·확인을 시작할 때 화면 스레드에서 읽는다.
        vm.AreasSource = () => settings.Current.Ai.Wiki.Areas;
        vm.ActiveConnection = () => SqlEditorHost.Current.Active?.ConnectionProfileId;
        if (services.GetService(typeof(TeamShareService)) is TeamShareService team)
        {
            // 팀 위키 = 「팀에 올리기」 창이 처음 고르는 것과 같은 하나의 차례(TeamShareCommands.DefaultTeamFolder).
            vm.HasTeamWiki = (area, connection) => TeamShareCommands.DefaultTeamFolder(settings.Current.Ai.Wiki, area, connection) is not null;
            vm.RefreshMerged = async (area, token) =>
            {
                var connection = SqlEditorHost.Current.Active?.ConnectionProfileId; // 누른 때의 접속(화면 스레드)
                var wiki = settings.Current.Ai.Wiki;
                var folder = await Task.Run(() => TeamShareCommands.DefaultTeamFolder(wiki, area, connection), token).ConfigureAwait(true);
                return folder is null ? new TeamMergeCheck(0, null) : await team.RefreshMergedAsync(folder, area, token).ConfigureAwait(true);
            };
            vm.ShareToTeam = async (items, area) =>
                await TeamShareCommands.ShowAsync(services, area, items, afterPush: ReloadOpenWindow).ConfigureAwait(true);
            _ = vm.Reload(); // 만들 때 시작한 첫 읽기는 HasTeamWiki 없이 돌았다: 다시 읽어 「반영 확인」 을 정한다(앞 결과는 버린다)
        }

        window.Closed += (_, _) =>
        {
            vm.Stop();
            vm.Dispose();
            _window = null;
        };
        _window = window;
        window.Show();
        return window;
    }

    /// <summary>팀에 올린 뒤: 그때 열려 있는 「내 위키 쿼리」 창(올리기를 연 창을 닫고 다시 열었어도)을 새로 고친다.</summary>
    private static Task ReloadOpenWindow() =>
        _window?.DataContext is MyWikiQueriesViewModel open ? open.Reload() : Task.CompletedTask;
}

/// <summary>
/// SQL 메뉴 「내 위키 쿼리…」(설계 2d): 업무의 개인 SQL 위키 쿼리·위키 페이지 창을 연다. 편집기 없이도 연다.
/// <c>Features.Ai</c> 네임스페이스라 aiTuning 기능이 꺼져 있으면 보이지 않는다. 인자 없는 생성자는 아무것도 하지 않는다.
/// </summary>
[OrandaCommand(MyWikiQueriesCommands.Id, CommandCategory.Sql, Title = "내 위키 쿼리…", Placements = ["menu:sql/wikiMyQueries@128"])]
public sealed class MyWikiQueriesCommandHandler : ICommandHandler
{
    private readonly IServiceProvider? _services;

    public MyWikiQueriesCommandHandler()
    {
    }

    public MyWikiQueriesCommandHandler(IServiceProvider services) => _services = services;

    public async Task ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_services is not null && context.CommandId == MyWikiQueriesCommands.Id)
        {
            await MyWikiQueriesCommands.ShowAsync(_services, cancellationToken).ConfigureAwait(true);
        }
    }
}
