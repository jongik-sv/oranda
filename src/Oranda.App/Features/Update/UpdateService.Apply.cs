using System.Diagnostics;
using Oranda.App.Shell.Settings;
using Oranda.Core.Settings;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Update;

public sealed partial class UpdateService
{
    /// <summary>「종료할 때 적용」: 앱이 끝날 때(종료 확인을 모두 통과한 뒤) 적용한다. 내려받기를 마치면 이미 이 상태다.</summary>
    public void ApplyOnExit()
    {
        if (Phase == UpdatePhase.Ready)
        {
            ApplyMode = UpdateApplyMode.OnExit;
            RaiseChanged();
        }
    }

    /// <summary>
    /// 「지금 다시 시작해 적용」: 메인 창의 닫기 흐름을 먼저 돌리고, 사용자가 취소하면 아무것도 적용하지 않는다.
    /// 통과하면 닫기 직전에 적용 방식이 예약되고 앱이 끝난 뒤 갱신기가 적용하고 다시 띄운다. 닫기 흐름을 통과했으면 true.
    /// </summary>
    public async Task<bool> ApplyAndRestartAsync()
    {
        if (Phase != UpdatePhase.Ready)
        {
            return false;
        }

        var before = ApplyMode;
        ApplyMode = UpdateApplyMode.Restart;
        bool passed;
        try
        {
            passed = await _exit.RequestExitAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Trace.TraceError("닫기 흐름 실패: {0}", ex);
            passed = false;
        }

        if (!passed)
        {
            ApplyMode = before; // 취소했는데 다음 평범한 종료가 다시 뜨게 만들면 안 된다
            RaiseChanged();
        }

        return passed;
    }

    /// <summary>
    /// 앱이 완전히 끝난 뒤(<c>Program.Main</c> 이 UI 루프에서 돌아온 직후) 예약해 둔 적용을 갱신기에 넘긴다. 종료 확인을 통과하지 않았으면 아무것도 하지 않는다.
    /// </summary>
    public void CompleteExit()
    {
        var action = Interlocked.Exchange(ref _exitAction, null);
        try
        {
            action?.Invoke();
        }
        catch (Exception ex)
        {
            Trace.TraceError("업데이트 적용 예약 실패: {0}", ex);
        }
    }

    // 닫기 흐름을 모두 통과한 뒤, 창이 닫히기 직전에 불린다: 백그라운드 확인이 종료 중 설정을 쓰지 않게 멈추고 적용 방식만 예약한다.
    private void OnExitConfirmed()
    {
        _life.Cancel();
        if (_installVersion is not null)
        {
            // 사용자가 고른 버전 설치가 받아 둔 평범한 업데이트보다 앞선다.
            _exitAction = _updater.InstallAndRestart;
            return;
        }

        if (Phase != UpdatePhase.Ready || IsPinned)
        {
            return;
        }

        _exitAction = ApplyMode switch
        {
            UpdateApplyMode.OnExit => _updater.ApplyOnExit,
            UpdateApplyMode.Restart => _updater.ApplyAndRestart,
            _ => null,
        };
    }
}
