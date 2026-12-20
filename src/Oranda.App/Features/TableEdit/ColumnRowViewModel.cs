using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.Core.Metadata;
using Oranda.Core.Schema.TableEdit;

namespace Oranda.App.Features.TableEdit;

/// <summary>열 페이지 한 줄(설계 7.2): 이름·형식·길이·소수·NULL·기본값·가상 식·주석.</summary>
public sealed class ColumnRowViewModel : TableEditRowViewModel
{
    private static readonly HashSet<string> Numeric = new(StringComparer.Ordinal) { "NUMBER", "FLOAT", "DECIMAL", "INTEGER", "NUMERIC" };

    /// <summary>크기 칸 계열: number(정밀도·소수) · float(2진 정밀도) · other(길이·길이 기준).</summary>
    private static string Family(string? type) => type switch
    {
        "FLOAT" => "float",
        { } t when Numeric.Contains(t) => "number",
        _ => "other",
    };

    private ColumnDraft _column = new(string.Empty, string.Empty);
    private ColumnChange _changes;

    internal ColumnRowViewModel(TableEditSession session, string key)
        : base(session, key)
    {
    }

    public ColumnDraft Column => _column;

    /// <summary>칸을 고칠 수 있다: 일반 테이블, 또는 GTT·IOT 의 새 열(설계 18.10). 지울 줄은 아님.</summary>
    public override bool CanEditCells => !IsDropped && (!Session.IsRestricted || (Session.AllowsColumnAddDrop && Session.IsNewRow(Key)));

    // ---- 신원·숨김·도메인(설계 18.5) ----------------------------------------------------

    /// <summary>신원 칸 번호: 0 없음 · 1 ALWAYS · 2 BY DEFAULT · 3 BY DEFAULT ON NULL. 속성을 못 읽은 신원 열은 4(「알 수 없음」, 흐림).</summary>
    public int IdentityIndex
    {
        get => _column.IsIdentityUnknown ? 4 : _column.Identity?.Generation switch
        {
            IdentityGeneration.Always => 1,
            IdentityGeneration.ByDefault => 2,
            IdentityGeneration.ByDefaultOnNull => 3,
            _ => 0,
        };
        set
        {
            if (!CanEditIdentity || value == IdentityIndex || value is < 0 or > 3)
            {
                return;
            }

            Session.UpdateColumn(Key, c => value == 0
                ? c with { Identity = null, IsIdentityUnknown = false }
                : c with
                {
                    Identity = (c.Identity ?? new IdentityInfo(IdentityGeneration.ByDefault)) with
                    {
                        Generation = value switch { 1 => IdentityGeneration.Always, 2 => IdentityGeneration.ByDefault, _ => IdentityGeneration.ByDefaultOnNull },
                    },
                });
        }
    }

    /// <summary>신원 열인데 속성을 못 읽었다 — 「신원 없애기」만 된다(te-core 권고).</summary>
    public bool IsIdentityUnknown => _column.IsIdentityUnknown;

    public string IdentityStartText
    {
        get => _column.Identity?.StartWith?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        set => SetIdentityNumber(value, IdentityStartText, (i, n) => i with { StartWith = n });
    }

    public string IdentityIncrementText
    {
        get => _column.Identity?.IncrementBy?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        set => SetIdentityNumber(value, IdentityIncrementText, (i, n) => i with { IncrementBy = n });
    }

    /// <summary>「신원 없애기」(속성을 모르는 신원 열 포함).</summary>
    public void DropIdentity()
    {
        if (CanEditCells && IdentityReason is null && _column.IsIdentityColumn)
        {
            Session.UpdateColumn(Key, c => c with { Identity = null, IsIdentityUnknown = false });
        }
    }

    public bool IsInvisible
    {
        get => _column.IsInvisible;
        set
        {
            if (CanEditInvisible && value != _column.IsInvisible)
            {
                Session.UpdateColumn(Key, c => c with { IsInvisible = value });
            }
        }
    }

    public string Domain
    {
        get => _column.Domain ?? string.Empty;
        set
        {
            if (!CanEditDomain || SameAsShown(value, Domain))
            {
                return;
            }

            var v = string.IsNullOrWhiteSpace(value) ? null : TableEditCellText.Parse(value);
            if (!string.Equals(v, _column.Domain, StringComparison.Ordinal))
            {
                Session.UpdateColumn(Key, c => c with { Domain = v });
            }
        }
    }

    /// <summary>방언이 신원 열을 못 하는 이유(설계 18.8). 되면 null.</summary>
    public string? IdentityReason => Session.Reason(TableEditFeature.IdentityColumn);

    public string? InvisibleReason => Session.Reason(TableEditFeature.InvisibleColumn);

    public string? DomainReason => Session.Reason(TableEditFeature.DomainColumn);

    /// <summary>신원 칸: 방언이 되고, 속성을 아는 열(모르면 「신원 없애기」만), 가상 열이 아님.</summary>
    public bool CanEditIdentity => CanEditCells && IdentityReason is null && !_column.IsIdentityUnknown && !IsVirtual;

