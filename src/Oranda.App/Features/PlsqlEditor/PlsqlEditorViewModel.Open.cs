using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.MyBatisWorkspace.Save;
using Oranda.App.Features.PlsqlRun;
using Oranda.App.Features.PlsqlWorkspace;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;
using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Core.History;
using Oranda.Core.Journal;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Shell;

namespace Oranda.App.Features.PlsqlEditor;

// PlsqlEditorViewModel 의 일부: 새 문서·파일·서버 객체 열기, 다시 읽기, 복원한 탭에 세션 붙이기.
public sealed partial class PlsqlEditorViewModel
{
    /// <summary>새 PL/SQL 문서(아직 서버 객체가 아님). 글자만 채운다.</summary>
    public void StartNew(string text, ISession? session)
    {
        _restoredProfileId = null;
        Session = session;
        UseSinglePart(null);
        Title = "새 PL/SQL";
        Editor.LoadText(text);
        Editor.ConnectionProfileId = session?.Profile.Id;
        StatusText = "새 문서 — 컴파일하면 서버에 만든다";
        SyncKeys();
    }

    /// <summary>
    /// 디스크의 PL/SQL 파일(<c>.pkb</c> 등)을 연 탭. 글은 파일 그대로이고 편집기가 파일에 묶인다(Ctrl+S = 그 파일에 저장, 인코딩 유지).
    /// 서버 객체는 아니므로 대상 없음 — 컴파일 때 머리글로 정한다(새 문서와 같다).
    /// </summary>
    public void StartFile(string path, string text, string encoding, ISession? session)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _restoredProfileId = null;
        Session = session;
        UseSinglePart(null);
        Title = System.IO.Path.GetFileName(path);
        Editor.LoadText(text);
        Editor.FilePath = path;
        Editor.Encoding = encoding;
        Editor.ConnectionProfileId = session?.Profile.Id;
        StatusText = "파일 — 컴파일하면 서버에 만든다";
        SyncKeys();
    }

    /// <summary>
    /// 서버에서 소스를 읽어 편집기에 채운다. 못 읽으면 예외 대신 상태 줄에 말하고 false.
    /// 패키지·타입은 <paramref name="target"/> 쪽(명세 또는 본문)을 보이고, 다른 쪽도 함께 읽는다. 다른 쪽이 서버에 없으면 빈 쪽(「본문 만들기」 안내)으로 둔다.
    /// </summary>
    public async Task<bool> OpenAsync(ISession session, DbObjectRef target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(target);

        _restoredProfileId = null;
        Session = session;
        var (want, other) = Arrange(target);
        Title = TitleOf(target);
        var gen = Interlocked.Increment(ref _generation);
        var meta = ResolveMeta();
        if (meta is null)
        {
            StatusText = "메타데이터 제공자가 없다";
            return false;
        }

        IsBusy = true;
        try
        {
            var ddl = await ReadLastDdlAsync(meta, session, want.Target!, ct).ConfigureAwait(true);
            var source = await meta.GetSourceAsync(session, want.Target!, ct).ConfigureAwait(true);
            if (gen != _generation)
            {
                return false;
            }

            Fill(want, source, ddl, session);
            want.Errors = await ReadErrorsAsync(meta, session, want, ct).ConfigureAwait(true);
            if (other is not null && gen == _generation)
            {
                await LoadCompanionAsync(meta, session, other, gen, ct).ConfigureAwait(true);
            }

            if (gen != _generation)
            {
                return false;
            }

            DiffText = string.Empty;
            WarningText = string.Empty;
            StatusText = $"{target.ObjectType} {target.Owner}.{target.Name}";
            PublishErrors(publish: false);
            RefreshMembers();
            RaiseSides();
            SyncKeys();
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            StatusText = "소스를 읽지 못했다: " + ex.Message;
            return false;
        }
        finally
        {
            if (gen == _generation)
            {
                IsBusy = false;
            }
        }
    }

    /// <summary>「서버 소스 다시 읽기」: 보이는 쪽만 서버에서 다시 읽는다(다른 쪽의 고친 글은 그대로).</summary>
    public async Task<bool> ReloadAsync(CancellationToken ct = default)
    {
        var part = _current;
        if (part.Target is not { } target || _session is not { } session || ResolveMeta() is not { } meta)
        {
            return false;
        }

        var gen = Interlocked.Increment(ref _generation);
        IsBusy = true;
        try
        {
            var ddl = await ReadLastDdlAsync(meta, session, target, ct).ConfigureAwait(true);
            var source = await meta.GetSourceAsync(session, target, ct).ConfigureAwait(true);
            if (gen != _generation)
            {
                return false;
            }

            Fill(part, source, ddl, session);
            part.Errors = await ReadErrorsAsync(meta, session, part, ct).ConfigureAwait(true);
            DiffText = string.Empty;
            WarningText = string.Empty;
            StatusText = $"{target.ObjectType} {target.Owner}.{target.Name}";
            PublishErrors(publish: false);
            RefreshMembers();
            RaiseSides();
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            StatusText = "소스를 읽지 못했다: " + ex.Message;
            return false;
        }
        finally
        {
            if (gen == _generation)
            {
                IsBusy = false;
            }
        }
    }

    /// <summary>서버에서 읽은 소스로 쪽을 채운다(서버 기준·첫 줄 보정·고침 없음).</summary>
    private void Fill(PlsqlSourcePart part, string source, DateTime? ddl, ISession session)
    {
        part.Baseline = ddl;
        part.ServerSource = source;
        part.Editor.LoadText(PlsqlSourceText.ToEditorText(source, part.Target?.Owner, out var shift));
        part.Line1Shift = shift;
        part.Editor.ConnectionProfileId = session.Profile.Id;
        part.Missing = false;
        part.Loaded = true;
        SetServerChanged(part, false);
    }

    /// <summary>
    /// 복원한 탭에 저장한 접속의 작업 세션을 붙이고, 저장한 <c>last_ddl_time</c> 과 서버를 견준다(다르면 충돌 배너). 글은 바꾸지 않는다.
    /// 패키지·타입에서 저장하지 않은 쪽(예전 형식의 한 쪽 탭)은 이때 서버에서 읽는다.
    /// 기다리는 탭이 아니거나 다른 프로필·작업 세션이 아닌 세션이면 붙이지 않고 false. 세션은 첫 await 앞에서 붙인다(두 번 붙지 않게).
    /// </summary>
    public async Task<bool> AttachSessionAsync(ISession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!AwaitingSession || session.Profile.Id != _restoredProfileId || session.Purpose != SessionPurpose.Work)
        {
            return false;
        }

        Session = session;
        if (Target is not { } target)
        {
            return true;
        }

        StatusText = $"{target.ObjectType} {target.Owner}.{target.Name}";
        IsBusy = true; // 견주는 동안 컴파일이 같은 세션에 겹치지 않게
        try
        {
            var gen = _generation;
            foreach (var part in Parts.ToList())
            {
                if (part.Loaded)
                {
                    await CheckServerChangedAsync(part, ct).ConfigureAwait(true);
                }
                else if (ResolveMeta() is { } meta)
                {
                    await LoadCompanionAsync(meta, session, part, gen, ct).ConfigureAwait(true);
                    PublishErrors(publish: false);
                    RefreshMembers();
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            StatusText = "서버 소스를 확인하지 못했다: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }

        RaiseSides();
        return true;
    }
}
