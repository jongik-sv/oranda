using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>「팀에 올리기」 창 하나를 연다(비모달, 하나만). 「내 위키 쿼리」 창이 고른 쿼리로 부른다.</summary>
public static class TeamShareCommands
{
    private static TeamShareWindow? _window;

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
            open.Activate();
            return open;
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
        window.Closed += (_, _) => _window = null;
        _window = window;
        window.Show();
        _ = vm.LoadAsync();
        return window;
    }
}