    public bool CanEditIdentityOptions => CanEditIdentity && _column.Identity is not null;

    /// <summary>「신원 없애기」 단추(속성을 모르는 신원 열).</summary>
    public bool CanDropUnknownIdentity => CanEditCells && IdentityReason is null && _column.IsIdentityUnknown;

    public bool CanEditInvisible => CanEditCells && InvisibleReason is null;

    public bool CanEditDomain => CanEditCells && DomainReason is null && !IsVirtual;

    /// <summary>신원 칸 툴팁(못 쓰는 이유 또는 「알 수 없음」 안내).</summary>
    public string? IdentityTip => IdentityReason
        ?? (_column.IsIdentityUnknown ? TableEditText.T("서버에서 신원 속성을 읽지 못했습니다. 「신원 없애기」만 됩니다", "The identity attributes could not be read. Only “Drop identity” is possible") : null);

    public bool IsIdentityChanged => _changes.HasFlag(ColumnChange.Identity);

    public bool IsInvisibleChanged => _changes.HasFlag(ColumnChange.Invisible);

    public bool IsDomainChanged => _changes.HasFlag(ColumnChange.Domain);

    private void SetIdentityNumber(string? value, string shown, Func<IdentityInfo, long?, IdentityInfo> apply)
    {
        if (!CanEditIdentityOptions || SameAsShown(value, shown))
        {
            return;
        }

        long? n = null;
        if (!string.IsNullOrWhiteSpace(value))
        {
            if (!long.TryParse(value.Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            {
                Error = TableEditText.T("신원 시작·증가는 정수입니다", "Identity start and increment must be whole numbers");
                OnPropertyChanged(string.Empty);
                return;
            }

            n = parsed;
        }

        Error = null;
        Session.UpdateColumn(Key, c => c.Identity is { } i ? c with { Identity = apply(i, n) } : c);
    }

    /// <summary>원래 위치(「#」 칸, 편집 중에도 원래 순서). 새 열은 빈 글.</summary>
    public string PositionText => _column.OriginalPosition?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;

    public string Name
    {
        get => TableEditCellText.Show(_column.Name);
        set
        {
            if (!CanEditName || SameAsShown(value, Name))
            {
                return;
            }

            var name = TableEditCellText.Parse(value);
            if (name != _column.Name)
            {
                Session.UpdateColumn(Key, c => c with { Name = name });
            }
        }
    }

    public string DataType
    {
        get => _column.DataType ?? string.Empty;
        set
        {
            if (!CanEditType || SameAsShown(value, DataType))
            {
                return;
            }

            var (type, size) = TableEditCellText.ParseType(value);
            if (size is null && type == _column.DataType)
            {
                return;
            }

            var original = Session.Original.Column(Key);
            var familyChanged = Family(type) != Family(_column.DataType);
            Session.UpdateColumn(Key, c =>
            {
                var next = c with { DataType = type };
                if (familyChanged)
                {
                    // 계열(숫자·FLOAT·문자/그 밖)이 바뀌면 크기 칸을 모두 비운다 — 숨은 옛 길이·정밀도가 문장에 남지 않게(FLOAT 정밀도는 2진 자리라 따로).
                    next = next with { Length = null, CharSemantics = null, Precision = null, Scale = null };
                }

                if (size is { } sz)
                {
                    // VARCHAR2(20 CHAR)·NUMBER(10,2): 괄호 값은 길이·정밀도 칸으로(모델은 형식 이름에 괄호를 넣지 않는다).
                    return Family(type) is "number" or "float"
                        ? next with { Precision = sz.First, Scale = sz.Second, Length = null, CharSemantics = null }
                        : next with { Length = sz.First, CharSemantics = sz.Semantics ?? next.CharSemantics, Precision = null, Scale = null };
                }

                // 원래 형식으로 돌아오면 원래 크기를 되살린다(CHAR(10) → NUMBER → CHAR 가 거짓 MODIFY 를 만들지 않게).
                return original is not null && type == original.DataType && familyChanged
                    ? next with { Length = original.Length, CharSemantics = original.CharSemantics, Precision = original.Precision, Scale = original.Scale }
                    : next;
            });
        }
    }

    /// <summary>숫자 형식이면 정밀도·소수 칸, 아니면 길이 칸.</summary>
    public bool IsNumeric => _column.DataType is { } t && Numeric.Contains(t);

    /// <summary>길이(문자) 또는 정밀도(숫자) 칸.</summary>
    public string LengthText
    {
        get => (IsNumeric ? _column.Precision : _column.Length)?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        set
        {
            if (!CanEditLength || SameAsShown(value, LengthText))
            {
                Error = null;
                return;
            }

            if (!TableEditCellText.TryParseInt(value, out var n))
            {
                Error = TableEditText.T("길이는 0 이상 정수입니다", "The length must be a whole number");
                OnPropertyChanged();
                return;
            }

            Error = null;
            if (IsNumeric ? n != _column.Precision : n != _column.Length)
            {
                Session.UpdateColumn(Key, c => IsNumeric ? c with { Precision = n } : c with { Length = n });
            }
        }
    }

    public string ScaleText
    {
        get => IsNumeric ? _column.Scale?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty : string.Empty;
        set
        {
            if (!CanEditScale || SameAsShown(value, ScaleText))
            {
                return;
            }

            if (!TableEditCellText.TryParseInt(value, out var n))
            {
                Error = TableEditText.T("소수 자리는 0 이상 정수입니다", "The scale must be a whole number");
                OnPropertyChanged();
                return;
            }

            Error = null;
            if (n != _column.Scale)
            {
                Session.UpdateColumn(Key, c => c with { Scale = n });
            }
        }
    }

    public bool IsNullable
    {
        get => _column.IsNullable;
        set
        {
            if (CanEditNullable && value != _column.IsNullable)
            {
                Session.UpdateColumn(Key, c => c with { IsNullable = value });
            }
        }
    }

    public string DefaultValue
    {
        get => _column.DefaultValue ?? string.Empty;
        set
        {
            if (!CanEditDefault || SameAsShown(value, DefaultValue))
            {
                return;
            }

            var v = string.IsNullOrWhiteSpace(value) ? null : value;
            if (!string.Equals(v, _column.DefaultValue, StringComparison.Ordinal) && !(v is null && string.IsNullOrWhiteSpace(_column.DefaultValue)))
            {
                Session.UpdateColumn(Key, c => c with { DefaultValue = v });
            }
        }
    }

    public string VirtualExpression
    {
        get => _column.VirtualExpression ?? string.Empty;
        set
        {
            if (!CanEditVirtual || SameAsShown(value, VirtualExpression))
            {
                return;
            }

            var v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (!string.Equals(v, _column.VirtualExpression, StringComparison.Ordinal))
            {
                Session.UpdateColumn(Key, c => c with { VirtualExpression = v });
                Session.RaiseVirtualExpressionEdited(Key);
            }
        }
    }

    public string Comment
    {
        get => _column.Comment ?? string.Empty;
        set
        {
            if (!CanEditComment || SameAsShown(value, Comment))
            {
                return;
            }

            var v = string.IsNullOrEmpty(value) ? null : value;
            if (!string.Equals(v ?? string.Empty, _column.Comment ?? string.Empty, StringComparison.Ordinal))
            {
                Session.UpdateColumn(Key, c => c with { Comment = v });
            }
        }
    }

    public bool IsVirtual => _column.IsVirtual;

    /// <summary>신원 열(속성을 알든 모르든). 기본값 칸은 흐린다(신원 열은 기본값을 쓰지 않음).</summary>
    public bool IsIdentity => _column.IsIdentityColumn;

    /// <summary>이름 칸(제한 테이블이 아니고 지울 줄이 아님).</summary>
    public bool CanEditName => CanEditCells;

    /// <summary>형식 칸. 가상 열은 형식을 비워도 된다.</summary>
    public bool CanEditType => CanEditCells;

    /// <summary>길이·NULL 칸(가상 열은 흐림). 신원 열의 기본값·NULL 은 Core 검사가 판정한다(설계 18.5).</summary>
    public bool CanEditLength => CanEditCells && !IsVirtual;

    /// <summary>소수 칸(숫자 형식만).</summary>
    public bool CanEditScale => CanEditLength && IsNumeric;

    /// <summary>기본값 칸: 제한된 테이블에서도 고칠 수 있다(설계 3장), 가상·신원 열은 흐림.</summary>
    public bool CanEditDefault => !IsDropped && !IsVirtual && !IsIdentity;

    /// <summary>NULL 칸(가상 열은 흐림).</summary>
    public bool CanEditNullable => CanEditCells && !IsVirtual;

    /// <summary>가상 식 칸: 새 열 또는 원래 가상 열만(일반 열을 가상 열로 바꾸는 문장은 없다).</summary>
    public bool CanEditVirtual => CanEditCells && (Session.IsNewRow(Key) || Session.Original.Column(Key)?.IsVirtual == true);

    /// <summary>주석 칸: 제한된 테이블에서도 고칠 수 있다.</summary>
    public bool CanEditComment => !IsDropped;

    public bool IsNameChanged => _changes.HasFlag(ColumnChange.Name);

    public bool IsTypeChanged => _changes.HasFlag(ColumnChange.Type);

    public bool IsNullableChanged => _changes.HasFlag(ColumnChange.Nullable);

    public bool IsDefaultChanged => _changes.HasFlag(ColumnChange.Default);

    public bool IsVirtualChanged => _changes.HasFlag(ColumnChange.VirtualExpression);

    public bool IsCommentChanged => _changes.HasFlag(ColumnChange.Comment);

    internal void Sync(ColumnDraft column, ColumnDiff? diff)
    {
        _column = column;
        _changes = diff?.State == DraftRowState.Modified ? diff.Changes : ColumnChange.None;
        SetState(diff?.State ?? DraftRowState.Unchanged);
        RaiseAll();
    }
}
