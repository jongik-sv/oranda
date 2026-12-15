using Avalonia.Controls;
using Oranda.App.Shell;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>앱의 위키 등록 창들: 주 창 위에 모달로 띄운다. 주 창이 없으면(시작 전·닫는 중) 묻지 않고 취소로 본다.</summary>
[OrandaService(typeof(IWikiRegisterDialogs))]
public sealed class WikiRegisterDialogs(IServiceProvider services) : IWikiRegisterDialogs
{
    private Window? Owner => (services.GetService(typeof(ShellController)) as ShellController)?.MainWindow;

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
}
