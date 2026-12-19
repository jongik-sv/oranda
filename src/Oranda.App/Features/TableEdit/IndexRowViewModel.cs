using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.Core.Metadata;
using Oranda.Core.Schema.TableEdit;

namespace Oranda.App.Features.TableEdit;

/// <summary>인덱스 페이지 한 줄(설계 7.4): 이름·유일·종류·열(ASC/DESC)·테이블스페이스.</summary>
public sealed class IndexRowViewModel : TableEditRowViewModel
{
    private IndexDraft _index = new(string.Empty, string.Empty);
    private IndexChange _changes;
    private string? _columnsInput;

    internal IndexRowViewModel(TableEditSession session, string key)
        : base(session, key)
    {
    }

    public IndexDraft Index => _index;

    public string Name
    {
        get => TableEditCellText.Show(_index.Name);
        set
        {
            if (!CanEditCells || SameAsShown(value, Name))
            {
                return;
            }

            var name = TableEditCellText.Parse(value);
            if (name != _index.Name)
            {
                Session.UpdateIndex(Key, i => i with { Name = name, IsAutoName = false });
            }
        }
    }

    public bool IsUnique
    {
        get => _index.IsUnique;
        set
        {
            if (CanEditCells && value != _index.IsUnique)
            {
                Session.UpdateIndex(Key, i => i with { IsUnique = value });
            }
        }
    }

    public string KindText => _index.Kind switch
    {
        IndexKind.Normal => "NORMAL",
        IndexKind.FunctionBased => "FUNCTION-BASED",
        IndexKind.Bitmap => "BITMAP",
        _ => TableEditText.T("기타", "OTHER"),
    };

    /// <summary>종류 칸 번호: 0 NORMAL · 1 FUNCTION-BASED · 2 BITMAP(설계 18.6). 그 밖의 종류는 3(지우기만).</summary>
    public int KindIndex
    {
        get => _index.Kind switch { IndexKind.Normal => 0, IndexKind.FunctionBased => 1, IndexKind.Bitmap => 2, _ => 3 };
        set
        {
            if (!CanEditCells || value == KindIndex || value is < 0 or > 2)
            {
                return;
            }

            var kind = value switch { 1 => IndexKind.FunctionBased, 2 => IndexKind.Bitmap, _ => IndexKind.Normal };
            if (ReasonFor(kind) is { } reason)
            {
                Error = reason;
                OnPropertyChanged(string.Empty);
                return;
            }

            if (kind != IndexKind.FunctionBased && _index.Columns.Any(c => c.Expression is not null))
            {
                // 식을 말없이 버리지 않는다: 식 자리를 먼저 열로 바꾸게 한다.
                Error = TableEditText.T("식이 있는 인덱스는 먼저 열 칸에서 식을 빼야 일반·비트맵으로 바꿀 수 있습니다", "Remove the expressions from the columns cell before switching to NORMAL or BITMAP");
                OnPropertyChanged(string.Empty);
                return;
            }

            Error = null;
            Session.UpdateIndex(Key, i => i with { Kind = kind });
        }
    }

    /// <summary>방언이 그 종류를 못 만드는 이유(설계 18.8). 되면 null.</summary>
    private string? ReasonFor(IndexKind kind) => kind switch
    {
        IndexKind.FunctionBased => Session.Reason(TableEditFeature.FunctionBasedIndex),
        IndexKind.Bitmap => Session.Reason(TableEditFeature.BitmapIndex),
        _ => null,
    };

    /// <summary>종류 칸 툴팁: 이 서버가 못 만드는 종류와 그 이유.</summary>
    public string? KindTip => string.Join(Environment.NewLine, new[]
    {
        ReasonFor(IndexKind.FunctionBased) is { } f ? "FUNCTION-BASED: " + f : null,
        ReasonFor(IndexKind.Bitmap) is { } b ? "BITMAP: " + b : null,
    }.Where(x => x is not null)) is { Length: > 0 } tip ? tip : null;

    public string ColumnsText
    {
        get => _columnsInput ?? TableEditCellText.IndexColumnsText(Session.Draft, _index.Columns);
        set
        {
            if (!CanEditCells || SameAsShown(value, ColumnsText))
            {
                return;
            }

            var (columns, unknown) = TableEditCellText.IndexColumns(Session.Draft, value, allowExpressions: _index.Kind == IndexKind.FunctionBased);
            if (columns is null)
            {
                _columnsInput = value;
                Error = TableEditText.T($"이 테이블에 없는 열: {unknown}", $"No such column in this table: {unknown}");
                OnPropertyChanged();
                return;
            }

            _columnsInput = null;
            Error = null;
            if (!columns.SequenceEqual(_index.Columns))
            {
                Session.UpdateIndex(Key, i => i with { Columns = columns });
            }
        }
    }

    public string Tablespace
    {
        get => _index.Tablespace ?? string.Empty;
        set
        {
            if (!CanEditCells || SameAsShown(value, Tablespace))
            {
                return;
            }

            var v = string.IsNullOrWhiteSpace(value) ? null : TableEditCellText.Parse(value);
            if (!string.Equals(v, _index.Tablespace, StringComparison.Ordinal))
            {
                Session.UpdateIndex(Key, i => i with { Tablespace = v });
            }
        }
    }

    /// <summary>PK·UK 가 만든 인덱스 — 제약 페이지에서 고친다(흐림, 설계 7.4).</summary>
    public bool IsConstraintIndex => _index.ConstraintName is not null;

    /// <summary>NORMAL·함수 기반·비트맵이 아닌 인덱스(도메인·LOB …)는 지우기만(설계 18.6, TE-9 를 뒤집고 남은 것).</summary>
    public bool IsDropOnly => _index.Kind == IndexKind.Other;

    public override bool CanEditCells => base.CanEditCells && !IsConstraintIndex && !IsDropOnly;

    /// <summary>줄을 흐리게 보이는 이유(없으면 빈 글).</summary>
    public string LockedReason => IsConstraintIndex
        ? TableEditText.T($"제약 {_index.ConstraintName} 이 만든 인덱스입니다. 제약 페이지에서 고칩니다", $"Created by constraint {_index.ConstraintName}. Change it on the Constraints page")
        : IsDropOnly ? TableEditText.T("이 종류의 인덱스는 지우기만 됩니다", "Indexes of this kind can only be dropped") : string.Empty;

    public bool IsNameChanged => _changes.HasFlag(IndexChange.Name);

    public bool IsDefinitionChanged => _changes.HasFlag(IndexChange.Definition);

    internal override void ClearInput()
    {
        _columnsInput = null;
        base.ClearInput();
    }

    internal void Sync(IndexDraft index, IndexDiff? diff)
    {
        _index = index;
        _changes = diff?.State == DraftRowState.Modified ? diff.Changes : IndexChange.None;
        SetState(diff?.State ?? DraftRowState.Unchanged);
        RaiseAll();
    }
}
