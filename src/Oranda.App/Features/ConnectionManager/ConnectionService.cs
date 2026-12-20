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

/// <summary>
/// <see cref="IConnectionService"/> 구현. 비밀번호는 <see cref="ICredentialStore"/> 에만 두고(data-model 5.1),
/// <c>connections.json</c> 에는 <c>credentialRef</c> 문자열만 남긴다.
/// </summary>
public sealed partial class ConnectionService : IConnectionService, IDisposable
{
    private readonly IConnectionStore _store;
    private readonly ICredentialStore _credentials;
    private readonly ISessionManager _sessions;
    private readonly IAppDataPaths _paths;
    private readonly IServiceProvider? _services; // DBMS 별 구현(IConnectionProbe·IDbErrorClassifier)을 고르는 선택기를 얻는 곳. null 이면 접속 시험·비밀번호 변경은 「드라이버 없음」
    private readonly IEventBus _events;
    private readonly ContextKeyService? _keys;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<IDisposable> _subscriptions = [];

    // 열린 작업 세션(연 순서)·끊긴 세션·지금 접속. 세션 이벤트는 아무 스레드에서나 오므로 _sync 안에서만 바꾼다.
    private readonly Lock _sync = new();
    private readonly List<ISession> _open = [];
    private readonly List<ISession> _extra = []; // 같은 DB 에 더 연 작업 세션(TSK-14-01, 연 순서)
    private readonly Dictionary<Guid, SecureCredential> _secrets = []; // 열린 접속의 비밀번호(메모리에만, 프로필의 세션이 모두 닫히면 지운다)
    private readonly HashSet<Guid> _brokenIds = [];
    private readonly Dictionary<Guid, ISession> _reopened = []; // 끊긴 접속 ID → 같은 자리에 다시 연 세션(TSK-14-07)
    private ISession? _active;
    private ConnectionProfile? _lastProfile;

    /// <summary>동시에 열 수 있는 접속(공유 작업 세션) 수. 전용 세션(D-017)·도구 세션(CONN-07)은 세지 않는다.</summary>
    public const int MaxSessions = 10;

    /// <summary>프로필 하나에 열 수 있는 작업 세션 수(접속 + 더 연 세션, TSK-14-01).</summary>
    public const int MaxSessionsPerProfile = 8;

    public ConnectionService(
        IConnectionStore store,
        ICredentialStore credentials,
        ISessionManager sessions,
        IAppDataPaths paths,
        IEventBus events,
        ContextKeyService? keys = null,
        IServiceProvider? services = null)
    {
        ArgumentNullException.ThrowIfNull(events);
        _store = store;
        _credentials = credentials;
        _sessions = sessions;
        _paths = paths;
        _services = services;
        _events = events;
        _keys = keys;
        _subscriptions.Add(events.Subscribe<SessionBroken>(this, OnBroken));
        _subscriptions.Add(events.Subscribe<SessionClosed>(this, OnClosed));
    }

    public event EventHandler? ActiveSessionChanged;

    public event EventHandler<ISession>? Connected;

    public void Dispose()
    {
        foreach (var s in _subscriptions)
        {
            s.Dispose();
        }

        lock (_sync)
        {
            foreach (var secret in _secrets.Values)
            {
                secret.Dispose();
            }

            _secrets.Clear();
        }

        _gate.Dispose();
    }

    /// <summary>공급자 어셈블리가 있고 선택기에 그 DBMS 의 세션 관리자가 있는 DBMS 만(<see cref="DbmsAvailability.Detect(string, IDbmsServiceSelector?)"/>).</summary>
    public IReadOnlyList<Dbms> AvailableDbms => DbmsAvailability.Detect(AppContext.BaseDirectory, DbmsServices.SelectorOf(_services));

    /// <summary>선택기에서 꺼낸 그 DBMS 의 드라이버 상태. 선택기나 구현이 없으면 null.</summary>
    public IDbmsDriverStatus? DriverStatusOf(Dbms dbms) => DbmsServices.Find<IDbmsDriverStatus>(_services, dbms);

    public ISession? ActiveSession
    {
        get
        {
            lock (_sync)
            {
                return _active;
            }
        }
    }

    public IReadOnlyList<ISession> Sessions
    {
        get
        {
            lock (_sync)
            {
                return [.. _open];
            }
        }
    }

    public ConnectionProfile? LastProfile
    {
        get
        {
            lock (_sync)
            {
                return _active?.Profile ?? _lastProfile;
            }
        }
    }

