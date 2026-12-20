using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Shell;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Core.Security;
using Oranda.Core.Sessions;
using Oranda.Core.Storage;
using Oranda.Language.Errors;
using Oranda.Platform.Storage;

namespace Oranda.App.Features.ConnectionManager;

public sealed partial class ConnectionService
{
    public async Task<ConnectOutcome> ConnectAsync(ConnectionProfile profile, string? password, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(profile);

        // 프로필마다 공유 작업 세션은 하나(CONN-06): 살아 있는 접속이 있으면 새로 열지 않고 지금 접속으로 바꾼다.
        if (LiveSessionOf(profile.Id) is { } existing)
        {
            Switch(existing);
            Connected?.Invoke(this, existing);
            return new ConnectOutcome(ConnectStatus.Connected, $"{profile.Name} 은(는) 이미 접속되어 있어 지금 접속으로 바꿨습니다.", existing, existing.Server.Version);
        }

        if (!HasRoomFor(profile.Id))
        {
            return new ConnectOutcome(ConnectStatus.Failed, $"접속은 {MaxSessions}개까지 열 수 있습니다. 쓰지 않는 접속을 끊고 다시 하세요.");
        }

        var secret = password;
        string? storeProblem = null;
        if (string.IsNullOrEmpty(secret))
        {
            (secret, storeProblem) = await TryLoadStoredAsync(profile).ConfigureAwait(false);
        }

        if (string.IsNullOrEmpty(secret))
        {
            var ask = $"'{profile.Name}' 의 비밀번호를 입력하세요.";
            return new ConnectOutcome(ConnectStatus.PasswordRequired, storeProblem is null ? ask : storeProblem + " " + ask);
        }

        using var credential = new SecureCredential(secret);
        ISession session;
        try
        {
            session = await _sessions.OpenAsync(profile, credential, SessionPurpose.Work, ct).ConfigureAwait(false);
        }
        catch (UnsupportedServerException ex)
        {
            var version = ex.ServerVersion ?? "(알 수 없음)";
            var reason = ex.Reason ?? ex.Message;
            return new ConnectOutcome(ConnectStatus.Unsupported, $"지원하지 않는 서버 버전 {version}: {reason}", null, version, reason);
        }
        catch (Exception ex) when (IsPasswordExpired(ex, profile))
        {
            var code = DbErrorClassification.CodeOf(ex);
            return new ConnectOutcome(ConnectStatus.PasswordExpired, $"비밀번호가 만료되었습니다{(code is null ? string.Empty : $"({code})")}. 새 비밀번호를 입력하세요.");
        }
        catch (Exception ex) when (IsDriverFailure(ex, profile))
        {
            return new ConnectOutcome(ConnectStatus.Failed, FirstLine(ex.Message));
        }

        ISession? replaced = null;
        ISession? duplicate = null;
        var full = false;
        lock (_sync)
        {
            if (_open.Count >= MaxSessions && !_open.Any(s => profile.Id != Guid.Empty && s.Profile.Id == profile.Id))
            {
                full = true; // 여는 동안 다른 접속이 자리를 채웠다
            }
            else if (_open.FirstOrDefault(s => profile.Id != Guid.Empty && s.Profile.Id == profile.Id) is { } same)
            {
                if (!_brokenIds.Contains(same.Id) && same.State != SessionState.Broken)
                {
                    // 같은 프로필을 동시에 두 번 접속했다: 먼저 열린 것을 쓰고 이것은 닫는다.
                    duplicate = session;
                    session = same;
                }
                else
                {
                    // 끊긴 접속을 다시 열었다: 같은 자리(콤보 번호)에 새 세션을 둔다.
                    replaced = same;
                    _open[_open.IndexOf(same)] = session;
                    _brokenIds.Remove(same.Id);
                    _reopened[same.Id] = session;
                }
            }
            else
            {
                _open.Add(session);
            }

            if (!full)
            {
                _active = session;
                _lastProfile = profile;
            }
        }

        if (!full)
        {
            Remember(profile.Id, secret);
        }

        if (full)
        {
            await CloseAsync(session).ConfigureAwait(false);
            RaiseChanged(); // 실행 상태가 닫은 세션을 지금 접속으로 잡았을 수 있다
            return new ConnectOutcome(ConnectStatus.Failed, $"접속은 {MaxSessions}개까지 열 수 있습니다. 쓰지 않는 접속을 끊고 다시 하세요.");
        }

        RaiseChanged();
        Connected?.Invoke(this, session);
        if (duplicate is not null)
        {
            await CloseAsync(duplicate).ConfigureAwait(false);
            return new ConnectOutcome(ConnectStatus.Connected, $"{profile.Name} 은(는) 이미 접속되어 있어 지금 접속으로 바꿨습니다.", session, session.Server.Version);
        }

        if (replaced is not null)
        {
            await CloseAsync(replaced).ConfigureAwait(false);
        }

        await RecordConnectedAsync(profile, ct).ConfigureAwait(false);
        return new ConnectOutcome(ConnectStatus.Connected, $"{profile.Name} 에 접속했습니다({VersionText(session.Server)}).", session, session.Server.Version);
    }

