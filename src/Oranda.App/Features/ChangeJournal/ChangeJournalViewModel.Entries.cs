using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.HistoryScripts;
using Oranda.App.Features.Rollback;
using Oranda.App.Features.PlsqlEditor;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;
using Oranda.Core.Events;
using Oranda.Core.Journal;
using Oranda.Core.Metadata;
using Oranda.Core.Rollback;
using Oranda.Core.Shell;

namespace Oranda.App.Features.ChangeJournal;

// ChangeJournalViewModel 의 일부: DDL 보관본 줄 선택, 본문·차이 보기, 이전 DDL 을 편집기로 열기.
public sealed partial class ChangeJournalViewModel
{
    internal JournalQuery BuildQuery() => new()
    {
        Text = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText,
        DbKey = CurrentConnectionOnly ? CurrentDbKeyProvider?.Invoke() ?? ResolveCurrentDbKey() : null,
        Owner = ObjectFilter?.Owner,
        Name = ObjectFilter?.Name,
        OnlySucceeded = OnlySucceeded,
        Limit = PageSize,
    };

    /// <summary>보기가 선택이 바뀔 때 알린다. 본문과 차이를 새로 채운다.</summary>
    public async Task SetSelectionAsync(IReadOnlyList<JournalItem> selected, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(selected);
        Selection = selected;
        var generation = ++_selectionGeneration;
        Diff.Clear();
        DiffTitle = string.Empty;
        if (selected.Count == 0)
        {
            DetailTitle = string.Empty;
            DetailText = string.Empty;
            return;
        }

        var item = selected[0];
        DetailTitle = $"#{item.Id} {item.ObjectText} ({item.TypeText}) · {item.TimeText}";
        DetailText = item.Entry.PreviousDdl ?? item.Entry.FailureReason ?? string.Empty;

        JournalEntry? older = null;
        JournalEntry? newer = null;
        if (selected.Count >= 2)
        {
            var other = selected[1];
            if (!SameObject(item.Entry, other.Entry) || item.IsFailure || other.IsFailure)
            {
                DiffTitle = "같은 객체의 보관된 두 버전을 골라야 차이를 볼 수 있다";
                return;
            }

            (older, newer) = item.Id < other.Id ? (item.Entry, other.Entry) : (other.Entry, item.Entry);
        }
        else if (!item.IsFailure)
        {
            newer = item.Entry;
            try
            {
                older = await FindPreviousVersionAsync(item.Entry, ct).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                StatusMessage = "이전 버전을 읽지 못했다: " + ex.Message;
                return;
            }

            if (generation != _selectionGeneration)
            {
                return;
            }

            if (older is null)
            {
                DiffTitle = "이 객체의 이전 버전이 없다";
                return;
            }
        }
        else
        {
            return;
        }

        FillDiff(older!, newer!);
    }

    private void FillDiff(JournalEntry older, JournalEntry newer)
    {
        var text = PlsqlSourceText.BuildDiff(older.PreviousDdl ?? string.Empty, newer.PreviousDdl ?? string.Empty);
        DiffTitle = $"차이: #{older.Id} → #{newer.Id}";
        if (text.Length == 0)
        {
            DiffTitle += " (같은 내용)";
            return;
        }

        foreach (var line in text.TrimEnd('\n').Split('\n'))
        {
            Diff.Add(new DiffLine(line.Length >= 2 ? line[2..] : string.Empty, line.Length > 0 ? line[0] : ' '));
        }
    }

    private async Task<JournalEntry?> FindPreviousVersionAsync(JournalEntry entry, CancellationToken ct)
    {
        var store = ResolveStore();
        if (store is null)
        {
            return null;
        }

        var versions = await store.SearchAsync(new JournalQuery
        {
            DbKey = entry.DbKey,
            Owner = entry.Owner,
            Name = entry.Name,
            ObjectType = entry.ObjectType,
            OnlySucceeded = true,
            Limit = 200,
        }, ct).ConfigureAwait(true);
        return versions.FirstOrDefault(v => v.Id < entry.Id); // 최신 순이므로 첫 번째가 바로 앞 버전
    }

    private static bool SameObject(JournalEntry a, JournalEntry b)
        => a.DbKey == b.DbKey && a.Owner == b.Owner && a.Name == b.Name && a.ObjectType == b.ObjectType;

    /// <summary>이 항목의 이전 DDL 을 새 SQL 편집기에 연다. 실행하지 않는다. 보관 실패 항목은 false.</summary>
    public bool OpenInEditor(JournalItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Entry.PreviousDdl is null)
        {
            StatusMessage = "보관된 DDL 이 없는 항목이다";
            return false;
        }

        var ok = EditorOpener(BuildRestoreScript(item.Entry), item.Entry.ProfileId == Guid.Empty ? null : item.Entry.ProfileId);
        StatusMessage = ok ? "새 편집기에 열었다(자동으로 실행하지 않는다)" : "편집기를 열지 못했다";
        return ok;
    }

    /// <summary>되돌리기 스크립트: 어느 보관본인지 알리는 주석 + 이전 DDL + 실행 끝맺음(소스는 <c>/</c>, 그 밖은 <c>;</c>).</summary>
    public static string BuildRestoreScript(JournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var ddl = (entry.PreviousDdl ?? string.Empty).Trim();
        var header = $"-- 변경 일지 #{entry.Id}: {entry.Owner}.{entry.Name} ({entry.ObjectType}) {entry.CapturedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss} 이전 DDL\n"
            + "-- 확인한 뒤 직접 실행한다(자동으로 실행하지 않는다).\n";
        if (PlsqlSourceText.SourceTypes.Contains(entry.ObjectType))
        {
            // PL/SQL 단위는 끝의 ; 가 문장 끝이 아니라서 / 단독 줄로 끝맺어야 편집기가 한 문장으로 본다.
            // 서버 DDL 이 이미 / 줄을 가졌으면(TRIGGER 는 본문 뒤에 ALTER TRIGGER ... ENABLE 이 따라온다) 그대로 둔다.
            var hasSlash = ddl.Split('\n').Any(line => line.Trim() == "/");
            return header + (hasSlash ? ddl : ddl + "\n/") + "\n";
        }

        return header + (ddl.EndsWith(';') ? ddl : ddl + ";") + "\n";
    }

    private static bool OpenInNewEditor(string text, Guid? profileId)
    {
        var tab = SqlEditorHost.Current.NewDocument(text);
        tab.ConnectionProfileId = profileId;
        return true;
    }
}
