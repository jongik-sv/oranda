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

// PlsqlEditorViewModel 의 일부: 서버 소스 변경 확인·차이 보기, 마지막 DDL 시각 읽기, 컴파일 전 서버 소스 보관(변경 일지).
public sealed partial class PlsqlEditorViewModel
{
    /// <summary>편집을 시작한 뒤 보이는 쪽의 서버 소스가 바뀌었다(문맥 키 <c>serverSourceChanged</c>).</summary>
    public bool ServerSourceChanged
    {
        get => _current.ServerChanged;
        set => SetServerChanged(_current, value);
    }

    /// <summary>차이 보기 글자(<c>-</c> 내 쪽만, <c>+</c> 서버만). 닫혀 있으면 빈 문자열.</summary>
    [ObservableProperty]
    public partial string DiffText { get; set; } = string.Empty;

    /// <summary>나란히 보기 행(왼쪽 = 서버, 오른쪽 = 내 소스). 차이가 없거나 닫혀 있으면 빈 목록.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<MapperDiffRow> DiffRows { get; set; } = [];

    partial void OnDiffTextChanged(string value)
    {
        if (value.Length == 0)
        {
            DiffRows = [];
        }
    }

    /// <summary>내 소스와 서버 소스의 차이를 글자·나란히 보기 행으로 채운다. 차이가 없으면 둘 다 비운다.</summary>
    private void FillDiff(PlsqlSourcePart part, string server)
    {
        DiffText = PlsqlSourceText.BuildDiff(part.Editor.Text, server);
        DiffRows = DiffText.Length == 0
            ? []
            : MapperDiffRow.Section(null, MapperLineDiff.Build(PlsqlSourceText.ForCompare(server), PlsqlSourceText.ForCompare(part.Editor.Text), 1, 1), sideBySide: true);
    }

    private void SetServerChanged(PlsqlSourcePart part, bool value)
    {
        if (part.ServerChanged == value)
        {
            return;
        }

        part.ServerChanged = value;
        if (ReferenceEquals(part, _current))
        {
            OnPropertyChanged(nameof(ServerSourceChanged));
            OnPropertyChanged(nameof(HasConflictBanner));
            SyncKeys();
        }
    }

    /// <summary>서버 소스가 열 때와 달라졌는지 지금 확인한다(보이는 쪽). 달라졌으면 차이 보기를 채운다.</summary>
    public Task<bool> CheckServerChangedAsync(CancellationToken ct = default) => CheckServerChangedAsync(_current, ct);

    private async Task<bool> CheckServerChangedAsync(PlsqlSourcePart part, CancellationToken ct)
    {
        if (part.Target is null || _session is null || ResolveMeta() is not { } meta)
        {
            return false;
        }

        var session = _session;
        var target = part.Target;
        var now = await ReadLastDdlAsync(meta, session, target, ct).ConfigureAwait(true);
        var changed = part.Baseline is not null && now is not null && now != part.Baseline;
        if (changed)
        {
            part.ServerSource = await OffUi(() => meta.GetSourceAsync(session, target, ct)).ConfigureAwait(true);
            if (ReferenceEquals(part, _current))
            {
                FillDiff(part, part.ServerSource);
            }
        }

        SetServerChanged(part, changed);
        return changed;
    }

    /// <summary>차이 보기 열기(보이는 쪽의 서버 소스를 새로 읽어 내 소스와 비교).</summary>
    public async Task ShowServerDiffAsync(CancellationToken ct = default)
    {
        var part = _current;
        if (part.Target is null || _session is null || ResolveMeta() is not { } meta)
        {
            return;
        }

        try
        {
            part.ServerSource = await meta.GetSourceAsync(_session, part.Target, ct).ConfigureAwait(true);
            if (!ReferenceEquals(part, _current))
            {
                return;
            }

            FillDiff(part, part.ServerSource);
            if (DiffText.Length == 0)
            {
                DiffText = "(차이 없음)";
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            StatusText = "서버 소스를 읽지 못했다: " + ex.Message;
        }
    }

    public void CloseDiff() => DiffText = string.Empty;

    private static async Task<DateTime?> ReadLastDdlAsync(IMetadataProvider meta, ISession session, DbObjectRef target, CancellationToken ct)
    {
        var sections = await OffUi(() => meta.GetDetailPartAsync(session, target, DetailPart.General, ct)).ConfigureAwait(true); // 「일반」만(DL-1)
        var row = sections.FirstOrDefault(s => s.Title == "일반")?.Rows.FirstOrDefault(r => r.Count > 1 && Equals(r[0], "마지막 DDL"));
        return row?[1] switch
        {
            DateTime d => d,
            DateTimeOffset o => o.UtcDateTime,
            _ => null,
        };
    }

    /// <summary>
    /// 변경 일지(TSK-13-07): 컴파일이 서버 소스를 덮어쓰기 직전에 지금 서버에 있는 소스를 보관한다(같은 내용은 기록기가 쌓지 않는다).
    /// 객체가 아직 없으면(새 객체) 보관할 것이 없어 건너뛴다. 읽기 실패는 일지에 이유만 남기고 컴파일은 계속한다.
    /// 문장에 <c>ChangeTarget</c> 을 두지 않으므로 실행 엔진의 DDL 보관과 겹치지 않는다.
    /// </summary>
    private async Task ArchiveServerSourceAsync(IMetadataProvider? meta, DbObjectRef target, CancellationToken ct)
    {
        if (meta is null || _session is null || ResolveEvents() is not { } events)
        {
            return;
        }

        var entry = new JournalEntry
        {
            CapturedAt = DateTimeOffset.UtcNow,
            ProfileId = _session.Profile.Id,
            ProfileName = _session.Profile.Name,
            DbKey = _session.DbKey,
            ServerName = _session.Profile.DataSource,
            Owner = target.Owner,
            Name = target.Name,
            ObjectType = target.ObjectType,
            Cause = JournalCause.Compile,
            StatementSummary = $"컴파일 {target.ObjectType} {target.Owner}.{target.Name}",
        };
        try
        {
            // 보관이 컴파일을 오래 붙잡지 않게 제한 시간을 둔다(사용자 취소는 그대로 전파).
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            string source;
            try
            {
                var session = _session;
                var token = limit.Token;
                source = await OffUi(() => meta.GetSourceAsync(session, target, token)).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("10초 안에 읽지 못했다");
            }

            if (!string.IsNullOrWhiteSpace(source))
            {
                // 되돌리기로 새 편집기에 열면 바로 컴파일되는 글자(CREATE OR REPLACE + 소유자)로 보관한다.
                events.Publish(new ChangeSnapshotCaptured(entry with { PreviousDdl = PlsqlSourceText.ToEditorText(source, target.Owner, out _) }));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidOperationException)
        {
            // 소스를 찾을 수 없다: 새 객체라 보관할 이전 소스가 없다.
        }
        catch (Exception ex)
        {
            events.Publish(new ChangeSnapshotCaptured(entry with { FailureReason = "서버 소스를 읽지 못했다: " + ex.Message }));
        }
    }
}
