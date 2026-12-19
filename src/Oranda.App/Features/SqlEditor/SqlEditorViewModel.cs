using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Binds;
using Oranda.App.Shell;
using Oranda.Core.Execution;
using Oranda.Core.Language;
using Oranda.Core.Shell;
using Oranda.Core.Text;
using Oranda.Core.Workspaces;
using Oranda.Language.Lexing;

namespace Oranda.App.Features.SqlEditor;

/// <summary>
/// <c>oranda.panel.sqlEditor</c> — 탭 하나의 SQL 문서. 글자(<see cref="Document"/>)·파일 연결·커서·찾기·북마크를 가진다.
/// 실행 쪽 상태(접속·결과)는 다른 Task 가 붙인다. <see cref="ConnectionProfileId"/> 만 작업 공간 저장을 위해 둔다.
/// </summary>
[OrandaToolPanel("oranda.panel.sqlEditor", ToolPanelKind.Document, DockLocation.Document, AllowMultiple = true)]
public sealed partial class SqlEditorViewModel : ToolPanelViewModelBase, IBindOwner
{
    private readonly List<TextAnchor> _bookmarks = [];
    private int _suppressDirty;
    private long _bindNamesVersion = -1;
    private IReadOnlyList<string> _bindNames = [];

    public SqlEditorViewModel()
        : this(Guid.NewGuid(), string.Empty)
    {
    }

