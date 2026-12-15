using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>「팀에 올리기」 창 하나를 연다(비모달, 하나만). 「내 위키 쿼리」 창이 고른 쿼리로 부른다.</summary>
public static class TeamShareCommands
{
    private static TeamShareWindow? _window;

    /// <summary>열린 「팀에 올리기」 창(없으면 null). 시험용.</summary>
    internal static TeamShareWindow? Current => _window;

    /// <summary>
    /// 이 업무의 기본 팀 위키 폴더(하나뿐인 고르기 차례): 업무 설정의 <c>MainWikiFolder</c> → 부를 때 활성 접속의 주 위키(업무 SQL 위키가 아닌 것)
    /// → 붙인 위키 중 업무 SQL 위키가 아닌 첫 것. 하나도 없으면 null. 「팀에 올리기」 창의 처음 고르기와 「반영 확인」 이 함께 쓴다.
    /// 업무 설정 파일을 읽으므로 화면 스레드 밖에서 불러도 된다(접속은 부르는 쪽이 화면 스레드에서 읽어 넘긴다).
    /// </summary>
    public static string? DefaultTeamFolder(AiWikiSettings wiki, SqlWikiArea area, Guid? connectionId)
    {
        ArgumentNullException.ThrowIfNull(wiki);
        ArgumentNullException.ThrowIfNull(area);
        return TeamFolderFor(wiki, SqlWikiConfigFile.Read(area)?.MainWikiFolder, connectionId);
    }

    /// <summary><see cref="DefaultTeamFolder"/> 의 차례(업무 설정 파일은 이미 읽은 값 <paramref name="mainWikiFolder"/> 로).</summary>
    internal static string? TeamFolderFor(AiWikiSettings wiki, string? mainWikiFolder, Guid? connectionId)
    {
        ArgumentNullException.ThrowIfNull(wiki);
        if (!string.IsNullOrWhiteSpace(mainWikiFolder))
        {
            return mainWikiFolder.Trim();
        }

        if (wiki.ActiveFor(connectionId) is { } active && !string.IsNullOrWhiteSpace(active.Folder) && !WikiScopePlanner.IsAreaEntry(wiki, active))
        {
            return active.Folder;
        }

        return wiki.Entries.FirstOrDefault(e => !string.IsNullOrWhiteSpace(e.Folder) && !WikiScopePlanner.IsAreaEntry(wiki, e))?.Folder;
    }

    /// <summary>
    /// 이미 열린 창이 있으면 앞으로 가져온다(진행 중인 준비를 지키려고 새 쿼리로 바꾸지 않는다). 없으면 업무 설정의 팀 위키·붙인 위키로 고르기를 채워 연다.
    /// 작성자는 git 전역 user.name, 없으면 OS 사용자 이름. push 에 성공하면 <paramref name="afterPush"/> 를 한 번 부른다(목록 새로 고침, 창을 먼저 닫았어도).
    /// 팀 올리기 서비스·설정을 찾을 수 없으면 null.
    /// </summary>
    public static async Task<TeamShareWindow?> ShowAsync(
        IServiceProvider services,
        SqlWikiArea area,
        IReadOnlyList<WikiQueryItem> items,
        Func<Task>? afterPush = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(items);
        if (_window is { } open)
        {
            switch (Reuse(open.DataContext as TeamShareViewModel, area, items))
            {
                case TeamShareReuse.Replace:
                    open.Close(); // 일 없는 창: 새 쿼리로 다시 연다(Closed 가 _window 를 비운다)
                    _window = null;
                    break;
                case TeamShareReuse.Busy:
                    (open.DataContext as TeamShareViewModel)?.ShowAlreadyOpen();
                    open.Activate();
                    return open;
                default:
                    open.Activate();
                    return open;
            }
        }

        if (services.GetService(typeof(TeamShareService)) is not TeamShareService service
            || services.GetService(typeof(SettingsService)) is not SettingsService settings)
        {
            return null;
        }

        var author = services.GetService(typeof(ILocalGit)) is ILocalGit git ? await git.UserNameAsync(ct).ConfigureAwait(true) : null;
        if (string.IsNullOrWhiteSpace(author))
        {
            author = Environment.UserName;
        }

        if (_window is { } again)
        {
            again.Activate(); // 작성자를 읽는 동안 다른 호출이 창을 열었다
            return again;
        }

        var (choices, initial) = TeamShareViewModel.WikiChoices(
            settings.Current.Ai.Wiki,
            SqlWikiConfigFile.Read(area)?.MainWikiFolder,
            SqlEditorHost.Current.Active?.ConnectionProfileId);
        var vm = new TeamShareViewModel(new TeamShareServiceActions(service), area, items, choices, initial, author, DateOnly.FromDateTime(DateTime.Now));
        var window = new TeamShareWindow { DataContext = vm };
        vm.Close = window.Close;
        if (services.GetService(typeof(IWikiRegisterDialogs)) is IWikiRegisterDialogs dialogs)
        {
            vm.Notify = dialogs.Message; // 창을 닫은 뒤에도 보이게 앱 상태 표시줄에
        }

        vm.AfterPush = afterPush; // push 에 성공하면 창을 닫았어도 한 번 새로 고친다
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_window, window))
            {
                _window = null; // 바꿔 연 새 창을 비우지 않는다(닫힘은 늦게 올 수 있다)
            }
        };
        _window = window;
        window.Show();
        _ = vm.LoadAsync();
        return window;
    }

    /// <summary>
    /// 열린 창을 어떻게 할까: 같은 업무·같은 쿼리면 앞으로(<see cref="TeamShareReuse.Activate"/>), 다르고 창이 쉬고 미리 본 것도 없으면 닫고 새로(<see cref="TeamShareReuse.Replace"/>),
    /// 일하는 중이거나 미리 본 것이 있으면 그대로 두고 안내(<see cref="TeamShareReuse.Busy"/>). 업무가 다르면 같은 상대 경로라도 다른 쿼리다.
    /// </summary>
    internal static TeamShareReuse Reuse(TeamShareViewModel? open, SqlWikiArea area, IReadOnlyList<WikiQueryItem> items)
    {
        if (open is null
            || (open.Area.Id == area.Id && open.Items.Select(i => i.RelativePath).SequenceEqual(items.Select(i => i.RelativePath), StringComparer.Ordinal)))
        {
            return TeamShareReuse.Activate;
        }

        return open.IsIdle && open.Plan is null && !open.Pushed ? TeamShareReuse.Replace : TeamShareReuse.Busy;
    }
}

/// <summary>이미 열린 「팀에 올리기」 창을 다시 열려 할 때 할 일.</summary>
internal enum TeamShareReuse
{
    Activate,
    Replace,
    Busy,
}
