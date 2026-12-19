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

// SqlEditorViewModel 의 일부: 북마크 켜고 끄기와 다음·이전 북마크로 가기.
public sealed partial class SqlEditorViewModel
{
    // ---- 북마크 -------------------------------------------------------------------------

    public bool HasBookmark => _bookmarks.Exists(a => !a.IsDeleted);

    /// <summary>북마크가 걸린 줄 번호(오름차순, 1부터).</summary>
    public IReadOnlyList<int> BookmarkLines
        => [.. _bookmarks.Where(a => !a.IsDeleted).Select(a => a.Line).Distinct().Order()];

    public bool ToggleBookmark()
    {
        int line = CaretPosition.Line;
        var existing = _bookmarks.Where(a => !a.IsDeleted && a.Line == line).ToList();
        if (existing.Count > 0)
        {
            _bookmarks.RemoveAll(a => existing.Contains(a));
            OnPropertyChanged(nameof(HasBookmark));
            BookmarksChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }

        var anchor = Document.CreateAnchor(Document.GetLineByNumber(line).Offset);
        anchor.MovementType = AnchorMovementType.BeforeInsertion;
        _bookmarks.Add(anchor);
        OnPropertyChanged(nameof(HasBookmark));
        BookmarksChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public event EventHandler? BookmarksChanged;

    /// <summary>다음(+1)·이전(-1) 북마크 줄로 간다. 끝에서 반대쪽 끝으로 돈다.</summary>
    public bool GoToBookmark(int direction)
    {
        var lines = BookmarkLines;
        if (lines.Count == 0)
        {
            return false;
        }

        int cur = CaretPosition.Line;
        int target = direction >= 0
            ? lines.FirstOrDefault(l => l > cur, lines[0])
            : lines.LastOrDefault(l => l < cur, lines[^1]);
        return GoToLine(target);
    }
}