    public SqlEditorViewModel(Guid tabId, string text)
    {
        TabId = tabId;
        _startText = text ?? string.Empty;
        Document = new TextDocument(text ?? string.Empty);
        Document.UndoStack.ClearAll();
        Document.TextChanged += (_, _) =>
        {
            Version++;
            if (_suppressDirty == 0)
            {
                IsDirty = true;
            }

            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            ClearRunningStatement(); // 실행 중 문장 표시는 글이 바뀌면 범위가 어긋난다
            TextChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    public Guid TabId { get; }

    // 탭을 처음 연(또는 마지막으로 LoadText 한) 글. 이름 없는 탭이 손대지 않은 채인지 가를 때 쓴다.
    private string _startText;

    /// <summary>
    /// 사용자가 이 글을 직접 바꿨는가: 고친 적이 있고, 글이 공백만이 아니며, 처음 글과 다를 때. 이름 없는 탭을 닫을 때 저장을 물을지 정한다
    /// (템플릿·만들어 넣은 글을 손대지 않았거나, 쳤다가 처음 글로 되돌렸으면 묻지 않는다).
    /// </summary>
    public bool HasUserEdits => IsDirty && !string.IsNullOrWhiteSpace(Text) && !string.Equals(Text, _startText, StringComparison.Ordinal);

    /// <summary>
    /// 탭을 닫을 때 저장을 물어야 하는가(SQL 탭·PL/SQL 탭이 함께 쓰는 판정). 읽기 전용 탭은 고칠 수 없으니 묻지 않는다.
    /// 파일에 묶인 탭은 고쳤을 때, 이름 없는 탭은 사용자가 글을 쳤을 때(<see cref="HasUserEdits"/>) 묻는다.
    /// 복원 때 파일을 못 읽어 비어 있는 탭도 묻지 않는다: 저장하면 빈 내용이 원본을 덮어쓴다.
    /// <paramref name="serverBound"/> 가 참이면 서버 객체를 열었거나 컴파일한 탭이라 이름 없는 탭으로 보지 않고 고쳤을 때 묻는다.
    /// </summary>
    public bool NeedsSaveConfirm(bool serverBound = false)
    {
        if (IsReadOnly)
        {
            return false;
        }

        if (FilePath is null && !serverBound)
        {
            return HasUserEdits;
        }

        return IsDirty && !(FileUnreadable && string.IsNullOrWhiteSpace(Text));
    }

    /// <summary>이 탭의 바인드 변수 목록(TSK-04-11). 바인드 변수 창은 활성 탭의 것을 보이고, 작업 공간·.sql·.sqd 도 탭마다 이 목록을 넣고 뺀다.</summary>
    public BindVariableStore Binds { get; } = new();

    public TextDocument Document { get; }

    /// <summary>글자가 바뀔 때마다 오르는 번호(자동 저장이 변경 여부를 본다).</summary>
    public long Version { get; private set; }

    /// <summary>편집기 아래 AI 제안 막대(오류 고치기 등, 설계 §2.1 바로 처리). null 이면 자리를 비운다.</summary>
    [ObservableProperty]
    private Oranda.App.Features.Ai.Kit.AiInlineStripViewModel? _aiBar;

    /// <summary>
    /// 편집기 아래 밖의 에이전트 띠(편집 제안·저장 요청·새 탭 알림, 설계 agent-cli-control §6.1). null 이면 자리를 비운다.
    /// 앱 안 AI 의 <see cref="AiBar"/> 와 따로 둔다: 사람이 쓰는 띠와 밖에서 온 제안이 서로를 덮지 않는다.
    /// </summary>
    [ObservableProperty]
    private Oranda.App.Features.Ai.External.Editor.AgentEditorBarViewModel? _agentBar;

    [ObservableProperty]
    public partial string Title { get; set; } = "SQL";

    [ObservableProperty]
    public partial string? FilePath { get; set; }

    [ObservableProperty]
    public partial bool IsDirty { get; set; }

    [ObservableProperty]
    public partial string Encoding { get; set; } = "utf-8";

    [ObservableProperty]
    public partial Guid? ConnectionProfileId { get; set; }

    [ObservableProperty]
    public partial bool IsReadOnly { get; set; }

    [ObservableProperty]
    public partial int CaretOffset { get; set; }

    [ObservableProperty]
    public partial int SelectionStart { get; set; }

    [ObservableProperty]
    public partial int SelectionLength { get; set; }

    [ObservableProperty]
    public partial int ScrollLine { get; set; } = 1;

    /// <summary>
    /// 편집기 View 가 화면에서 떨어질 때의 정확한 세로 위치(저장하지 않는다). 작업 공간을 오가며 View 가 새로 만들어질 때
    /// 줄 단위(<see cref="ScrollLine"/>)보다 정확히 되살린다. 누가 <see cref="ScrollLine"/> 을 새로 정하면 그 줄이 이긴다.
    /// </summary>
    public double? ViewScrollOffset { get; private set; }

    /// <summary>View 가 떨어질 때의 스크롤을 남긴다(<see cref="ScrollLine"/> 은 저장용 줄 번호).</summary>
    internal void RememberScroll(int firstVisibleLine, double verticalOffset)
    {
        ScrollLine = firstVisibleLine;
        ViewScrollOffset = verticalOffset;
    }

    partial void OnScrollLineChanged(int value) => ViewScrollOffset = null;

    /// <summary>결과 영역(TSK-06-03 의 <c>SqlResultPaneViewModel</c> 등)을 편집기 아래에 붙이는 자리.</summary>
    [ObservableProperty]
    public partial object? ResultPane { get; set; }

    public IEditorSurface? Surface { get; set; }

    public event EventHandler? TextChanged;

    public string Text => Document.Text;

    /// <summary>
    /// 선택된 글의 조각들. <see cref="SelectionStart"/>·<see cref="SelectionLength"/> 는 열 블록 선택에서 블록을 감싸는 한 덩어리
    /// (블록 밖 글 포함)를 가리키므로, 선택된 글만 다뤄야 하는 곳(실행·글자 연산)은 이 조각들을 쓴다.
    /// </summary>
    public IReadOnlyList<TextRange> SelectionPieces
    {
        get
        {
            if (Surface?.SelectionSegments is { Count: > 0 } pieces)
            {
                return pieces;
            }

            return SelectionLength > 0 ? [new TextRange(SelectionStart, SelectionLength)] : [];
        }
    }

    /// <summary>
    /// 선택이 일반 선택 하나가 아닌가: 조각이 둘 이상이거나(열 블록·선택을 가진 여러 커서), 조각 하나가 <see cref="SelectionStart"/>·<see cref="SelectionLength"/> 와 다르다
    /// (그 열에 글이 있는 줄이 하나뿐인 블록은 조각이 하나여도 SelectionLength 는 블록을 감싼다). 선택을 한 덩어리로 읽거나 바꾸는 기능이 막는 기준이다.
    /// </summary>
    public bool HasMultiPieceSelection
    {
        get
        {
            var pieces = SelectionPieces;
            return pieces.Count > 1 || (pieces.Count == 1 && (pieces[0].Start != SelectionStart || pieces[0].Length != SelectionLength));
        }
    }

    /// <summary>선택을 한 덩어리로 다루는 기능이 <see cref="HasMultiPieceSelection"/> 일 때 하지 않고 알리는 문구.</summary>
    public const string BlockSelectionNotice = "열 블록·여러 커서 선택에서는 쓸 수 없습니다. 선택을 하나로 줄인 뒤 다시 하세요.";

    public bool HasSelection => SelectionLength > 0 || (Surface?.HasExtraSelection ?? false);

    /// <summary>추가 커서·그 선택이 바뀌었다는 알림(커서 수·복사 가능 여부 갱신). View 의 다중 커서가 부른다.</summary>
    public void NotifyCursorsChanged()
    {
        OnPropertyChanged(nameof(CursorCount));
        OnPropertyChanged(nameof(HasSelection));
    }

    public bool CanUndo => Document.UndoStack.CanUndo;

    public bool CanRedo => Document.UndoStack.CanRedo;

    public int CursorCount => Surface?.CursorCount ?? 1;

    public string DisplayTitle => (IsDirty ? "* " : string.Empty) + Title;

    /// <summary>이 탭에서 시작한 실행의 「실행 중」 표지(TSK-14-13): 탭 머리 스피너·작업 공간 문서 탭 머리가 따른다. 실행 컨트롤러가 켜고 끈다.</summary>
    public RunMarker Run { get; } = new();

    /// <summary>탭 머리에서 이름을 제자리 편집하는 중(두 번 누르기·F2·오른쪽 클릭 「이름 바꾸기」).</summary>
    [ObservableProperty]
    public partial bool IsRenaming { get; set; }

    /// <summary>제자리 편집 중인 이름(확정 전 글자).</summary>
    [ObservableProperty]
    public partial string EditTitle { get; set; } = string.Empty;

    /// <summary>제자리 이름 편집을 시작한다. 편집 글자는 지금 이름에서 출발한다.</summary>
    public void BeginRename()
    {
        EditTitle = Title;
        IsRenaming = true;
    }

    /// <summary>편집한 이름을 확정한다. 빈 이름은 거절하고(편집 상태 유지) false.</summary>
    public bool CommitRename()
    {
        var name = EditTitle?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        Title = name;
        IsRenaming = false;
        return true;
    }

    /// <summary>제자리 이름 편집을 취소하고 원래 이름을 그대로 둔다.</summary>
    public void CancelRename() => IsRenaming = false;

    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(DisplayTitle));

    /// <summary>접속을 정하거나 바꾸면 글이 쓰는 바인드 이름을 목록에 채운다(<see cref="EnsureReferencedBinds"/>).</summary>
    partial void OnConnectionProfileIdChanged(Guid? value) => EnsureReferencedBinds();

    /// <summary>
    /// 글 전체가 쓰는 바인드 이름(<see cref="ReferencedBindNames"/>) 중 「바인드 변수」 목록에 없는 것을 빈 값의 미리 채운 줄로 더한다
    /// (<see cref="BindVariableStore.Suggest"/>). 있는 줄의 값·자료형은 그대로 두고, 글에 없는 줄도 지우지 않는다(지우기는 실행 때 <see cref="BindVariableStore.Prune"/>).
    /// 미리 채운 줄은 실행 때 처음 보는 이름처럼 한 번 멈춘다(값을 넣거나 다시 실행하면 빈 값 = NULL).
    /// 탭 접속을 정할 때와 밖의 에이전트가 글을 넣을 때(새 탭·제안 받아들이기) 부른다. 사람이 칠 때마다 채우지는 않는다.
    /// </summary>
    public void EnsureReferencedBinds() => Binds.Suggest(ReferencedBindNames);

    partial void OnTitleChanged(string value) => OnPropertyChanged(nameof(DisplayTitle));

    partial void OnSelectionLengthChanged(int value) => OnPropertyChanged(nameof(HasSelection));

    partial void OnCaretOffsetChanged(int value)
    {
        OnPropertyChanged(nameof(CaretPosition));
        OnPropertyChanged(nameof(PositionText));
    }

    // ---- 글자 읽기·바꾸기 -----------------------------------------------------------------

    /// <summary>파일에서 읽은 내용 등으로 글자를 통째로 바꾼다. 실행 취소 기록과 변경 표시를 지운다.</summary>
    public void LoadText(string text, bool dirty = false)
    {
        _suppressDirty++;
        try
        {
            Document.Text = text;
        }
        finally
        {
            _suppressDirty--;
        }

        Document.UndoStack.ClearAll();
        IsDirty = dirty;
        _startText = dirty ? string.Empty : text;
        _bookmarks.Clear();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    public void MarkSaved() => IsDirty = false;

    /// <summary>작업 공간에서 복원할 때 파일을 못 읽어 빈 문서 + 변경됨으로 열린 탭이면 true. 닫을 때 빈 내용으로 원본을 덮어쓰지 않는 근거다.</summary>
    public bool FileUnreadable { get; private set; }

    /// <summary>글자 연산 결과를 문서에 적용(실행 취소 1단계)하고 선택을 옮긴다.</summary>
    public bool Apply(TextOpResult? result)
    {
        if (result is null || IsReadOnly)
        {
            return false;
        }

        Document.Replace(result.Start, result.Length, result.NewText);
        Select(result.SelectionStart, result.SelectionLength);
        return true;
    }

    /// <summary>현재 선택에 글자 연산을 적용한다.</summary>
    public bool Apply(Func<string, int, int, TextOpResult?> op)
    {
        ArgumentNullException.ThrowIfNull(op);
        return Apply(op(Text, SelectionStart, SelectionLength));
    }

    /// <summary>
    /// 글자 단위 연산(대소문자 변환 등)을 선택된 글에만 적용한다. 열 블록 선택·선택을 가진 여러 커서는 조각마다 따로 적용하고
    /// (블록 밖 글은 건드리지 않는다), 한 번의 실행 취소 단계로 묶는다. 조각이 하나뿐인 일반 선택은 <see cref="Apply(Func{string, int, int, TextOpResult?})"/> 와 같다.
    /// </summary>
    public bool ApplyToPieces(Func<string, int, int, TextOpResult?> op)
    {
        ArgumentNullException.ThrowIfNull(op);
        var pieces = SelectionPieces;
        bool plain = pieces.Count == 0 || (pieces.Count == 1 && pieces[0].Start == SelectionStart && pieces[0].Length == SelectionLength);
        if (plain)
        {
            return Apply(op);
        }

        if (IsReadOnly)
        {
            return false;
        }

        var text = Text;
        var results = pieces.Select(p => op(text, p.Start, p.Length)).OfType<TextOpResult>().OrderByDescending(r => r.Start).ToList();
        if (results.Count == 0)
        {
            return false;
        }

        Document.BeginUpdate();
        try
        {
            foreach (var r in results)
            {
                Document.Replace(r.Start, r.Length, r.NewText);
            }
        }
        finally
        {
            Document.EndUpdate();
        }

        return true;
    }

    public void Select(int start, int length)
    {
        start = Math.Clamp(start, 0, Document.TextLength);
        length = Math.Clamp(length, 0, Document.TextLength - start);
        SelectionStart = start;
        SelectionLength = length;
        CaretOffset = start + length;
        SelectionIsBlock = false; // View 가 없으면 선택 변경 알림이 오지 않아 이전 블록 표시가 남는다
        Surface?.SelectRange(start, length);
    }

    public void UpdateCaret(int caretOffset, int selectionStart, int selectionLength, bool selectionIsBlock = false)
    {
        CaretOffset = caretOffset;
        SelectionStart = selectionStart;
        SelectionLength = selectionLength;
        SelectionIsBlock = selectionIsBlock && selectionLength > 0;
    }

    /// <summary>
    /// 마지막으로 알려진 선택이 열 블록인가. <see cref="SelectionStart"/>·<see cref="SelectionLength"/> 는 블록을 감싸는 범위라
    /// 그대로 되살리면 블록 밖 글까지 고른 일반 선택이 되므로, View 를 새로 만들 때 이 값이 참이면 선택을 되살리지 않는다.
    /// </summary>
    public bool SelectionIsBlock { get; private set; }

    // ---- 줄·열 ------------------------------------------------------------------------

    public TextPosition PositionOf(int offset)
    {
        var loc = Document.GetLocation(Math.Clamp(offset, 0, Document.TextLength));
        return new TextPosition(loc.Line, loc.Column);
    }

    public int OffsetOf(TextPosition position)
    {
        int line = Math.Clamp(position.Line, 1, Document.LineCount);
        var dl = Document.GetLineByNumber(line);
        return dl.Offset + Math.Clamp(position.Column - 1, 0, dl.Length);
    }

    public TextPosition CaretPosition => PositionOf(CaretOffset);

    public string PositionText
    {
        get
        {
            var p = CaretPosition;
            return Localization.UiText.Format("Editor.status.position", "줄 {0}, 열 {1}", p.Line, p.Column);
        }
    }

    public bool GoToLine(int line)
    {
        if (line < 1 || line > Document.LineCount)
        {
            return false;
        }

        var dl = Document.GetLineByNumber(line);
        Select(dl.Offset, 0);
        Surface?.ScrollToLine(line);
        return true;
    }
}
