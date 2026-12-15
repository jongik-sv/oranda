using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Oranda.App.Shell;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>앱의 위키 창들: 주 창 위에 모달로 띄운다. 주 창이 없으면(시작 전·닫는 중) 묻지 않고 취소로 본다.</summary>
[OrandaService(typeof(IWikiDialogs))]
public sealed class WikiDialogs(IServiceProvider services) : IWikiDialogs
{
    private Window? Owner => (services.GetService(typeof(ShellController)) as ShellController)?.MainWindow;

    public async Task<string?> PickFolderAsync(CancellationToken ct, string? title = null)
    {
        ct.ThrowIfCancellationRequested();
        if (Owner?.StorageProvider is not { } storage)
        {
            return null;
        }

        var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title ?? WikiText.L(WikiText.MenuAttach), AllowMultiple = false }).ConfigureAwait(true);
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }

    public async Task<WikiMethodChoice?> ChooseMethodAsync(WikiMethodRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Owner is { } owner ? await WikiMethodDialog.ShowAsync(owner, request).ConfigureAwait(true) : null;
    }

    public async Task<bool> ConfirmAsync(WikiConsentRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Owner is { } owner && await WikiConsentDialog.ShowAsync(owner, request).ConfigureAwait(true);
    }

    public async Task<string?> RenameAsync(WikiRenameRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Owner is { } owner ? await WikiNameDialog.ShowAsync(owner, request).ConfigureAwait(true) : null;
    }

    public async Task<int?> ChooseTimeoutAsync(int currentSeconds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Owner is { } owner ? await WikiTimeoutDialog.ShowAsync(owner, currentSeconds).ConfigureAwait(true) : null;
    }
}
