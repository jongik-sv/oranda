using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Oranda.App.Features.Execution;
using Oranda.App.Shell;
using Oranda.App.Shell.Composition;
using Oranda.Core.Events;
using Oranda.Core.Security;
using Oranda.Core.Sessions;
using Oranda.Core.Shell;
using Oranda.Core.Storage;

namespace Oranda.App.Features.ConnectionManager;

/// <summary>
/// TSK-03-04 접속 관리자 화면 — 명령 처리기. 처리기 클래스에 <c>[OrandaCommand]</c> 를 달면 셸이 자동 수집한다(docs/design/ui-contract.md).
/// 명령 ID 는 commands.md 7장 「소유 Task = TSK-03-04」 행과 같다.
/// </summary>
public static class ConnectionManagerCommands
{
    private static readonly object Gate = new();

    /// <summary>이 파일이 등록하는 명령 ID 전체(시험이 등록 누락을 잡는다).</summary>
    public static readonly string[] Ids =
    [
        "oranda.conn.manage",
        "oranda.conn.switchSession",
        "oranda.conn.disconnect",
        "oranda.conn.reconnect",
        "oranda.conn.changePassword",
    ];

    /// <summary>
    /// 접속 서비스를 컨테이너에서 꺼낸다. 처음이면 만들어 등록한다(같은 서비스를 다른 기능이 <see cref="IConnectionService"/> 로 받는다).
    /// 셸 조립 파일을 고치지 않고 이 Task 안에서 끝내려는 방법이다.
    /// </summary>
    public static IConnectionService Resolve(ServiceContainer container)
    {
        ArgumentNullException.ThrowIfNull(container);
        lock (Gate)
        {
            if (container.GetService<IConnectionService>() is { } existing)
            {
                return existing;
            }

            var service = new ConnectionService(
                container.GetRequiredService<IConnectionStore>(),
                container.GetRequiredService<ICredentialStore>(),
                container.GetRequiredService<ISessionManager>(),
                container.GetRequiredService<IAppDataPaths>(),
                container.GetRequiredService<IEventBus>(),
                keys: container.GetService<ContextKeyService>(),
                services: container);
            container.AddInstance<IConnectionService>(service);

            // 탭 → 세션 고르기·창 테두리(환경 색)는 라우터가 맡는다. 접속 서비스와 함께 만들어 첫 접속부터 이벤트를 받는다
            // (시작 때 만들면 Oracle 어셈블리를 깨운다).
            var router = SessionRouter.Resolve(container);
            if (container.GetService<ContextKeyService>() is { } keys)
            {
                // DBMS 키는 지금 접속이 아니라 화면에 보이는(활성 탭의) 세션을 따른다: 전용 세션 탭은 지금 접속을 바꾸지 않는다.
                // 활성 탭이 바뀌거나 지금 접속이 바뀌면 라우터가 Changed 를 올린다.
                WatchDbmsKeys(router, keys, container);

                // 세션 모니터 권한 키(kill·trace)는 마지막에 연 접속이 아니라 지금 접속의 권한을 따른다.
                service.ActiveSessionChanged += (_, _) =>
                {
                    ApplyDbmsKeys(keys, container, router.ShownSession);
                    if (service.ActiveSession is { } active)
                    {
                        SessionMonitor.SessionMonitorCommands.ApplyPrivilegeKeys(keys, active.Server.Capabilities);
                    }
                    else
                    {
                        keys.Set("canKillSession", false);
                        keys.Set("canTraceSessions", false);
                    }
                };
            }

            return service;
        }
    }

    /// <summary>라우터의 보이는 세션이 바뀔 때마다(활성 탭·지금 접속) DBMS 키를 맞추게 한다.</summary>
    internal static void WatchDbmsKeys(SessionRouter router, ContextKeyService keys, IServiceProvider? services) =>
        router.Changed += (_, _) => ApplyDbmsKeys(keys, services, router.ShownSession);

    /// <summary>
    /// 보이는 세션(<paramref name="shown"/>)의 DBMS 로 「DBMS 가 못 하는 기능」 키(A5)와 「구현 없는 영역」 키(U1)를 맞춘다. 세션이 없으면 모두 켜 둔다.
    /// </summary>
    internal static void ApplyDbmsKeys(ContextKeyService keys, IServiceProvider? services, ISession? shown)
    {
        var dbms = shown?.Profile.Dbms;
        Shell.Features.DbmsFeatureKeys.Apply(keys, dbms);
        Shell.Features.DbmsServiceKeys.Apply(keys, services, dbms);

        // 「연결 끊기(DISCONNECT)」: 그 DBMS 카탈로그에 문장이 없으면(Tibero) 메뉴를 끄고 이유를 보인다(Kill 로 바꾸지 않는다, t4-decision Q2).
        keys.Set(SessionMonitor.SessionMonitorCommands.NoDisconnectKey,
            shown is { Profile.Dbms: not Oranda.Core.Connection.Dbms.Oracle } && SessionMonitor.SessionMonitorCommands.DisconnectStatement(services, shown, new Oranda.Core.Monitoring.SessionKey(1, 1, 1), immediate: false, rac: false) is null);
    }

