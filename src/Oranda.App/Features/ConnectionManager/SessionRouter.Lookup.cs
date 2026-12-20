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

// SessionRouter 의 일부: 기능·도구 창이 쓸 세션을 묻는 정적 조회(컨테이너의 라우터 찾기 포함).
public sealed partial class SessionRouter
{
    /// <summary>컨테이너의 라우터. 처음이면 만든다(그때의 <see cref="SqlEditorHost.Current"/> 를 쓴다).</summary>
    public static SessionRouter Resolve(ServiceContainer container)
    {
        ArgumentNullException.ThrowIfNull(container);
        if (Find(container) is { } found)
        {
            return found;
        }

        // 접속 서비스를 처음 만들면 그 안에서 라우터도 만든다(ConnectionManagerCommands.Resolve → 여기). 그래서 잠금 밖에서 먼저 꺼내고,
        // 잠근 뒤 다시 본다(라우터가 둘 생기거나 두 잠금을 거꾸로 잡지 않게).
        var connections = ConnectionManagerCommands.Resolve(container);
        var dedicated = DedicatedSessionCommands.Resolve(container);
        lock (Gate)
        {
            if (Routers.TryGetValue(container, out var existing))
            {
                return existing;
            }

            var bus = container.GetService<IEventBus>();
            var settings = container.GetService<Shell.Settings.SettingsService>();
            var router = new SessionRouter(connections, SqlEditorHost.Current, ExecutionState.For(bus), dedicated, bus)
            {
                ConfirmSwitch = (session, ct) => ExecutionCommands.Resolve(container).ConfirmSwitchAsync(session, ct),
                ConfirmUncommitted = (session, ct) => ExecutionCommands.Resolve(container).ConfirmConnectionUncommittedAsync(session, ct),
                ConfirmCloseUncommitted = (session, ct) => ExecutionCommands.Resolve(container).ConfirmConnectionCloseAsync(session, ct), // 세션을 닫는 경로: 커밋·롤백 상한(PHC-3)
                ConfirmCancelRunning = (sessions, ct) => ExecutionCommands.Resolve(container).ConfirmCancelRunningAsync(sessions, ct),
                SessionPerWorkspace = () => settings?.Current.Workspace.SessionPerWorkspace ?? true,
            };
            if (container.GetService<Shell.Docking.DockWorkspace>() is { } docking)
            {
                router.ActiveDocument = () => docking.ActiveDocument?.Panel; // 문서를 바꾸면 전용 세션 등록부(FocusSync)가 다시 맞춘다

                // 문서 탭 × 로 닫을 때도 작업 공간만 쓰던 세션의 미커밋을 묻는다(전용 세션 확인이 이미 가드를 돌리면 그것으로 충분하다).
                var previous = docking.CloseConfirm;
                docking.CloseConfirm = document => previous?.Invoke(document) ?? router.CloseConfirmFor(document);
            }

            Routers.Add(container, router);
            if (container.GetService<ShellController>() is { } shell)
            {
                // 창 테두리(환경 색)는 활성 문서의 접속을, 창 제목 [운영] 은 열린 접속 모두를 따른다.
                void Follow()
                {
                    shell.ActiveEnvironmentColor = router.ShownSession?.Profile.Color;
                    shell.ActiveEnvironment = router.ShownSession?.Profile.Environment;
                    shell.ProductionOpen = connections.Sessions.Any(s => s.Profile.Environment == ConnectionEnvironment.Production);
                }

                router.Changed += (_, _) => Follow();
                Follow();
            }

            return router;
        }
    }

    /// <summary>
    /// 이미 만든 라우터(접속 서비스와 함께 생긴다). 없으면 null — 만들지 않는다(시작 때 Oracle 어셈블리를 깨우지 않게, 툴바 콤보·상태 표시줄이 쓴다).
    /// </summary>
    public static SessionRouter? Find(IServiceProvider? services) =>
        services is ServiceContainer container && Routers.TryGetValue(container, out var router) ? router : null;

    /// <summary>
    /// 서비스 공급자의 지금 접속(<see cref="IConnectionService.ActiveSession"/>). 탭을 따르지 않는 도구 창·명령이 쓴다.
    /// 접속 서비스가 없는 컨테이너(시험)면 세션 관리자의 마지막 작업 세션. 등록된 서비스만 본다(아직 접속 서비스가 없으면 접속도 없다 —
    /// 모르는 형을 찾느라 지연 어셈블리를 훑어 시작 때 Oracle 을 깨우지 않게, TSK-12-05).
    /// </summary>
    public static ISession? CurrentOf(IServiceProvider? services)
    {
        if (services?.GetRegisteredOrDefault<IConnectionService>() is { } connections)
        {
            return connections.ActiveSession;
        }

        return services?.GetRegisteredOrDefault<ISessionManager>()?.Sessions
            .LastOrDefault(s => s.Purpose == SessionPurpose.Work && s.State != SessionState.Closed);
    }

