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

// ChangeJournalViewModel 의 일부: 원복 묶음·문장 줄 선택, 원복 스크립트 미리 보기, 스크립트 열기·비교 명령.
public sealed partial class ChangeJournalViewModel
{
    internal RollbackQuery BuildRollbackQuery() => new()
    {
        Text = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim(),
        DbKey = CurrentConnectionOnly ? CurrentDbKeyProvider?.Invoke() ?? ResolveCurrentDbKey() : null,
        Table = ObjectFilter,
        Limit = PageSize,
    };

    /// <summary>
    /// 보기가 선택이 바뀔 때 알린다(어느 종류의 줄이든). DDL 보관본은 <see cref="SetSelectionAsync"/> 로 본문·차이를 채우고,
    /// 묶음·문장 줄은 그 묶음을 <see cref="SelectedGroup"/> 으로 두고 본문 칸에 문장 목록을 보인다.
    /// </summary>
    public async Task SetRowSelectionAsync(IReadOnlyList<IJournalRow> selected, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(selected);
        var first = selected.Count > 0 ? selected[0] : null;
        SelectedStatement = first as RollbackStatementItem;
        SelectedGroup = first switch
        {
            RollbackGroupItem g => g,
            RollbackStatementItem st => st.Parent,
            _ => null,
        };
        if (SelectedGroup is { } group)
        {
            var generation = ++_selectionGeneration; // 앞서 고른 DDL 의 차이 읽기가 늦게 끝나도 묶음 본문을 덮지 않게
            Selection = [];
            Diff.Clear();
            DiffTitle = "원복 스크립트를 읽는 중…";
            DetailTitle = $"#{group.Id} · {group.Group.ProfileName} · {group.CauseText} · {group.ScriptText}";
            DetailText = GroupDetail(group.Group);
            var (document, error) = _lastDocument is { } last && last.Id == group.Id
                ? (last.Document, last.Error)
                : await LoadDocumentAsync(group, ct).ConfigureAwait(true);
            if (generation != _selectionGeneration)
            {
                return;
            }

            _lastDocument = (group.Id, document, error);

            DetailText = GroupDetail(group.Group, document);
            ShowScriptPreview(group, document, error);
            return;
        }

        await SetSelectionAsync([.. selected.OfType<JournalItem>()], ct).ConfigureAwait(true);
    }

    /// <summary>묶음의 암호화 문서를 읽는다(문장 원문·바인드·원복 문장). 파일이 없거나 못 읽으면 문서 없이 이유만.</summary>
    private async Task<(RollbackScriptDocument? Document, string? Error)> LoadDocumentAsync(RollbackGroupItem group, CancellationToken ct)
    {
        if (!group.Group.HasScriptFile || ResolveRollbackStore() is not { } store)
        {
            return (null, null);
        }

        try
        {
            return (await store.LoadDocumentAsync(group.Id, ct).ConfigureAwait(true), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, ex.Message);
        }
    }

    /// <summary>
    /// 오른쪽 아래 칸: DML 묶음은 저장된 원복 스크립트를 「원복 스크립트 열기」 와 같은 글로 미리 보인다(새로 만들지 않는다).
    /// 보일 스크립트가 없으면 제목에 이유를 한 줄로 쓴다(빈 칸으로 두지 않는다).
    /// </summary>
    private void ShowScriptPreview(RollbackGroupItem group, RollbackScriptDocument? document, string? error)
    {
        Diff.Clear();
        if (!group.CanOpenScript)
        {
            // 상태는 확정·불완전·확인 필요인데 보관 파일이 없는 묶음(지워졌거나 기록하지 못함): 「없음: 확정 · N문장」 은 서로 어긋나 보인다.
            DiffTitle = group.Group.State is RollbackScriptState.Confirmed or RollbackScriptState.Incomplete or RollbackScriptState.Unverified
                ? "원복 스크립트를 읽지 못함: 보관된 파일이 없다"
                : "원복 스크립트 없음: " + group.ScriptText;
        }
        else if (error is not null)
        {
            DiffTitle = "원복 스크립트를 읽지 못했다: " + error;
        }
        else if (document is null)
        {
            DiffTitle = "원복 스크립트 없음: 보관된 파일을 찾지 못했다";
        }
        else
        {
            DiffTitle = $"원복 스크립트: #{group.Id.ToString(CultureInfo.InvariantCulture)} · {group.ScriptText}";
            // 큰 묶음(행 상한 100,000)은 원복 문장이 수십만 줄이 된다: 칸은 가상화되지 않으므로 앞부분만 보이고 나머지는 탭으로 연다.
            var lines = Core.Rollback.Script.RollbackScriptWriter.Write(group.Group, document).TrimEnd('\n').Split('\n');
            foreach (var line in lines.Take(MaxPreviewLines))
            {
                Diff.Add(new DiffLine(line, ' '));
            }

            if (lines.Length > MaxPreviewLines)
            {
                Diff.Add(new DiffLine(
                    $"-- … 나머지 {(lines.Length - MaxPreviewLines).ToString("N0", CultureInfo.CurrentCulture)}줄은 「원복 스크립트 열기」로 보세요", ' '));
            }
        }
    }

    internal static string GroupDetail(RollbackGroup group) => GroupDetail(group, null);