    /// <summary>활성 탭이 쓸 접속이 열려 있지 않아 명령이 되지 않은 까닭.</summary>
    internal const string TabNotConnected = "이 탭의 접속이 열려 있지 않습니다. 접속한 뒤 다시 하세요.";

    /// <summary>
    /// 저장된 프로필로 접속한다(비밀번호가 없으면 묻는다, 접속 관리자와 같은 순서). 접속 안 됨 탭의 「다시 접속」 이 쓴다.
    /// 연 작업 세션, 프로필이 없거나 못 열었거나 사용자가 취소하면 null.
    /// </summary>
    public static async Task<ISession?> ConnectProfileAsync(ServiceContainer container, Guid profileId)
    {
        ArgumentNullException.ThrowIfNull(container);
        var service = Resolve(container);
        var doc = await service.LoadAsync(CancellationToken.None).ConfigureAwait(true);
        if (doc.Value.Profiles.FirstOrDefault(p => p.Id == profileId) is not { } profile)
        {
            return null;
        }

        var owner = container.GetService<ShellController>()?.MainWindow;
        var vm = new ConnectionManagerViewModel(service)
        {
            AskPassword = p => owner is null ? Task.FromResult<string?>(null) : ConnectionDialogs.PromptPasswordAsync(owner, p),
            AskChangePassword = (p, old) => owner is null
                ? Task.FromResult<(string? Old, string New)?>(null)
                : ConnectionDialogs.ChangePasswordAsync(owner, p, old),
        };
        var outcome = await vm.ConnectWithPromptsAsync(profile).ConfigureAwait(true);
        if (outcome is { IsConnected: false, Message: { Length: > 0 } message })
        {
            ExecutionLog.For(container.GetService<IEventBus>()).AddMessage(MessageKind.Error, $"「{profile.Name}」 접속 실패: {message}");
        }

        return outcome?.IsConnected == true ? service.SessionOf(profileId) : null;
    }

    /// <summary>
    /// 「세션 새로 고침」(상태 표시줄 단추·메뉴 「다시 접속」): 보이는 접속(활성 탭의 접속)이 끊겼으면 그 접속, 탭의 접속이 닫혔으면(「접속 안 됨(이름)」)
    /// 그 프로필에 다시 접속한다. 다시 연 세션이 끊긴 자리를 이어받으므로 탭·작업 공간은 그대로 새 세션을 쓴다(<see cref="IConnectionService.ReopenedAs"/>).
    /// 다시 붙을 대상이 없으면 false(부른 쪽이 마지막 접속으로 다시 붙는 예전 동작을 쓴다).
    /// </summary>
    public static async Task<bool> ReconnectShownAsync(ServiceContainer container)
    {
        ArgumentNullException.ThrowIfNull(container);
        if (SessionRouter.Find(container) is not { } router)
        {
            return false;
        }

        if (ReconnectTarget(router) is not { } profileId)
        {
            return false;
        }

        await router.ReconnectAsync(profileId, () => ConnectProfileAsync(container, profileId)).ConfigureAwait(true);
        return true;
    }

    /// <summary>「다시 접속」 이 붙을 프로필: 보이는 끊긴 접속, 또는 활성 탭의 닫힌 접속. 없으면 null.</summary>
    internal static Guid? ReconnectTarget(SessionRouter router) =>
        router.ShownSession is { } shown && router.IsBroken(shown) ? shown.Profile.Id : router.ShownMissing;

    /// <summary>「접속 끊기」 가 끊을 세션: 보이는 접속, 없으면 지금 접속. 활성 탭의 접속이 이미 닫혔으면 null.</summary>
    internal static ISession? DisconnectTarget(SessionRouter router, IConnectionService service) =>
        router.ShownSession is { } shown && service.IsOpen(shown) ? shown
        : router.ShownMissing is null ? service.ActiveSession : null;
}

/// <summary>접속 메뉴·명령 팔레트의 접속 명령(CONN-01~04).</summary>
[OrandaCommand("oranda.conn.manage", CommandCategory.Connection, Icon = "connect", Placements = ["menu:file/connection/connManage@310", "toolbar:main/connManage@10"])]
[OrandaCommand("oranda.conn.switchSession", CommandCategory.Connection, Enablement = "sqlDocActive || plsqlDocActive", Placements = ["menu:file/connection/connSwitch@311"])]
[OrandaCommand("oranda.conn.disconnect", CommandCategory.Connection, Enablement = "hasSession", Icon = "disconnect", Placements = ["menu:file/connection/connDisconnect@312", "toolbar:main/connDisconnect@20"])]
[OrandaCommand("oranda.conn.reconnect", CommandCategory.Connection, Enablement = "sessionBroken", Placements = ["menu:file/connection/connReconnect@313"])]
[OrandaCommand("oranda.conn.changePassword", CommandCategory.Connection, Enablement = "hasSession", Placements = ["menu:file/connection/connChangePassword@410"])]
public sealed class ConnectionCommandHandler(ServiceContainer container) : ICommandHandler
{
    private ConnectionManagerWindow? _window;

