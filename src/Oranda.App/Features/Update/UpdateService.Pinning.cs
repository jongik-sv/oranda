using System.Diagnostics;
using Oranda.App.Shell.Settings;
using Oranda.Core.Settings;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Update;

public sealed partial class UpdateService
{
    /// <summary>
    /// 고정을 푼 설정: 고정 설치가 꺼 둔 자동 확인·자동 내려받기가 있으면 원래 값으로 되돌린다.
    /// 설정 화면이 「이 버전에 고정」을 끄고 저장할 때도 같은 규칙을 쓴다.
    /// </summary>
    public static UpdateSettings Unpinned(UpdateSettings update)
    {
        ArgumentNullException.ThrowIfNull(update);
        return update.PinBackup is { } backup
            ? update with { PinnedVersion = null, PinBackup = null, CheckOnStartup = backup.CheckOnStartup, AutoDownload = backup.AutoDownload }
            : update with { PinnedVersion = null };
    }

    /// <summary>
    /// 고정해 다른 버전을 설치할 때의 설정: 고정 버전과 함께 자동 확인·자동 내려받기를 끈다(고정을 모르는 0.1.39 이하가 곧바로 되돌아오지 않게).
    /// 끄기 전 값은 <see cref="UpdateSettings.PinBackup"/> 에 남겨 고정을 풀 때 되돌린다(이미 남아 있으면 그 값을 지킨다).
    /// </summary>
    public static UpdateSettings PinnedForInstall(UpdateSettings update, string version)
    {
        ArgumentNullException.ThrowIfNull(update);
        return update with
        {
            PinnedVersion = version,
            CheckOnStartup = false,
            AutoDownload = false,
            PinBackup = update.PinBackup ?? new UpdatePinBackup(update.CheckOnStartup, update.AutoDownload),
        };
    }

    /// <summary>「이 버전에 고정」: 실행 중인 버전을 고정한다. 받는 중이면 멈추고, 받아 둔 업데이트는 종료 때 적용하지 않는다.</summary>
    public async Task PinAsync()
    {
        if (!CanPin || _updater.InstalledVersion is not { } running)
        {
            return;
        }

        if (!await SaveUpdateAsync(u => u with { PinnedVersion = running }).ConfigureAwait(false))
        {
            return;
        }

        RefreshSettings();
    }

    /// <summary>고정을 푼다(고정 설치가 꺼 둔 자동 업데이트 설정도 되돌린다). 확인은 하지 않는다: 창이 이어서 직접 확인한다.</summary>
    public async Task UnpinAsync()
    {
        if (!await SaveUpdateAsync(Unpinned).ConfigureAwait(false))
        {
            return;
        }

        RefreshSettings();
    }

    // 고정 중으로 바꾼다: 받는 중이면 멈추고, 받아 둔 업데이트는 종료 때 적용하지 않는다.
    private void EnterPinned()
    {
        CancelDownload();
        ApplyMode = UpdateApplyMode.None;
        Set(UpdatePhase.Pinned);
    }

    /// <summary>다른 버전에 남은 고정(고정해 설치한 뒤 사용자가 직접 다른 버전으로 옮겼다)을 풀고 꺼 둔 자동 업데이트 설정을 되돌린다.</summary>
    private async Task ReleaseStalePinAsync()
    {
        if (PinnedVersion is null || IsPinned || _updater.InstalledVersion is null)
        {
            return;
        }

        await SaveUpdateAsync(Unpinned).ConfigureAwait(false);
    }
}
