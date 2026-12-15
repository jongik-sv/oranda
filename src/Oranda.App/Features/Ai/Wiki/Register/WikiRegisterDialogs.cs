using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Oranda.App.Features.GridEdit;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>앱의 위키 등록 창들: 주 창 위에 모달로 띄운다. 주 창이 없으면(시작 전·닫는 중) 묻지 않고 취소로 본다.</summary>
[OrandaService(typeof(IWikiRegisterDialogs))]
public sealed class WikiRegisterDialogs(IServiceProvider services) : IWikiRegisterDialogs
{
    private Window? Owner => (services.GetService(typeof(ShellController)) as ShellController)?.MainWindow is { } main ? TopModal(main) : null;

    /// <summary>주 창 위에 떠 있는 가장 위의 모달(등록 창의 「업무 추가…」 가 등록 창 위에 뜨게). 없으면 주 창.</summary>
    private static Window TopModal(Window window)
    {
        while (window.OwnedWindows.LastOrDefault(w => w.IsVisible) is { } owned)
        {
            window = owned;
        }

        return window;
    }

    private T Get<T>() where T : class =>
        services.GetService(typeof(T)) as T ?? throw new InvalidOperationException(typeof(T).Name + " 가 등록되지 않았습니다.");

    public async Task<SqlWikiSetupResult?> SetupAsync(SqlWikiSetupRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (Owner is not { } owner)
        {
            return null;
        }

        var model = new SqlWikiSetupViewModel(request, Get<SettingsService>().Current.Ai.Wiki, Get<IWikiDialogs>(), Get<ILocalGit>());
        return await SqlWikiSetupDialog.ShowAsync(owner, model).ConfigureAwait(true);
    }

    public async Task<WikiRegisterResult?> RegisterAsync(WikiRegisterViewModel model, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(model);
        ct.ThrowIfCancellationRequested();
        if (Owner is not { } owner)
        {
            return null;
        }

        return await WikiRegisterWindow.ShowAsync(owner, model).ConfigureAwait(true);
    }

    /// <summary><paramref name="owner"/>(없으면 주 창)의 파일 고르기로 <c>.sql</c> 파일을 여럿 고른다. 주 창이 없거나 취소하면 빈 목록. 로컬 경로가 없는 항목은 뺀다.</summary>
    public async Task<IReadOnlyList<string>> PickSqlFilesAsync(TopLevel? owner, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var main = (services.GetService(typeof(ShellController)) as ShellController)?.MainWindow;
        var top = owner ?? (main is null ? null : TopLevel.GetTopLevel(main));
        if (top?.StorageProvider is not { } storage)
        {
            return [];
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = WikiText.L(AutoRegisterText.PickTitle),
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType(WikiText.L(AutoRegisterText.SqlFiles)) { Patterns = ["*.sql"] }, FilePickerFileTypes.All],
        }).ConfigureAwait(true);
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    /// <summary>모든 작업 공간의 SQL 편집기 탭(제목·글 전체·접속).</summary>
    public IReadOnlyList<WikiAutoRegisterTab> OpenSqlTabs() =>
        [.. SqlEditorHost.Current.Workspaces.SelectMany(w => w.Tabs).Select(t => new WikiAutoRegisterTab(t.TabId, t.Title, t.Text, t.ConnectionProfileId))];

    /// <summary>탭이 어느 작업 공간에든 아직 있는가.</summary>
    public bool IsOpen(SqlEditorViewModel tab) => SqlEditorHost.Current.Workspaces.Any(w => w.Tabs.Contains(tab));

    /// <summary>상태 표시줄 알림(설계 §5.8 「상태 표시에 개인 위키 정리 중」). 편집기 탭에 따로 알림 칸이 없어 앱 공통 알림을 쓴다.</summary>
    public void Notify(SqlEditorViewModel tab, string text, bool failure) => Message(text, failure);

    /// <summary>편집기 탭 없는 알림: 같은 앱 공통 알림(상태 표시줄).</summary>
    public void Message(string text, bool failure) =>
        SaveFeedback.Show(new SaveNotice(text, failure ? SaveFeedbackKind.Failure : SaveFeedbackKind.Success));
}
