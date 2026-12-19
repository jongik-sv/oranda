using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Threading;
using Oranda.App.Features.DedicatedSession;
using Oranda.App.Features.Execution;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;
using Oranda.App.Shell.Composition;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Sessions;

namespace Oranda.App.Features.ConnectionManager;

// SessionRouter 의 일부: 접속 콤보에서 고른 접속을 탭·문서에 묶기와 거절 이유 글.
public sealed partial class SessionRouter
{
    /// <summary>
    /// 접속 콤보에서 고른 접속을 활성 SQL 탭에 묶고 지금 접속으로 바꾼다. 전용 세션 탭은 자기 세션을 쓰므로, 실행 중·미커밋 탭은 그 트랜잭션을
    /// 놓치지 않게 바꾸지 않는다. SQL 작업 공간이 활성이 아니면 지금 접속만 바꾼다.
    /// </summary>
    public SessionSelect Select(ISession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!_connections.IsOpen(session))
        {
            return SessionSelect.Closed; // 고르는 사이에 닫혔다: 탭을 닫힌 접속에 묶지 않는다
        }

        if (SqlDocumentActive && _host.Active is { } tab)
        {
            if (_dedicated?.SessionOf(tab) is not null)
            {
                return SessionSelect.Dedicated;
            }

            if (IsHeldFor(tab, session) && !ReferenceEquals(SessionFor(tab), session))
            {
                return SessionSelect.Held;
            }

            var pending = PicksWhilePending(tab, session);
            var changed = pending || !ReferenceEquals(SessionFor(tab), session);
            tab.ConnectionProfileId = session.Profile.Id;
            if (changed)
            {
                BindChoice(tab, session, pending);
            }
        }

        if (!_connections.Switch(session))
        {
            return SessionSelect.Closed;
        }

        Refocus();
        RaiseChanged();
        return SessionSelect.Selected;
    }

    /// <summary>
    /// 툴바 접속 콤보에서 고른 접속을 활성 문서에 묶는다(TSK-12-04). <see cref="Select"/> 와 같되, SQL 탭의 이전 접속에 미커밋이 있으면
    /// 거절하지 않고 묻는다(<see cref="ConfirmSwitch"/>: 커밋 / 롤백 / 그대로 두고 바꾸기 / 취소). 실행 중이면 <see cref="SessionSelect.Busy"/>.
    /// PL/SQL 편집기처럼 자기 접속을 가진 문서가 활성이면 그 문서의 접속을 바꾼다(다음 컴파일·실행부터 고른 DB). 고른 대로 되면 지금 접속도 바뀐다.
    /// </summary>
    public async Task<SessionSelect> SelectAsync(ISession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!_connections.IsOpen(session))
        {
            return SessionSelect.Closed;
        }

        if (SqlDocumentActive && _host.Active is { } tab)
        {
            if (_dedicated?.SessionOf(tab) is not null)
            {
                return SessionSelect.Dedicated;
            }

            if (SessionFor(tab) is { } old && !ReferenceEquals(old, session) && IsHeldFor(tab, session))
            {
                if (_state.IsBusy(old.Id))
                {
                    return SessionSelect.Busy;
                }

                if (ConfirmSwitch is not { } confirm)
                {
                    return SessionSelect.Held;
                }

                if (!await confirm(old, ct).ConfigureAwait(true))
                {
                    return SessionSelect.Cancelled;
                }

                if (!_connections.IsOpen(session))
                {
                    return SessionSelect.Closed; // 묻는 사이에 닫혔다
                }
            }

            var pending = PicksWhilePending(tab, session);
            var changed = pending || !ReferenceEquals(SessionFor(tab), session);
            tab.ConnectionProfileId = session.Profile.Id; // 묻는 사이 다른 탭으로 갔어도 고를 때의 탭을 바꾼다
            if (changed)
            {
                BindChoice(tab, session, pending);
            }
        }
        else if (ConnectionDocument is { } doc && !ReferenceEquals(doc.Session, session))
        {
            if (doc.IsSessionBusy || !doc.UseSession(session))
            {
                return SessionSelect.Busy;
            }
        }

        if (!_connections.Switch(session))
        {
            return SessionSelect.Closed;
        }

        SwitchToActiveTab(); // 묻는 사이 다른 탭으로 갔으면 지금 접속은 보이는 탭의 접속으로 둔다
        Refocus();
        RaiseChanged();
        return SessionSelect.Selected;
    }

    /// <summary>
    /// 첫 실행 때 새 세션을 열 차례인 탭(<see cref="IsPendingOwn"/>)에서 지금 보이는 접속의 세션을 골랐다(TSK-14-10): 같은 줄이라 바뀐 것이 없어 보여도
    /// 그 세션에 명시적으로 묶는다(고르지 않으면 실행은 새 세션에서 된다).
    /// </summary>
    private bool PicksWhilePending(SqlEditorViewModel tab, ISession session) =>
        IsPendingOwn(tab) && ReferenceEquals(SessionFor(tab), session);

    /// <summary><see cref="Select"/>·<see cref="SelectAsync"/> 의 거절 이유 글(메시지 창). 고른 대로 됐거나 사용자가 취소했으면 null.</summary>
    public static string? RefusalText(SessionSelect result) => result switch
    {
        SessionSelect.Dedicated => "전용 세션 탭은 자기 세션을 쓰므로 접속을 바꾸지 않습니다. 다른 접속은 새 SQL 탭에서 고르세요.",
        SessionSelect.Held => "이 탭은 실행 중이거나 커밋하지 않은 변경이 있어 접속을 바꾸지 않습니다. 커밋·롤백하거나 실행이 끝난 뒤 고르세요.",
        SessionSelect.Busy => "실행(컴파일) 중이라 접속을 바꾸지 않습니다. 끝나거나 취소한 뒤 고르세요.",
        SessionSelect.Closed => "고른 접속이 닫혔습니다.",
        _ => null,
    };
}
