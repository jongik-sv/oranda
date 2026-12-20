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

// SessionRouter 의 일부: 접속 이름·세션 순번·프로필 이름(「접속 안 됨(이름)」).
public sealed partial class SessionRouter
{
    /// <summary>
    /// 접속 이름 「번호 - 사용자@이름」(툴바 콤보와 같다). 같은 DB 에 더 연 세션이면 뒤에 「 (2)」 처럼 그 접속 안의 순번을 붙인다(TSK-14-01).
    /// 순번은 세션을 열 때 정해져 앞 세션을 닫아도 밀리지 않는다(TSK-14-10, <see cref="NumberOf"/>). 열린 접속이 아니면 번호 없이.
    /// </summary>
    public string LabelOf(ISession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var name = $"{session.Profile.User}@{session.Profile.Name}";
        var index = _connections.SessionOf(session.Profile.Id) is { } primary ? _connections.Sessions.ToList().IndexOf(primary) : -1;
        var nth = NumberOf(session);
        if (index < 0 || nth <= 0)
        {
            return name;
        }

        var label = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{index + 1} - {name}");
        return nth == 1 ? label : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{label} ({nth})");
    }

    /// <summary>
    /// 세션의 그 접속 안 고정 순번(1 = 처음 연 접속, 더 연 세션은 열 때마다 2, 3, …). 열린 세션이 아니면 0.
    /// 닫힌 세션의 번호는 다시 쓰지 않는다(그 접속 세션이 모두 닫히면 다시 1부터). 끊긴 접속을 같은 자리에 다시 열면 그 자리의 번호(1)를 잇는다.
    /// </summary>
    public int NumberOf(ISession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        Renumber(session.Profile.Id);
        return _numbers.TryGetValue(session.Id, out var n) ? n.Number : 0;
    }

    /// <summary>그 프로필에 다음에 열 세션이 받을 순번(툴바 콤보 「새 세션 — … (n)」).</summary>
    public int NextNumberOf(Guid profileId)
    {
        Renumber(profileId);
        return _nextNumber.GetValueOrDefault(profileId, 1);
    }

    /// <summary>닫힌 세션의 번호를 버리고, 번호가 없는 열린 세션에 연 순서대로 번호를 준다.</summary>
    private void Renumber(Guid profileId)
    {
        var open = _connections.SessionsOf(profileId);
        var ids = open.Select(s => s.Id).ToHashSet();
        foreach (var stale in _numbers.Where(kv => kv.Value.ProfileId == profileId && !ids.Contains(kv.Key)).Select(kv => kv.Key).ToList())
        {
            _numbers.Remove(stale);
        }

        var held = _numbers.Values.Where(v => v.ProfileId == profileId).Select(v => v.Number).ToHashSet();
        var next = held.Count == 0 ? 1 : Math.Max(_nextNumber.GetValueOrDefault(profileId, 1), held.Max() + 1);
        for (var i = 0; i < open.Count; i++)
        {
            if (_numbers.ContainsKey(open[i].Id))
            {
                continue;
            }

            var number = i == 0 && !held.Contains(1) ? 1 : next; // 접속 자리(다시 연 접속 포함)는 1 을 잇는다
            _numbers[open[i].Id] = (profileId, number);
            held.Add(number);
            next = Math.Max(next, number + 1);
        }

        _nextNumber[profileId] = next;
    }

    /// <summary>프로필 이름. 열린 접속에서 먼저 찾고, 없으면 저장된 프로필 목록(처음 한 번 읽는다). 모르면 null.</summary>
    public string? ProfileName(Guid profileId)
    {
        if (_connections.Sessions.FirstOrDefault(s => s.Profile.Id == profileId) is { } open)
        {
            _names[profileId] = open.Profile.Name;
            return open.Profile.Name;
        }

        if (_names.TryGetValue(profileId, out var name))
        {
            return name;
        }

        _ = LoadNamesAsync();
        return null;
    }

    /// <summary>프로필 이름. 저장된 프로필을 아직 안 읽었으면 읽고 나서 답한다(「접속 안 됨」 묻기 글). 모르면 null.</summary>
    public async Task<string?> ProfileNameAsync(Guid profileId)
    {
        if (ProfileName(profileId) is { } name)
        {
            return name;
        }

        await LoadNamesAsync().ConfigureAwait(true);
        return _names.GetValueOrDefault(profileId);
    }

    private async Task LoadNamesAsync()
    {
        if (_namesLoading)
        {
            return;
        }

        _namesLoading = true;
        try
        {
            var doc = await _connections.LoadAsync(CancellationToken.None).ConfigureAwait(true);
            foreach (var p in doc.Value.Profiles)
            {
                _names[p.Id] = p.Name;
            }

            RaiseChanged();
        }
#pragma warning disable CA1031 // 이름을 못 읽어도 「접속 안 됨」 만 보이면 된다.
        catch (Exception e)
#pragma warning restore CA1031
        {
            System.Diagnostics.Trace.TraceWarning("접속 프로필 이름을 읽지 못했다: {0}", e.Message);
        }
        finally
        {
            _namesLoading = false; // 나중에 더한 프로필도 다시 읽을 수 있게
        }
    }
}
