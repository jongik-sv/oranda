using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;
using Oranda.App.Shell.Appearance;
using Oranda.App.Shell.Menus;
using Oranda.Core.Text;

namespace Oranda.App.Features.SqlEditor;

/// <summary>
/// SQL 편집기 문서 View. AvaloniaEdit 위에 구문 강조·접기·괄호 짝·북마크·다중 커서·찾기 패널을 얹는다.
/// 논리는 <see cref="SqlEditorViewModel"/> 에 있고, 이 클래스는 컨트롤이 있어야 하는 일(클립보드·접기·화면 이동)만 한다.
/// </summary>
public partial class SqlEditorView : UserControl, IEditorSurface
{
    /// <summary>입력이 이만큼 멈추면 접기·짝을 다시 계산한다. 타이머는 이 간격의 1/4 로 돌며 키마다 다시 맞추지 않는다(타이머 재설정이 키당 ≈0.8 ms 였다).</summary>
    private static readonly TimeSpan StructureDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>설정의 들여쓰기 칸 수(앱 리소스 <see cref="ThemeService.EditorTabSizeKey"/>). 바뀌면 편집기 옵션으로 옮긴다.</summary>
    private static readonly StyledProperty<int> TabSizeProperty = AvaloniaProperty.Register<SqlEditorView, int>("TabSize", 4);

    private readonly BracketHighlightRenderer _brackets = new();
    private readonly RangeFlashRenderer _flash;
    private readonly DispatcherTimer _structureTimer;
    private SqlEditorViewModel? _vm;
    private SqlSyntaxColorizer? _colorizer;
    private FoldingManager? _folding;
    private MultiCaretController? _carets;
    private BookmarkRenderer? _bookmarkRenderer;
    private RunningStatementRenderer? _runningRenderer;
    private IReadOnlyList<StructurePair> _pairs = [];
    private long _pairsVersion = -1;
    private long _lastChangeTimestamp;
    /// <summary>되살릴 스크롤(첫 레이아웃 뒤에 옮긴다): 정확한 세로 위치, 없으면 보일 줄. 되살릴 것이 없으면 null.</summary>
    private (double? Offset, int Line)? _pendingScroll;

    public SqlEditorView()
    {
        InitializeComponent();
        UiFont.TrackEditorSize(Editor);
        ShellContextMenus.Attach(Editor, "editor");
        _flash = new RangeFlashRenderer(Editor.TextArea.TextView);
        _structureTimer = new DispatcherTimer { Interval = StructureDelay / 4 };
        _structureTimer.Tick += (_, _) =>
        {
            if (Stopwatch.GetElapsedTime(_lastChangeTimestamp) < StructureDelay)
            {
                return; // 아직 입력 중
            }

            _structureTimer.Stop();
            RefreshStructureNow();
        };

        Editor.Options.IndentationSize = 4;
        Bind(TabSizeProperty, this.GetResourceObservable(ThemeService.EditorTabSizeKey)); // 글꼴·크기는 XAML 의 DynamicResource
        Editor.Options.ConvertTabsToSpaces = true;
        Editor.TextArea.Caret.PositionChanged += (_, _) => OnCaretOrSelectionChanged();
        Editor.TextArea.SelectionChanged += (_, _) => OnCaretOrSelectionChanged();
        Editor.ActualThemeVariantChanged += (_, _) => Editor.TextArea.TextView.Redraw();
        DetachedFromVisualTree += (_, _) => RememberScroll();

        NextButton.Click += (_, _) => _vm?.FindNext();
        PrevButton.Click += (_, _) => _vm?.FindPrevious();
        ReplaceButton.Click += (_, _) => _vm?.ReplaceCurrent();
        ReplaceAllButton.Click += (_, _) => _vm?.ReplaceAll();
        CloseFindButton.Click += (_, _) => _vm?.CloseFind();
        FindBox.KeyDown += OnFindKeyDown;
        ReplaceBox.KeyDown += OnFindKeyDown;
        InstallImeEnter();
        InstallImePreedit();
    }

    /// <summary>안쪽 편집기 컨트롤(시험·계측·확장용).</summary>
    public AvaloniaEdit.TextEditor TextEditorControl => Editor;

