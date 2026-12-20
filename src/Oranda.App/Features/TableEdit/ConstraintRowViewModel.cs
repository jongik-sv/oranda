using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.Core.Metadata;
using Oranda.Core.Schema.TableEdit;

namespace Oranda.App.Features.TableEdit;

/// <summary>제약 페이지 한 줄(설계 7.3): 이름·종류·열·참조·조건·사용.</summary>
public sealed class ConstraintRowViewModel : TableEditRowViewModel
{
    private ConstraintDraft _constraint = new(string.Empty, string.Empty, ConstraintKind.Check);
    private ConstraintChange _changes;
    private string? _columnsInput;
    private string? _referenceInput;

    internal ConstraintRowViewModel(TableEditSession session, string key)
        : base(session, key)
    {
    }

    public ConstraintDraft Constraint => _constraint;

    public string Name
    {
        get => TableEditCellText.Show(_constraint.Name);
        set
        {
            if (!CanEditCells || SameAsShown(value, Name))
            {
                return;
            }

            var name = TableEditCellText.Parse(value);
            if (name != _constraint.Name)
            {
                Session.UpdateConstraint(Key, c => c with { Name = name, IsAutoName = false });
            }
        }
    }

    public string KindText => _constraint.Kind switch
    {
        ConstraintKind.PrimaryKey => "PK",
        ConstraintKind.Unique => "UK",
        ConstraintKind.ForeignKey => "FK",
        _ => "CHECK",
    };

    public bool IsForeignKey => _constraint.Kind == ConstraintKind.ForeignKey;

    public bool IsCheck => _constraint.Kind == ConstraintKind.Check;

    /// <summary>열 목록(<c>A, B</c>). 모르는 이름이면 모델을 바꾸지 않고 <see cref="TableEditRowViewModel.Error"/>.</summary>
    public string ColumnsText
    {
        get => _columnsInput ?? TableEditCellText.ColumnsText(Session.Draft, _constraint.ColumnKeys);
        set
        {
            if (!CanEditColumns || SameAsShown(value, ColumnsText))
            {
                return;
            }

            var (keys, unknown) = TableEditCellText.ColumnKeys(Session.Draft, value);
            if (keys is null)
            {
                _columnsInput = value;
                Error = TableEditText.T($"이 테이블에 없는 열: {unknown}", $"No such column in this table: {unknown}");
                OnPropertyChanged();
                return;
            }

            _columnsInput = null;
            Error = null;
            if (!keys.SequenceEqual(_constraint.ColumnKeys))
            {
                Session.UpdateConstraint(Key, c => c with { ColumnKeys = keys });
            }
        }
    }

    /// <summary>FK 참조(<c>SAMPLE.ORDERS (ORDER_ID)</c>).</summary>
    public string ReferenceText
    {
        get => _referenceInput ?? TableEditCellText.ReferenceText(_constraint);
        set
        {
            if (!CanEditReference || SameAsShown(value, ReferenceText))
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                _referenceInput = null;
                Error = null;
                Session.UpdateConstraint(Key, c => c with { ReferencedTable = null, ReferencedColumns = [] });
                return;
            }

            if (TableEditCellText.ParseReference(value, Session.Draft.Owner) is not { } r)
            {
                _referenceInput = value;
                Error = TableEditText.T("참조는 「소유자.테이블 (열, …)」 꼴로 씁니다", "Write the reference as OWNER.TABLE (COLUMN, …)");
                OnPropertyChanged();
                return;
            }

            _referenceInput = null;
            Error = null;
            if (r.Table != _constraint.ReferencedTable || !r.Columns.SequenceEqual(_constraint.ReferencedColumns))
            {
                Session.UpdateConstraint(Key, c => c with { ReferencedTable = r.Table, ReferencedColumns = r.Columns, ReferencedConstraint = null });
            }
        }
    }

    /// <summary>FK 삭제 규칙 칸 번호(0 없음, 1 CASCADE, 2 SET NULL).</summary>
    public int DeleteRuleIndex
    {
        get => (int)_constraint.DeleteRule;
        set
        {
            if (CanEditReference && value is >= 0 and <= 2 && (DeleteRule)value != _constraint.DeleteRule)
            {
                Session.UpdateConstraint(Key, c => c with { DeleteRule = (DeleteRule)value });
            }
        }
    }

    public string Condition
    {
        get => _constraint.Condition ?? string.Empty;
        set
        {
            if (!CanEditCondition || SameAsShown(value, Condition))
            {
                return;
            }

            var v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (!string.Equals(v, _constraint.Condition, StringComparison.Ordinal))
            {
                Session.UpdateConstraint(Key, c => c with { Condition = v });
            }
        }
    }

    public bool IsEnabled
    {
        get => _constraint.IsEnabled;
        set
        {
            if (CanEditCells && value != _constraint.IsEnabled)
            {
                Session.UpdateConstraint(Key, c => c with { IsEnabled = value });
            }
        }
    }

    /// <summary>서버가 지은 이름(SYS_C… 등) — 다른 DB 에서 실패(TE-8, ⚠ 표시).</summary>
    public bool IsServerName => _constraint.Name.Length > 0 && Session.Dialect.IsServerName(_constraint.Name);

    public bool CanEditReference => CanEditCells && IsForeignKey;

    public bool CanEditCondition => CanEditCells && IsCheck;

    public bool CanEditColumns => CanEditCells && !IsCheck;

    public bool IsNameChanged => _changes.HasFlag(ConstraintChange.Name);

    public bool IsDefinitionChanged => _changes.HasFlag(ConstraintChange.Definition);

    public bool IsEnabledChanged => _changes.HasFlag(ConstraintChange.Enabled);

    internal override void ClearInput()
    {
        _columnsInput = null;
        _referenceInput = null;
        base.ClearInput();
    }

    internal void Sync(ConstraintDraft constraint, ConstraintDiff? diff)
    {
        _constraint = constraint;
        _changes = diff?.State == DraftRowState.Modified ? diff.Changes : ConstraintChange.None;
        SetState(diff?.State ?? DraftRowState.Unchanged);
        RaiseAll();
    }
}