    /// <summary>
    /// 활성 문서의 접속(<see cref="ShownSession"/>: 활성 SQL 탭의 세션, 전용 세션 탭이면 그 세션, 접속 안 됨 탭이면 null).
    /// 라우터가 아직 없는 컨테이너면 <see cref="CurrentOf"/>. 활성 탭에서 도는 명령(@파일 실행·통계)이 쓴다.
    /// </summary>
    public static ISession? ShownOf(IServiceProvider? services) => Find(services) is { } router ? router.ShownSession : CurrentOf(services);

    /// <summary>
    /// 탭을 따르지 않는 도구(열 순서 바꾸기·무효 객체 컴파일·휴지통·PL/SQL 실행 창)가 DDL·블록을 보낼 세션(TSK-14-08). 고른 세션(<paramref name="picked"/>:
    /// 스키마 브라우저의 세션, 없으면 <see cref="CurrentOf"/>)과 같은 접속을 활성 SQL 작업 공간이 쓰고 있으면 그 작업 공간의 세션(<see cref="ShownSession"/>,
    /// 같은 DB 에 더 연 세션일 수 있다) — 지금 접속(프로필의 첫 세션)은 다른 작업 공간의 트랜잭션이라 DDL 의 암묵 커밋이 남의 변경을 확정할 수 있다.
    /// SQL 작업 공간이 활성이 아니거나 다른 접속이면 고른 세션 그대로.
    /// </summary>
    public static ISession? ForTool(IServiceProvider? services, ISession? picked = null)
    {
        var basis = picked ?? CurrentOf(services);
        if (basis is null || Find(services) is not { ActiveWorkspace: not null } router)
        {
            return basis;
        }

        return router.ShownSession is { State: not (SessionState.Closed or SessionState.Broken) } shown && shown.Profile.Id == basis.Profile.Id
            ? shown
            : basis;
    }

    /// <summary>
    /// 탭이 쓸 세션(<see cref="SessionFor"/>). 라우터가 아직 없는 컨테이너면 탭에 묶인 프로필의 작업 세션, 묶이지 않았으면 <see cref="CurrentOf"/>.
    /// </summary>
    public static ISession? ForTab(IServiceProvider? services, SqlEditorViewModel? tab)
    {
        if (Find(services) is { } router)
        {
            return router.SessionFor(tab);
        }

        return ForProfile(services, tab?.ConnectionProfileId);
    }

    /// <summary>
    /// 쓰기·커밋하는 기능(데이터 가져오기)이 쓸 탭의 세션(TSK-14-02). 라우터가 있으면 실행처럼 먼저 작업 공간의 세션을 고르고(<see cref="PrepareAsync"/>,
    /// 첫 실행 전인 자기 세션 작업 공간이면 새 세션을 연다) 못 고르면 null 이다(다른 작업 공간이 쓰는 접속의 세션으로 대신하지 않는다).
    /// 라우터가 아직 없는 컨테이너면 <see cref="ForTab"/>.
    /// </summary>
    public static Task<ISession?> ForWriteAsync(IServiceProvider? services, SqlEditorViewModel? tab, CancellationToken ct) =>
        Find(services) is { } router ? router.ForWriteAsync(tab, ct) : Task.FromResult(ForTab(services, tab));

    /// <summary><see cref="ForWriteAsync(IServiceProvider?, SqlEditorViewModel?, CancellationToken)"/> 의 라우터 쪽.</summary>
    public async Task<ISession?> ForWriteAsync(SqlEditorViewModel? tab, CancellationToken ct = default)
    {
        if (tab is not null && !await PrepareAsync(tab, ct).ConfigureAwait(true))
        {
            return null;
        }

        return SessionFor(tab);
    }

    /// <summary>프로필의 열린 작업 세션(없으면 null). 프로필이 null 이면 <see cref="CurrentOf"/>. PL/SQL 편집기처럼 SQL 탭이 아닌 문서가 쓴다.</summary>
    public static ISession? ForProfile(IServiceProvider? services, Guid? profile)
    {
        if (profile is not { } profileId)
        {
            return CurrentOf(services);
        }

        return services?.GetRegisteredOrDefault<IConnectionService>() is { } connections
            ? connections.SessionOf(profileId)
            : services?.GetRegisteredOrDefault<ISessionManager>()?.Sessions
                .LastOrDefault(s => s.Purpose == SessionPurpose.Work && s.State != SessionState.Closed && s.Profile.Id == profileId);
    }
}