    // 치환한 뒤에 공백을 접는다: 먼저 접으면 「-- 메모」 줄 주석이 뒤 문장을 삼켜 그 뒤 바인드를 못 찾고, 값 안 줄바꿈이 한 줄 형식을 깬다.
    private static string OneLine(string text)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length > MaxStatementChars
            ? line[..MaxStatementChars] + "…(" + line.Length.ToString(CultureInfo.InvariantCulture) + "자)"
            : line;
    }

    /// <summary>
    /// 묶음 본문 칸: 문장마다 한 줄(「-- [1/3] 14:03:21 UPDATE … · 12행 · 12문장」). 문서가 있으면 문장 글의 바인드 자리를 저장된 값으로 바꿔 보인다
    /// (<see cref="BindLiteralSubstituter"/>, 실행한 문장은 그대로). 없으면 가린 요약.
    /// </summary>
    internal static string GroupDetail(RollbackGroup group, RollbackScriptDocument? document)
    {
        var total = group.Statements.Count;
        var stored = document?.Statements.ToDictionary(s => s.Seq) ?? [];
        var lines = group.Statements.OrderBy(x => x.Seq).Select(st =>
        {
            var row = new RollbackStatementItem(new RollbackGroupItem(group), st);
            var rows = st.RowsAffected is { } n ? $" · {n.ToString("N0", CultureInfo.CurrentCulture)}행" : string.Empty;
            var point = st.BeforePoint is { } p ? " · " + p.Text : string.Empty;
            var text = stored.TryGetValue(st.Seq, out var s) && !string.IsNullOrWhiteSpace(s.Text)
                ? OneLine(BindLiteralSubstituter.Substitute(s.Text, s.Binds))
                : row.SummaryText;
            return $"-- [{st.Seq.ToString(CultureInfo.InvariantCulture)}/{total.ToString(CultureInfo.InvariantCulture)}] {row.TimeText} {text}{rows}{point} · {row.ScriptText}";
        });
        var head = group.StateReason is { Length: > 0 } reason ? [$"-- {reason}"] : Array.Empty<string>();
        return string.Join('\n', head.Concat(lines));
    }

    /// <summary>「원복 스크립트 열기」: 원복 스크립트 탭(RB-43)을 명령으로 연다. 실행하지 않는다.</summary>
    public async Task<bool> OpenScriptAsync()
    {
        if (SelectedGroup is not { CanOpenScript: true } group)
        {
            StatusMessage = "원복 스크립트가 있는 커밋 묶음을 고르세요";
            return false;
        }

        var ok = await RunCommandAsync(RollbackCommandIds.OpenScript, new RollbackScriptArgs(group.Id)).ConfigureAwait(true);
        // 열기에 실패한 이유(키 없음·파일 없음)는 명령 처리기가 따로 알린다. 처리기가 던진 오류는 그 글을 남기고, 명령을 찾지 못했을 때만 아래 문구.
        StatusMessage = ok ? $"원복 스크립트 #{group.Id} 을(를) 여는 중(자동으로 실행하지 않는다)" : _commandError ?? "원복 스크립트를 열지 못했다";
        return ok;
    }

    /// <summary>「이 실행 전과 비교…」: 화면 3(RB-32)을 명령으로 연다. 묶음의 기준·커밋 시점과 표를 쓴다.</summary>
    public async Task<bool> CompareAsync()
    {
        if (SelectedGroup is not { } group || !CanCompare)
        {
            StatusMessage = "기준 시점이 기록된 커밋 묶음을 고르세요";
            return false;
        }

        // 묶음 줄은 묶음의 표 전부(GroupId 로 화면 3 이 안다), 문장 줄은 그 문장의 표.
        var table = SelectedStatement is { Parent: var parent } st && ReferenceEquals(parent, group) ? st.Statement.Table : null;
        var ok = await RunCommandAsync(RollbackCommandIds.ComparePoint, new PointCompareArgs(group.Group.ProfileId, group.Id, table, null, null, null)).ConfigureAwait(true);
        if (!ok)
        {
            StatusMessage = _commandError ?? "이 실행 전과 비교 화면을 열지 못했다";
        }

        return ok;
    }

    /// <summary>보기에 그 줄을 골라 보이라고 알린다(대화가 묶음을 열 때). 보기가 고르면 선택 바뀜이 미리 보기를 다시 채운다.</summary>
    internal event EventHandler<IJournalRow>? RevealRequested;

    /// <summary>
    /// 대화의 <c>open_with</c>(change_journal, group_id): 그 묶음 줄을 골라 원복 스크립트 미리 보기를 채우고 「원복 스크립트 열기」 를 한다(실행하지 않는다).
    /// 지금 목록(거르기 조건)에 그 묶음이 없으면 원복 스크립트 탭만 연다. 원복 실행은 늘 사람이 그 탭에서 한다.
    /// </summary>
    internal async Task<(bool Listed, bool Opened, string? Error)> OpenRollbackForAsync(long groupId, CancellationToken ct = default)
    {
        var row = _merged.OfType<RollbackGroupItem>().FirstOrDefault(g => g.Id == groupId);
        if (row is null)
        {
            await ReloadAsync(ct).ConfigureAwait(true);
            row = _merged.OfType<RollbackGroupItem>().FirstOrDefault(g => g.Id == groupId);
        }

        if (row is not null)
        {
            RevealRequested?.Invoke(this, row);
            await SetRowSelectionAsync([row], ct).ConfigureAwait(true);
            var opened = await OpenScriptAsync().ConfigureAwait(true);
            return (true, opened, opened ? null : StatusMessage);
        }

        var ok = await RunCommandAsync(RollbackCommandIds.OpenScript, new RollbackScriptArgs(groupId)).ConfigureAwait(true);
        return (false, ok, ok ? null : _commandError ?? "원복 스크립트를 열지 못했다");
    }

    /// <summary>마지막 명령 실행에서 처리기가 던진 오류 글(없으면 null).</summary>
    private string? _commandError;

    private async Task<bool> RunCommandAsync(string id, object arg)
    {
        _commandError = null;
        try
        {
            return await CommandRunner(id, arg).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _commandError = ex.Message;
            return false;
        }
    }
}
