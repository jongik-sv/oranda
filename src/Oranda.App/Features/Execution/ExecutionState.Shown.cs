using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Localization;
using Oranda.App.Shell;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Core.Features;
using Oranda.Core.History;
using Oranda.Core.Sessions;
using Oranda.Language.Errors;

namespace Oranda.App.Features.Execution;

public sealed partial class ExecutionState
{
    // ---- 보이는 세션(활성 문서의 세션) -----------------------------------------------------------

    /// <summary>보이는 세션이 전용 세션이면 그 ID. 아니면 null.</summary>
    public Guid? FocusedDedicated => Shown is { Dedicated: true } ? _focus : null;

    /// <summary>보이는 세션이 없다(<see cref="FocusNothing"/>: 활성 SQL 탭에 묶인 접속이 열려 있지 않다).</summary>
    public bool FocusedNothing => _focusNone;

    /// <summary>보이는 세션 ID(<see cref="Focus"/> 로 고른 것, 없으면 지금 접속). <see cref="FocusNothing"/>·<see cref="FocusPending"/> 이면 null.</summary>
    public Guid? FocusedSessionId => _focusNone || _pending is not null ? null : _focus ?? _sessionId;

    /// <summary>보이는 문서가 첫 실행 때 자기 세션을 연다(<see cref="FocusPending"/>, TSK-14-01).</summary>
    public bool FocusedPending => _pending is not null;

    /// <summary>보이는 세션이 전용 세션이다(상태 표시줄 「전용 세션」, 문맥 키 <c>dedicatedSession</c>).</summary>
    public bool IsDedicatedShown => Shown is { Dedicated: true };

    /// <summary>
    /// 보이는 세션: <see cref="FocusNothing"/> 이면 없음(접속이 닫힌 탭), <see cref="Focus"/> 로 고른 세션이 있으면 그것, 아니면 지금 접속.
    /// </summary>
    private Track? Shown => _focusNone ? null : _pending ?? (_focus is { } id && _tracks.TryGetValue(id, out var t) ? t : P);

    public SessionRunState ShownRunState => Shown?.Run ?? SessionRunState.NoSession;

    public bool ShownHasSession => ShownRunState != SessionRunState.NoSession;

    /// <summary>보이는 세션이 실행 중이거나 취소 중(문맥 키 <c>sessionBusy</c>).</summary>
    public bool ShownBusy => Shown is { } t && (t.Busy || t.Closing);

    /// <summary>
    /// 보이는 세션이 다른 작업 공간이 시작한 실행으로 바쁘다(문맥 키 <c>sessionBusyElsewhere</c>, TSK-14-03): 함께 쓰는 세션이라 이 작업 공간의
    /// 실행은 막히지만, 실행 명령은 켜 두고 누르면 「새 세션에서 실행」 안내 막대를 보인다. 시작한 작업 공간을 모르면 false(지금처럼 꺼짐).
    /// </summary>
    public bool ShownBusyElsewhere => Shown is { Busy: true, Owner: { } owner } && ActiveWorkspace?.Invoke() is { } active && !ReferenceEquals(owner, active)
        && (OffersNewSession?.Invoke() ?? true);

    /// <summary>
    /// 함께 쓰는 세션이 바쁠 때 「새 세션에서 실행」 을 권할지(세션 라우터가 넣는다: 설정 「워크스페이스마다 새 세션」). 끄면 WP-14 전처럼 실행이 꺼지고
    /// 취소가 켜진다(TRD 14.5). null 이면 권한다.
    /// </summary>
    public Func<bool>? OffersNewSession { get; set; }

    /// <summary>실행을 시작하는 작업 공간(조립·세션 라우터가 넣는다: 활성 SQL 작업 공간, 아니면 null). 실행을 시작할 때 기억한다.</summary>
    public Func<object?>? ActiveWorkspace { get; set; }

    /// <summary>세션의 지금 실행을 시작한 작업 공간(<see cref="ActiveWorkspace"/>). 실행 중이 아니거나 모르면 null.</summary>
    public object? RunOwnerOf(Guid sessionId) => TrackOf(sessionId) is { Busy: true } t ? t.Owner : null;

    /// <summary>
    /// 상태 표시줄 2번 구간 앞에 붙일 세션 범위 글(TSK-14-03, 세션 라우터가 넣는다: 「워크스페이스 세션」·「공유 세션 · 다른 워크스페이스 1개와 함께」).
    /// 인자 = 보이는 작업 세션 ID. null 이면 붙이지 않는다(작업 공간 하나·세션 하나면 WP-14 전과 같다).
    /// </summary>
    public Func<Guid, string?>? ScopeOf { get; set; }