    public bool IsBroken
    {
        get
        {
            lock (_sync)
            {
                return _active is { } a && _brokenIds.Contains(a.Id);
            }
        }
    }

    public ISession? SessionOf(Guid profileId)
    {
        if (profileId == Guid.Empty)
        {
            return null;
        }

        lock (_sync)
        {
            return _open.FirstOrDefault(s => s.Profile.Id == profileId);
        }
    }

    public bool IsSessionBroken(Guid sessionId)
    {
        lock (_sync)
        {
            return _brokenIds.Contains(sessionId);
        }
    }

    public IReadOnlyList<ISession> SessionsOf(Guid profileId)
    {
        lock (_sync)
        {
            return profileId == Guid.Empty || _open.FirstOrDefault(s => s.Profile.Id == profileId) is not { } first
                ? []
                : [first, .. _extra.Where(s => s.Profile.Id == profileId)];
        }
    }

    public IReadOnlyList<ISession> AllSessions
    {
        get
        {
            lock (_sync)
            {
                return [.. _open.SelectMany(p => _extra.Where(s => s.Profile.Id == p.Profile.Id).Prepend(p))];
            }
        }
    }

    public bool IsOpen(ISession session)
    {
        lock (_sync)
        {
            return _open.Contains(session) || _extra.Contains(session);
        }
    }

    public ISession? ReopenedAs(ISession closed)
    {
        ArgumentNullException.ThrowIfNull(closed);
        lock (_sync)
        {
            var current = closed;
            while (_reopened.TryGetValue(current.Id, out var next))
            {
                current = next;
            }

            return ReferenceEquals(current, closed) ? null : current;
        }
    }

    /// <summary>
    /// 열린 작업 세션 하나를 지금 접속으로 바꾼다. 같은 DB 에 더 연 세션이면 그 접속(프로필의 첫 세션)이 지금 접속이 된다
    /// (지금 접속은 탭을 따르지 않는 도구 창이 쓰는 접속이다). 목록에 없으면 false.
    /// </summary>
    public bool Switch(ISession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_sync)
        {
            if (_extra.Contains(session))
            {
                session = _open.First(s => s.Profile.Id == session.Profile.Id);
            }
            else if (!_open.Contains(session))
            {
                return false;
            }

            if (ReferenceEquals(_active, session))
            {
                return true;
            }

            _active = session;
            _lastProfile = session.Profile;
        }

        RaiseChanged();
        return true;
    }

    private void OnBroken(SessionBroken e)
    {
        ISession? extra;
        lock (_sync)
        {
            if (!_open.Concat(_extra).Any(s => s.Id == e.SessionId) || !_brokenIds.Add(e.SessionId))
            {
                return;
            }

            extra = _extra.FirstOrDefault(s => s.Id == e.SessionId);
        }

        // 끊긴 추가 세션은 「다시 접속」 할 자리가 없다(다시 접속은 접속 자리만 다시 연다, TSK-14-07): 목록에서 빼 상한을 비우고 닫는다.
        // 그 세션을 쓰던 워크스페이스는 「접속 안 됨」 이 되어 다시 고르거나 새 세션을 연다. 서버는 미커밋을 이미 롤백했다.
        var removed = extra is not null && Remove(extra);
        RaiseChanged();
        if (removed)
        {
            _ = CloseBrokenLaterAsync(extra!);
        }
    }

    /// <summary>끊긴 추가 세션을 조금 뒤에 닫는다: 끊김 알림은 실패한 호출 안(예외 필터)에서 오므로 그 호출이 세션 잠금을 놓은 뒤에 닫는다.</summary>
    private static async Task CloseBrokenLaterAsync(ISession session)
    {
        await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        await CloseAsync(session).ConfigureAwait(false);
    }

    private void OnClosed(SessionClosed e)
    {
        // 밖에서 닫힌 접속(세션 관리자 정리 등)은 목록에서 뺀다. 「다시 접속」 은 LastProfile 로 한다.
        ISession? closed;
        lock (_sync)
        {
            closed = _open.Concat(_extra).FirstOrDefault(s => s.Id == e.SessionId);
        }

        if (closed is not null && Remove(closed))
        {
            RaiseChanged();
        }
    }

    private void RaiseChanged()
    {
        UpdateKeys();
        ActiveSessionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateKeys()
    {
        var broken = IsBroken;
        _keys?.Set("hasSession", ActiveSession is not null && !broken);
        _keys?.Set("sessionBroken", broken);
    }

    private static string FirstLine(string message)
    {
        var line = message.Split('\n', 2)[0].Trim();
        return line.Length == 0 ? message : line;
    }
}
