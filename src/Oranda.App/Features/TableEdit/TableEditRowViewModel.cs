using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.Core.Metadata;
using Oranda.Core.Schema.TableEdit;

namespace Oranda.App.Features.TableEdit;

/// <summary>편집 표 한 줄의 공통 부분: 줄 키·상태 색(노랑·초록·빨강, 설계 2장)·칸 입력 오류.</summary>
public abstract class TableEditRowViewModel : ObservableObject
{
    private DraftRowState _state;
    private string? _error;

    protected TableEditRowViewModel(TableEditSession session, string key)
    {
        Session = session;
        Key = key;
    }

    public TableEditSession Session { get; }

    public string Key { get; }

    public DraftRowState State
    {
        get => _state;
        protected set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(IsAdded));
                OnPropertyChanged(nameof(IsDropped));
                OnPropertyChanged(nameof(IsModified));
                OnPropertyChanged(nameof(StateMark));
                OnPropertyChanged(nameof(CanEditCells));
            }
        }
    }

    /// <summary>새 줄(초록).</summary>
    public bool IsAdded => State == DraftRowState.Added || (State == DraftRowState.Unchanged && Session.IsNewRow(Key));

    /// <summary>지울 줄(빨강 줄긋기).</summary>
    public bool IsDropped => State == DraftRowState.Dropped;

    public bool IsModified => State == DraftRowState.Modified;

    /// <summary>줄 머리 표시(+ 새 줄, − 지울 줄, ✎ 바뀐 줄).</summary>
    public string StateMark => State switch
    {
        DraftRowState.Added => "+",
        DraftRowState.Dropped => "−",
        DraftRowState.Modified => "✎",
        _ => IsAdded ? "+" : string.Empty,
    };

    /// <summary>칸을 고칠 수 있다(지울 줄이 아니고 제한된 테이블이 아님 — 줄 종류별 조건은 각 칸 속성).</summary>
    public virtual bool CanEditCells => !IsDropped && !Session.IsRestricted;

    /// <summary>마지막 칸 입력이 모델에 들어가지 못한 이유(모르는 열 이름 등). 없으면 null.</summary>
    public string? Error
    {
        get => _error;
        protected set
        {
            if (SetProperty(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => Error is not null;

    protected void SetState(DraftRowState state) => State = state;

    /// <summary>모델에 못 들어간 칸 입력과 그 오류를 지운다(되돌리기·지우기 때).</summary>
    internal virtual void ClearInput() => Error = null;

    /// <summary>
    /// 칸이 보이던 글 그대로 다시 들어왔다(칸을 벗어나기만 함). 그때는 모델을 건드리지 않는다 — 서버 표기 앞뒤 공백을 잘라 거짓 차이를 만들지 않게(설계 8.4).
    /// </summary>
    protected static bool SameAsShown(string? value, string shown) => string.Equals(value ?? string.Empty, shown, StringComparison.Ordinal);

    /// <summary>모든 칸 속성을 다시 알린다(모델이 바뀐 뒤).</summary>
    protected void RaiseAll() => OnPropertyChanged(string.Empty);
}