    public SqlSyntaxColorizer? Colorizer => _colorizer;

    public FoldingManager? Folding => _folding;

    public BracketHighlightRenderer Brackets => _brackets;

    /// <summary>실행 범위 잠깐 강조(<see cref="SqlEditorViewModel.FlashRange"/>).</summary>
    public RangeFlashRenderer Flash => _flash;

    /// <summary>스크립트 실행 중 지금 문장 표시(<see cref="SqlEditorViewModel.RunningStatement"/>). 붙기 전이면 null.</summary>
    public RunningStatementRenderer? Running => _runningRenderer;

    public int CursorCount => _carets?.Count ?? 1;

    /// <summary>다중 커서 컨트롤러(시험용).</summary>
    internal MultiCaretController? Carets => _carets;

    public IReadOnlyList<TextRange> SelectionSegments => _carets?.SelectedRanges() ?? [];

    public bool HasExtraSelection => _carets?.HasExtraSelection ?? false;

    private void OnCaretsChanged(object? sender, EventArgs e) => _vm?.NotifyCursorsChanged();

    public int FirstVisibleLine
        => Editor.TextArea.TextView.GetDocumentLineByVisualTop(Editor.TextArea.TextView.ScrollOffset.Y)?.LineNumber ?? 1;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TabSizeProperty)
        {
            Editor.Options.IndentationSize = Math.Clamp(change.GetNewValue<int>(), 1, 16);
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Detach();
        if (DataContext is SqlEditorViewModel vm)
        {
            Attach(vm);
        }
    }

    private void Attach(SqlEditorViewModel vm)
    {
        _vm = vm;
        Editor.Document = vm.Document;
        Editor.IsReadOnly = vm.IsReadOnly;
        _colorizer = new SqlSyntaxColorizer(Editor);
        _folding = FoldingManager.Install(Editor.TextArea);
        _carets = new MultiCaretController(Editor);
        _carets.StateChanged += OnCaretsChanged;
        _bookmarkRenderer = new BookmarkRenderer(vm);
        Editor.TextArea.TextView.BackgroundRenderers.Add(_bookmarkRenderer);
        _runningRenderer = new RunningStatementRenderer(vm);
        Editor.TextArea.TextView.BackgroundRenderers.Add(_runningRenderer);
        Editor.TextArea.TextView.BackgroundRenderers.Add(_brackets);
        Editor.TextArea.TextView.BackgroundRenderers.Add(_flash);

        vm.Surface = this;
        vm.TextChanged += OnVmTextChanged;
        vm.BookmarksChanged += OnBookmarksChanged;
        vm.FlashRequested += OnFlashRequested;
        vm.FlashRangesRequested += OnFlashRangesRequested;
        vm.RunningStatementChanged += OnRunningStatementChanged;
        vm.PropertyChanged += OnVmPropertyChanged;

        int caret = Math.Clamp(vm.CaretOffset, 0, vm.Document.TextLength);
        if (vm.SelectionLength > 0 && !vm.SelectionIsBlock) // 블록 선택은 둘레 범위로 되살리면 블록 밖 글까지 고른 선택이 되므로 캐럿만 되살린다
        {
            Editor.Select(vm.SelectionStart, vm.SelectionLength);
        }
        else
        {
            Editor.CaretOffset = caret;
        }

        RefreshStructureNow();
        _pendingScroll = vm.ViewScrollOffset is > 0 || vm.ScrollLine > 1 ? (vm.ViewScrollOffset, vm.ScrollLine) : null;
        if (_pendingScroll is not null)
        {
            // 스크롤 범위는 레이아웃이 끝나야 생긴다. 그 전에 옮기면 0 으로 깎이므로 첫 레이아웃 뒤에 옮긴다.
            Editor.LayoutUpdated += OnLayoutForScrollRestore;
        }
    }

    private void OnLayoutForScrollRestore(object? sender, EventArgs e)
    {
        if (_vm is null || Editor.Bounds.Height <= 0 || Editor.ViewportHeight <= 0)
        {
            return;
        }

        Editor.LayoutUpdated -= OnLayoutForScrollRestore;
        if (_pendingScroll is { } pending)
        {
            _pendingScroll = null;
            if (pending.Offset is { } offset)
            {
                // 떠날 때 보던 화면 그대로(ScrollToLine 은 줄을 가운데로 옮겨 달라진다).
                // TextEditor.ScrollToVerticalOffset 은 AvaloniaEdit 12 에서 오프셋을 바꾸지 않는다(MyBatisScrollSync.ScrollTo 참고).
                MyBatisWorkspace.Editor.MyBatisScrollSync.ScrollTo(Editor, offset);
            }
            else if (pending.Line > 1 && pending.Line <= Editor.Document.LineCount)
            {
                Editor.ScrollToLine(pending.Line); // 저장한 작업 공간·「그 줄 보이기」: 전과 같이 그 줄이 보이게
            }
        }
    }

    /// <summary>
    /// 화면에서 떨어질 때 맨 위에 보이던 줄을 탭에 남긴다. 도킹이 작업 공간을 바꾸면 편집기 View 를 새로 만들기 때문에,
    /// 새 View 가 이 값으로 스크롤을 되살린다(커서·선택은 이미 탭에 있다). 아직 되살리기 전이면 남기지 않는다(맨 위로 덮어쓰지 않게).
    /// </summary>
    private void RememberScroll()
    {
        if (_vm is not null && _pendingScroll is null && ReferenceEquals(_vm.Surface, this))
        {
            _vm.RememberScroll(FirstVisibleLine, Editor.VerticalOffset);
        }
    }

    private void Detach()
    {
        _structureTimer.Stop();
        Editor.LayoutUpdated -= OnLayoutForScrollRestore;
        _pendingScroll = null;
        if (_vm is not null)
        {
            _vm.TextChanged -= OnVmTextChanged;
            _vm.BookmarksChanged -= OnBookmarksChanged;
            _vm.FlashRequested -= OnFlashRequested;
            _vm.FlashRangesRequested -= OnFlashRangesRequested;
            _vm.RunningStatementChanged -= OnRunningStatementChanged;
            _vm.PropertyChanged -= OnVmPropertyChanged;
            if (ReferenceEquals(_vm.Surface, this))
            {
                _vm.Surface = null;
            }
        }

        _colorizer?.Detach();
        if (_carets is not null)
        {
            _carets.StateChanged -= OnCaretsChanged;
            _carets.Detach();
        }

        if (_folding is not null)
        {
            FoldingManager.Uninstall(_folding);
        }

        if (_bookmarkRenderer is not null)
        {
            Editor.TextArea.TextView.BackgroundRenderers.Remove(_bookmarkRenderer);
        }

        if (_runningRenderer is not null)
        {
            Editor.TextArea.TextView.BackgroundRenderers.Remove(_runningRenderer);
        }

        Editor.TextArea.TextView.BackgroundRenderers.Remove(_brackets);
        Editor.TextArea.TextView.BackgroundRenderers.Remove(_flash);
        _brackets.Set(null);
        _flash.Clear();
        _colorizer = null;
        _carets = null;
        _folding = null;
        _bookmarkRenderer = null;
        _runningRenderer = null;
        _vm = null;
        _pairs = [];
        _pairsVersion = -1;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SqlEditorViewModel.IsReadOnly) && _vm is not null)
        {
            Editor.IsReadOnly = _vm.IsReadOnly;
        }
    }

    private void OnBookmarksChanged(object? sender, EventArgs e)
        => Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);

    private void OnFlashRequested(object? sender, TextRange range) => _flash.Flash(range);

    private void OnFlashRangesRequested(object? sender, IReadOnlyList<TextRange> ranges) => _flash.Flash(ranges);

    private void OnRunningStatementChanged(object? sender, EventArgs e)
        => Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);

    private void OnVmTextChanged(object? sender, EventArgs e)
    {
        // 접기·괄호 짝은 입력이 멈춘 뒤 한 번만 다시 계산한다(키 입력 경로에 싣지 않는다).
        // 실행 범위 강조는 글자가 바뀌면 위치가 어긋나므로 바로 지운다.
        _brackets.Set(null);
        _flash.Clear();
        _lastChangeTimestamp = Stopwatch.GetTimestamp();
        if (!_structureTimer.IsEnabled)
        {
            _structureTimer.Start();
        }
    }

    /// <summary>접기 구간과 괄호 짝을 지금 문서로 다시 계산한다(타이머가 부르며, 시험은 직접 부른다).</summary>
    public void RefreshStructureNow()
    {
        if (_vm is null || _folding is null)
        {
            return;
        }

        var text = _vm.Text;
        _pairs = SqlStructure.FindPairs(text);
        _pairsVersion = _vm.Version;
        var folds = SqlStructure.ComputeFolds(text, _pairs)
            .Where(f => f.End <= text.Length && f.End > f.Start)
            .Select(f => new NewFolding(f.Start, f.End) { Name = f.Name });
        _folding.UpdateFoldings(folds, -1);
        UpdateBrackets();
    }

    private void OnCaretOrSelectionChanged()
    {
        if (_vm is null)
        {
            return;
        }

        var area = Editor.TextArea;
        _vm.UpdateCaret(area.Caret.Offset, Editor.SelectionStart, Editor.SelectionLength, area.Selection is RectangleSelection);
        UpdateBrackets();
    }

    private void UpdateBrackets()
    {
        if (_vm is null)
        {
            return;
        }

        var match = _pairsVersion == _vm.Version ? SqlStructure.FindMatch(_pairs, Editor.TextArea.Caret.Offset) : null;
        _brackets.Set(match);
        Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    // ---- 찾기 패널 ------------------------------------------------------------------------

    private void OnFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            if (e.KeyModifiers == KeyModifiers.Shift)
            {
                _vm.FindPrevious();
            }
            else
            {
                _vm.FindNext();
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm.CloseFind();
            e.Handled = true;
        }
    }

    // ---- IEditorSurface -------------------------------------------------------------------

    // 추가 커서·열 블록 선택이 있으면 MultiCaretController 가 클립보드를 맡는다(AvaloniaEdit 복사는 글자만, 붙여넣기는 블록 모양을 모른다).
    public void Cut()
    {
        if (_carets is { OwnsClipboard: true } c)
        {
            c.Cut();
        }
        else
        {
            Editor.Cut();
        }
    }

    public void Copy()
    {
        if (_carets is { OwnsClipboard: true } c)
        {
            c.Copy();
        }
        else
        {
            Editor.Copy();
        }
    }

    public void Paste()
    {
        if (_carets is { } c)
        {
            c.Paste(Editor.Paste);
        }
        else
        {
            Editor.Paste();
        }
    }

    public void SelectAll() => Editor.SelectAll();

    public void SelectRange(int start, int length)
    {
        Editor.Select(start, length);
        Editor.TextArea.Caret.BringCaretToView();
    }

    public void ScrollToLine(int line)
    {
        if (line >= 1 && line <= Editor.Document.LineCount)
        {
            Editor.ScrollToLine(line);
        }
    }

    public void AddCursor(int direction) => _carets?.AddCaretVertical(direction);

    public void ShowFind(bool replace)
    {
        var box = FindBox;
        Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.SelectAll();
        });
    }

    public void FocusEditor() => Editor.TextArea.Focus();

    public void Fold(FoldAction action)
    {
        if (_folding is null)
        {
            return;
        }

        switch (action)
        {
            case FoldAction.FoldAll:
                foreach (var f in _folding.AllFoldings)
                {
                    f.IsFolded = true;
                }

                break;
            case FoldAction.UnfoldAll:
                foreach (var f in _folding.AllFoldings)
                {
                    f.IsFolded = false;
                }

                break;
            case FoldAction.Fold:
                {
                    // 커서를 품은 접히지 않은 구간 중 가장 안쪽.
                    var target = _folding.GetFoldingsContaining(Editor.TextArea.Caret.Offset)
                        .Where(f => !f.IsFolded)
                        .OrderByDescending(f => f.StartOffset)
                        .FirstOrDefault();
                    if (target is not null)
                    {
                        target.IsFolded = true;
                    }

                    break;
                }

            default:
                {
                    var target = _folding.GetFoldingsContaining(Editor.TextArea.Caret.Offset)
                        .Where(f => f.IsFolded)
                        .OrderByDescending(f => f.StartOffset)
                        .FirstOrDefault();
                    if (target is not null)
                    {
                        target.IsFolded = false;
                    }

                    break;
                }
        }
    }
}
