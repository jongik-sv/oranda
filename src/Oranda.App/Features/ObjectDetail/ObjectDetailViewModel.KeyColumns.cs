using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Localization;
using Oranda.App.Shell;
using Oranda.Core.Grid;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Shell;

namespace Oranda.App.Features.ObjectDetail;

public sealed partial class ObjectDetailViewModel
{
    /// <summary>true 면 인덱스·제약 구역이 선택돼 있고 열을 읽을 제공자가 있다(아래에 열 표가 보인다).</summary>
    [ObservableProperty]
    private bool _hasKeyColumns;

    /// <summary>고른 인덱스·제약의 열 표(인덱스: #·열/식·정렬, 제약: #·열·참조 표·참조 열). 줄을 고르기 전·읽는 중에는 null.</summary>
    [ObservableProperty]
    private ObjectDetailSection? _keyColumns;

    /// <summary>줄을 고른 뒤 열을 읽기 전 기다리는 시간(빠른 방향키 이동 때 줄마다 묻지 않게). 시험 생성자는 0.</summary>
    internal TimeSpan KeyReadDelay { get; set; } = TimeSpan.FromMilliseconds(150);

    /// <summary>열 표 위 한 줄(무엇의 열인지·읽는 중·권한 없음·오류).</summary>
    [ObservableProperty]
    private string _keyStatus = string.Empty;

    private ITableKeyDetailProvider? ResolveKeys()
    {
        if (!_keysResolved)
        {
            _keys = _services?.GetService(typeof(ITableKeyDetailProvider)) as ITableKeyDetailProvider;
            _keysResolved = true;
        }

        return _keys;
    }

    private void ResetKeyColumns(ObjectDetailSection? section)
    {
        _keyCts?.Cancel();
        _keyCts = null;
        _keySerial++;
        KeyColumns = null;
        HasKeyColumns = section is { KeyKind: not DetailKeyKind.None } && ResolveKeys() is not null;
        KeyStatus = !HasKeyColumns ? string.Empty
            : section!.KeyKind == DetailKeyKind.Index
                ? (LiteralTranslator.IsEnglish ? "Select an index to see its columns" : "인덱스를 고르면 그 열이 보인다")
                : (LiteralTranslator.IsEnglish ? "Select a constraint to see its columns" : "제약을 고르면 그 열이 보인다");
    }

    /// <summary>
    /// 인덱스·제약 구역에서 현재 줄이 바뀌었다(표의 ▶). 그 키의 열을 읽어 <see cref="KeyColumns"/> 에 둔다.
    /// 고를 때마다 앞의 읽기를 취소하고, 같은 (종류, 이름)은 다시 읽지 않는다. 함수 기반·내림차순 인덱스는 위 표의 「열」 칸도 식으로 바꾼다.
    /// </summary>
    public async Task SelectKeyRowAsync(IReadOnlyList<object?>? row)
    {
        if (SelectedSection is not { KeyKind: not DetailKeyKind.None } section || ResolveKeys() is not { } keys
            || _session is not { } session || Target is not { } target)
        {
            return;
        }

        if (row is not null && !section.Rows.Any(r => ReferenceEquals(r, row)))
        {
            return; // 다른 구역의 줄(구역을 바꾸는 사이에 늦게 온 알림)
        }

        if (row is not { Count: > 0 } || row[0] is not string { Length: > 0 } name)
        {
            ResetKeyColumns(section);
            return;
        }

        _keyCts?.Cancel();
        var serial = ++_keySerial;
        var gen = _generation;
        if (_keyCache.TryGetValue((section.KeyKind, name), out var hit))
        {
            _keyCts = null;
            KeyColumns = hit.Table;
            KeyStatus = hit.Status;
            return;
        }

        using var cts = new CancellationTokenSource();
        _keyCts = cts;
        KeyColumns = null;
        KeyStatus = LiteralTranslator.IsEnglish ? $"Reading columns of {name}…" : $"{name} 의 열을 읽는 중…";
        try
        {
            if (KeyReadDelay > TimeSpan.Zero)
            {
                await Task.Delay(KeyReadDelay, cts.Token); // 방향키로 빠르게 지나가는 줄마다 서버에 묻지 않는다
            }

            ObjectDetailSection table;
            bool denied;
            if (section.KeyKind == DetailKeyKind.Index)
            {
                var result = await keys.GetIndexColumnsAsync(session, target, name, cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                denied = result.Denied;
                table = new ObjectDetailSection(new DetailSection(
                    "인덱스 열",
                    ["#", "열/식", "정렬"],
                    [.. result.Items.Select(c => (IReadOnlyList<object?>)[c.Position, c.Expression ?? c.Column, c.Descending ? "DESC" : "ASC"])]));
                if (serial == _keySerial && gen == _generation && result.Items.Count > 0)
                {
                    // 위 표의 「열」 칸은 숨은 열 이름(SYS_NC…$)이 보이므로 같은 결과로 식·DESC 를 채운다.
                    section.ReplaceCell(name, "열", string.Join(", ", result.Items.Select(c => (c.Expression ?? c.Column) + (c.Descending ? " DESC" : string.Empty))));
                }
            }
            else
            {
                var result = await keys.GetConstraintColumnsAsync(session, target, name, cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                denied = result.Denied;
                table = new ObjectDetailSection(new DetailSection(
                    "제약 열",
                    ["#", "열", "참조 테이블", "참조 열"],
                    [.. result.Items.Select(c => (IReadOnlyList<object?>)
                    [
                        c.Position, c.Column,
                        c.ReferencedTable is { } t ? (c.ReferencedOwner is { } o ? $"{o}.{t}" : t) : null,
                        c.ReferencedColumn,
                    ])]));
            }

            if (serial != _keySerial || gen != _generation)
            {
                return; // 그새 다른 줄·다른 객체를 골랐다
            }

            var status = denied
                ? (LiteralTranslator.IsEnglish ? $"No privilege to read the columns of {name}" : $"권한이 없어 {name} 의 열을 읽지 못했다")
                : (LiteralTranslator.IsEnglish ? $"{name} · {table.Rows.Count} columns" : $"{name} · 열 {table.Rows.Count}개");
            if (!denied)
            {
                _keyCache[(section.KeyKind, name)] = (table, status); // 권한 없음은 권한을 받은 뒤 다시 고르면 다시 읽는다
            }

            KeyColumns = table;
            KeyStatus = status;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (serial == _keySerial && gen == _generation)
            {
                KeyStatus = (LiteralTranslator.IsEnglish ? "Could not read the columns: " : "열을 읽지 못했다: ") + ex.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_keyCts, cts))
            {
                _keyCts = null;
            }
        }
    }
}