    public Task DisconnectAsync(CancellationToken ct) =>
        ActiveSession is { } active ? DisconnectAsync(active, ct) : Task.CompletedTask;

    public async Task DisconnectAsync(ISession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        ct.ThrowIfCancellationRequested();
        if (!Remove(session))
        {
            return;
        }

        // 접속 끊기는 화면에 먼저 반영하고 세션은 그 뒤에 닫는다. 닫기는 UI 스레드 밖에서 시간 제한을 두고 기다린다.
        RaiseChanged();
        await CloseAsync(session).ConfigureAwait(false);
    }

    public async Task<ConnectOutcome> OpenSessionAsync(Guid profileId, CancellationToken ct)
    {
        ConnectionProfile? profile;
        string? secret;
        lock (_sync)
        {
            profile = profileId == Guid.Empty ? null : _open.FirstOrDefault(s => s.Profile.Id == profileId)?.Profile;
            if (profile is not null && CountOf(profileId) >= MaxSessionsPerProfile)
            {
                return new ConnectOutcome(ConnectStatus.Failed, FullText);
            }

            secret = _secrets.TryGetValue(profileId, out var remembered) ? remembered.Secret.ToString() : null;
        }

        if (profile is null)
        {
            return new ConnectOutcome(ConnectStatus.Failed, "그 DB 의 접속이 열려 있지 않습니다. 먼저 접속하세요.");
        }

        if (string.IsNullOrEmpty(secret))
        {
            (secret, _) = await TryLoadStoredAsync(profile).ConfigureAwait(false);
        }

        if (string.IsNullOrEmpty(secret))
        {
            return new ConnectOutcome(ConnectStatus.PasswordRequired, $"'{profile.Name}' 의 비밀번호를 입력하세요.");
        }

        ISession session;
        try
        {
            using var credential = new SecureCredential(secret);
            session = await _sessions.OpenAsync(profile, credential, SessionPurpose.Work, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is UnsupportedServerException || IsDriverFailure(ex, profile))
        {
            return new ConnectOutcome(ConnectStatus.Failed, FirstLine(ex.Message));
        }

        string? refused = null;
        lock (_sync)
        {
            if (!_open.Any(s => s.Profile.Id == profileId))
            {
                refused = "여는 사이에 그 DB 의 접속이 끊겼습니다.";
            }
            else if (CountOf(profileId) >= MaxSessionsPerProfile)
            {
                refused = FullText; // 여는 동안 다른 쪽이 자리를 채웠다
            }
            else
            {
                _extra.Add(session);
            }
        }

        // 실행 상태는 새 작업 세션을 지금 접속으로 잡는다(SessionOpened): 목록이 바뀐 것을 알려 지금 접속으로 되돌리게 한다.
        if (refused is not null)
        {
            await CloseAsync(session).ConfigureAwait(false);
            RaiseChanged();
            return new ConnectOutcome(ConnectStatus.Failed, refused);
        }

        RaiseChanged();
        return new ConnectOutcome(ConnectStatus.Connected, $"{profile.Name} 에 세션을 하나 더 열었습니다.", session, session.Server.Version);
    }

    private static string FullText => $"같은 DB 에는 세션을 {MaxSessionsPerProfile}개까지 열 수 있습니다. 쓰지 않는 워크스페이스를 닫거나 세션을 함께 쓰세요.";

    /// <summary>프로필의 열린 작업 세션 수(접속 + 더 연 세션). _sync 안에서 부른다.</summary>
    private int CountOf(Guid profileId) =>
        _open.Count(s => s.Profile.Id == profileId) + _extra.Count(s => s.Profile.Id == profileId);

    /// <summary>열린 접속의 비밀번호를 메모리에 둔다(같은 DB 에 세션을 더 열 때 다시 묻지 않게). 저장소에는 쓰지 않는다.</summary>
    private void Remember(Guid profileId, string secret)
    {
        if (profileId == Guid.Empty)
        {
            return;
        }

        lock (_sync)
        {
            if (_secrets.Remove(profileId, out var old))
            {
                old.Dispose();
            }

            _secrets[profileId] = new SecureCredential(secret);
        }
    }

    /// <summary>
    /// 목록에서 뺀다. 접속이었고 같은 DB 에 더 연 세션이 있으면 그중 처음 연 것이 같은 자리의 접속이 된다(지금 접속이었으면 그것이 지금 접속).
    /// 아니면 지금 접속이었을 때 남은 것 중 마지막에 연 접속이 지금 접속이 된다(없으면 null, 프로필은 「다시 접속」용으로 남긴다).
    /// 프로필의 세션이 모두 닫히면 메모리의 비밀번호도 지운다. 빼지 않았으면(목록에 없음) false.
    /// </summary>
    private bool Remove(ISession session)
    {
        lock (_sync)
        {
            if (_extra.Remove(session))
            {
                _brokenIds.Remove(session.Id);
                return true;
            }

            var index = _open.IndexOf(session);
            if (index < 0)
            {
                return false;
            }

            _brokenIds.Remove(session.Id);
            ISession? promoted = null;
            if (_extra.FirstOrDefault(s => s.Profile.Id == session.Profile.Id) is { } next)
            {
                _extra.Remove(next);
                _open[index] = next;
                promoted = next;
            }
            else
            {
                _open.RemoveAt(index);
                if (_secrets.Remove(session.Profile.Id, out var secret))
                {
                    secret.Dispose();
                }
            }

            if (ReferenceEquals(_active, session))
            {
                _lastProfile = session.Profile;
                _active = promoted ?? (_open.Count == 0 ? null : _open[^1]);
            }

            return true;
        }
    }

    /// <summary>프로필의 살아 있는(끊기지 않은) 작업 세션.</summary>
    private ISession? LiveSessionOf(Guid profileId)
    {
        lock (_sync)
        {
            return profileId == Guid.Empty
                ? null
                : _open.FirstOrDefault(s => s.Profile.Id == profileId && !_brokenIds.Contains(s.Id) && s.State != SessionState.Broken);
        }
    }

    /// <summary>새 접속을 열 자리가 있는지(같은 프로필의 끊긴 접속을 바꿔 여는 것은 자리를 더 쓰지 않는다).</summary>
    private bool HasRoomFor(Guid profileId)
    {
        lock (_sync)
        {
            return _open.Count < MaxSessions || (profileId != Guid.Empty && _open.Any(s => s.Profile.Id == profileId));
        }
    }

    /// <summary>닫기 전 ROLLBACK 을 기다리는 최대 시간(<see cref="CloseAsync"/>). 넘기면 버리고 닫는다.</summary>
    internal static readonly TimeSpan RollbackBeforeCloseTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// 세션 닫기를 호출한 스레드(UI)에서 떼어 내고 <see cref="TimedClose.Timeout"/> 까지만 기다린다.
    /// 드라이버의 Dispose 는 서버가 응답하지 않으면 끝나지 않을 수 있으므로 UI 스레드에서 직접 기다리지 않는다.
    /// 닫기 전에 시간 제한(<see cref="RollbackBeforeCloseTimeout"/>)을 둔 ROLLBACK 을 보낸다(TSK-14-08): 닫는 경로는 모두 미커밋을 묻고 커밋·롤백했거나
    /// 미커밋이 없다고 본 뒤이므로, 남은 변경이 있더라도 정상 로그오프가 그것을 확정하지 않게 한다. 끊긴 세션에는 보내지 않는다.
    /// </summary>
    internal static Task CloseAsync(ISession session, Action<string>? warn = null, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        return TimedClose.RunAsync(() => RollbackThenDisposeAsync(session), "세션 " + session.Id.ToString("N")[..8], warn, timeout);
    }

    private static async ValueTask RollbackThenDisposeAsync(ISession session)
    {
        if (session.State is SessionState.Idle or SessionState.Busy)
        {
            using var cts = new CancellationTokenSource(RollbackBeforeCloseTimeout);
            var rollback = Task.Run(() => session.RollbackAsync(cts.Token), CancellationToken.None);
            try
            {
                await rollback.WaitAsync(RollbackBeforeCloseTimeout).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // 응답이 없거나 실패해도 닫기는 계속한다(멈춘 서버 때문에 닫기가 막히지 않게). 늦게 끝난 롤백의 예외는 관찰만 한다.
                // 기다림이 토큰 시한보다 먼저 끝났을 수 있다: 잠금 대기를 확실히 그만두게 취소한다(PHC-3).
                cts.Cancel();
                _ = rollback.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            }
        }

        await session.DisposeAsync().ConfigureAwait(false);
    }

    public async Task<ConnectOutcome> ReconnectAsync(string? password, CancellationToken ct)
    {
        var profile = LastProfile;
        if (profile is null)
        {
            return new ConnectOutcome(ConnectStatus.Failed, "다시 접속할 접속 정보가 없습니다.");
        }

        // 저장소의 최신 값(이름·주소를 고쳤을 수 있다)을 우선한다.
        var doc = await _store.LoadAsync(ct).ConfigureAwait(false);
        var fresh = doc.Value.Profiles.FirstOrDefault(p => p.Id == profile.Id) ?? profile;
        return await ConnectAsync(fresh, password, ct).ConfigureAwait(false);
    }

    private static string VersionText(ServerInfo server) =>
        server.IsAutonomous ? "ADB"
        : server.Dbms != Dbms.Oracle && ConnectionStatusViewModel.VersionLabel(server.Dbms, server.Version) is { Length: > 0 } other ? other
        : ServerLabel(server.Version) ?? server.Version;
}