    /// <summary>보이는 세션에 미커밋 트랜잭션이 있다(문맥 키 <c>txnPending</c>).</summary>
    public bool ShownTxnPending => Shown?.TxnPending ?? false;

    /// <summary>보이는 세션의 접속(확인 대화상자 머리 띠).</summary>
    public ConnectionProfile? ShownProfile => Shown?.Profile;

    public bool ShownReadOnly => ShownProfile?.ReadOnly ?? false;

    /// <summary>조회 전용 Role 하나만 골랐다(D-006, <see cref="IFeatureGate.ReadOnlyRole"/>). 게이트가 없으면 false.</summary>
    public bool ReadOnlyRole => _features?.ReadOnlyRole ?? false;

    /// <summary>문맥 키 <c>readOnlySession</c>: 보이는 세션의 프로필이 읽기 전용이거나 조회 전용 Role(TRD 10.7.4). 세션이 없어도 Role 이면 참.</summary>
    public bool ReadOnlySessionKey => ShownReadOnly || ReadOnlyRole;

    public string ShownLastRunText => Shown?.LastRunText ?? string.Empty;

    /// <summary>
    /// 상태 표시줄 2번 구간 글. 전용 세션 탭이면 앞에 「전용 세션」을 붙인다. 첫 실행 때 자기 세션을 열 작업 공간이면 「새 세션 · 첫 실행 때 연결」,
    /// 같은 DB 여러 세션이면 앞에 세션 범위(<see cref="ScopeOf"/>, TSK-14-03).
    /// </summary>
    public string ShownSessionText => Shown is not { } t
        ? string.Empty
        : t.Dedicated
            ? UiText.Get("Execution.status.dedicated", "전용 세션") + " · " + DescribeSession(t.Run, t.Elapsed)
            : ReferenceEquals(t, _pending)
                ? UiText.Get("Execution.status.pendingOwn", "새 세션 · 첫 실행 때 연결")
                : FocusedSessionId is { } id && ScopeOf?.Invoke(id) is { Length: > 0 } scope
                    ? scope + " · " + DescribeSession(t.Run, t.Elapsed)
                    : DescribeSession(t.Run, t.Elapsed);

    /// <summary>
    /// 보이는 세션 값을 다시 알리고 문맥 키를 맞춘다(TSK-14-03): 세션은 그대로인데 함께 쓰는 작업 공간·활성 작업 공간이 바뀌었을 때 세션 라우터가 부른다.
    /// </summary>
    public void RefreshShown() => RaiseShown();

    /// <summary>상태 표시줄 3번 구간 글. 비어 있으면 구간을 접는다.</summary>
    public string ShownTransactionText => Shown is { } t ? DescribeTransaction(t.Run != SessionRunState.NoSession, t.TxnPending) : string.Empty;

    /// <summary>
    /// 상태 표시줄·문맥 키가 보여 줄 세션(활성 문서의 세션: 전용 세션 또는 작업 세션). null 이면 지금 접속.
    /// </summary>
    public void Focus(Guid? sessionId)
    {
        if (_focus == sessionId && !_focusNone && _pending is null)
        {
            return;
        }

        _focus = sessionId;
        _focusNone = false;
        _pending = null;
        RaiseShown();
    }

    /// <summary>
    /// 활성 문서(워크스페이스)가 첫 실행 때 <paramref name="profile"/> 의 새 세션을 연다(TSK-14-01): 상태 표시줄은 「새 세션 · 첫 실행 때 연결」(TSK-14-03), 문맥 키
    /// <c>sessionBusy</c>·<c>txnPending</c> 은 꺼진다(같은 DB 의 다른 세션이 실행 중이어도 이 문서는 실행할 수 있다).
    /// </summary>
    public void FocusPending(ConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (_pending?.Profile == profile && !_focusNone)
        {
            return;
        }

        _pending = new Track(profile, dedicated: false);
        _focus = null;
        _focusNone = false;
        RaiseShown();
    }

    /// <summary>활성 문서에 세션이 없다(접속이 닫힌 SQL 탭): 상태 표시줄은 「세션 없음」 을 보이고 문맥 키는 꺼진다.</summary>
    public void FocusNothing()
    {
        if (_focusNone)
        {
            return;
        }

        _focusNone = true;
        _focus = null;
        _pending = null;
        RaiseShown();
    }
}
