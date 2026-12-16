using Avalonia.Threading;
using Oranda.App.Shell.Settings;
using Oranda.Core.Composition;
using Oranda.Core.Events;
using Oranda.Core.Settings;

namespace Oranda.App.Features.Execution;

/// <summary>
/// 설정 창 「실행」 탭의 기본값 넷(자동 커밋·DBMS_OUTPUT·스크립트 오류 처리·빈 줄로 문장 나누기)을 실행 상태(<see cref="ExecutionState"/>)에 잇는다.
/// 설정을 읽은 직후(첫 문장을 실행할 수 있기 전) 한 번 넣고, 그 뒤에는 설정에서 <em>바뀐 항목만</em> 넣는다: 다른 설정을 저장했다고 SQL 메뉴에서 이번 실행에만 바꾼 값이 되돌아가면 안 된다.
/// </summary>
[OrandaService(typeof(ExecutionDefaults))]
public sealed class ExecutionDefaults(SettingsService settings, IEventBus events)
{
    /// <summary>마지막으로 넣은 설정 값. 처음은 실행 상태의 처음 값과 같다.</summary>
    private ExecutionSettings _applied = new();

    /// <summary>읽은 설정을 넣고 바뀌는 것을 따라가기 시작한다. UI 스레드에서 앱마다 한 번 부른다.</summary>
    public void Start()
    {
        events.Subscribe<SettingsChanged>(this, e =>
        {
            if (e.Section == "execution")
            {
                Dispatcher.UIThread.Post(Apply);
            }
        });
        Apply();
    }

    /// <summary>지난번과 달라진 값만 실행 상태에 넣는다(UI 스레드).</summary>
    private void Apply()
    {
        var (before, now) = (_applied, settings.Current.Execution);
        _applied = now;
        var state = ExecutionState.For(events);
        if (now.AutoCommit != before.AutoCommit)
        {
            state.AutoCommit = now.AutoCommit;
        }

        if (now.DbmsOutput != before.DbmsOutput)
        {
            state.DbmsOutputEnabled = now.DbmsOutput;
        }

        if (now.ScriptErrorMode != before.ScriptErrorMode)
        {
            state.ErrorMode = now.ScriptErrorMode;
        }

        if (now.SplitOnBlankLine != before.SplitOnBlankLine)
        {
            state.BlankLineDelimiter = now.SplitOnBlankLine;
        }
    }
}