    public async Task ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var service = ConnectionManagerCommands.Resolve(container);
        switch (context.CommandId)
        {
            case "oranda.conn.manage":
                await ShowManagerAsync(service).ConfigureAwait(true);
                break;
            case "oranda.conn.switchSession":
                // 오렌지 F7: 툴바 접속 콤보를 펼친다. 열린 접속이 없으면 접속 관리자.
                if (ConnectionComboViewModel.For(container)?.OpenList() != true)
                {
                    await ShowManagerAsync(service).ConfigureAwait(true);
                }

                break;
            case "oranda.conn.disconnect":
                await DisconnectAsync(service, cancellationToken).ConfigureAwait(true);
                break;
            case "oranda.conn.reconnect":
                // 보이는 끊긴 접속에 다시 붙는다(접속이 여럿이면 마지막 접속이 아니다). 대상이 없을 때만 마지막 접속에 다시 붙는다.
                if (!await ConnectionManagerCommands.ReconnectShownAsync(container).ConfigureAwait(true))
                {
                    await new ConnectionManagerViewModel(service) { AskPassword = Prompt }.ReconnectAsync().ConfigureAwait(true);
                }

                break;
            case "oranda.conn.changePassword":
                await ChangePasswordAsync(service, cancellationToken).ConfigureAwait(true);
                break;
        }
    }

    private Window? Owner => container.GetService<ShellController>()?.MainWindow;

    /// <summary>
    /// 보이는 접속(활성 SQL 탭의 접속, 그 밖의 문서·전용 세션 탭이면 지금 접속)을 끊는다. 미커밋이면 접속 이름을 밝혀 먼저 묻고,
    /// 취소하면 끊지 않는다(CONN-06). 접속(기본 세션)이면 같은 DB 에 더 연 세션도 모두 끊고(미커밋인 세션마다 묻는다, TSK-14-07),
    /// 작업 공간이 쓰는 추가 세션이면 그것만 끊는다(<see cref="SessionRouter.DisconnectAsync"/>). 활성 탭의 접속이 이미 닫혔으면 할 일이 없다.
    /// </summary>
    private async Task DisconnectAsync(IConnectionService service, CancellationToken ct)
    {
        var router = SessionRouter.Resolve(container);
        if (ConnectionManagerCommands.DisconnectTarget(router, service) is not { } target)
        {
            ExecutionLog.For(container.GetService<IEventBus>()).AddMessage(MessageKind.Info, "이 탭의 접속은 이미 닫혀 있습니다.");
            return;
        }

        await router.DisconnectAsync(target, ct).ConfigureAwait(true);
    }

    private Task<string?> Prompt(Oranda.Core.Connection.ConnectionProfile profile) =>
        Owner is { } owner ? ConnectionDialogs.PromptPasswordAsync(owner, profile) : Task.FromResult<string?>(null);

    private async Task ShowManagerAsync(IConnectionService service)
    {
        if (_window is { } open)
        {
            open.Activate();
            return;
        }

        var vm = new ConnectionManagerViewModel(service);
        await vm.LoadAsync().ConfigureAwait(true);
        var window = new ConnectionManagerWindow { DataContext = vm };
        vm.ImportConnections = () => ConnectionImport.ConnectionImportHandler.RunAsync(container, window, CancellationToken.None);
        vm.ExportConnections = () => ConnectionImport.ConnectionExportHandler.RunAsync(container, window, CancellationToken.None);
        window.Closed += (_, _) => _window = null;
        _window = window;
        if (Owner is { IsVisible: true } owner)
        {
            OwnerPlacementGuard.FitInside(owner, window);
            OwnerPlacementGuard.Hold(owner, window);
            await window.ShowDialog(owner).ConfigureAwait(true);
        }
        else
        {
            window.Show();
        }
    }

    private async Task ChangePasswordAsync(IConnectionService service, CancellationToken ct)
    {
        if (service.LastProfile is not { } profile || Owner is not { } owner)
        {
            return;
        }

        if (await ConnectionDialogs.ChangePasswordAsync(owner, profile, null).ConfigureAwait(true) is not { } request)
        {
            return;
        }

        var result = await service.ChangePasswordAsync(profile, request.Old, request.New, ct).ConfigureAwait(true);
        await ConnectionDialogs.MessageAsync(owner, result.Message).ConfigureAwait(true);
    }
}
