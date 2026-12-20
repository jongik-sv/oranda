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

/// <summary>접기 동작(commands.md <c>oranda.edit.fold</c> 등).</summary>
public enum FoldAction
{
    Fold,
    Unfold,
    FoldAll,
    UnfoldAll,
}

/// <summary>
/// 편집기 View 가 구현해 ViewModel 에 꽂는 면. View 가 없는 시험에서는 비어 있어도 ViewModel 이 동작한다.
/// 글자 바꾸기·찾기·북마크 같은 논리는 ViewModel 이 하고, 클립보드·접기·화면 이동처럼 컨트롤이 필요한 것만 여기로 온다.
/// </summary>
public interface IEditorSurface
{
    int CursorCount { get; }

    /// <summary>추가 커서 중 선택을 가진 것이 있는가(주 커서 선택은 <see cref="SqlEditorViewModel.SelectionLength"/> 가 따로 나타낸다).</summary>
    bool HasExtraSelection { get; }

    /// <summary>
    /// 선택된 글의 조각들(문서 순서, 빈 조각 제외). 열 블록 선택은 줄마다 한 조각, 선택을 가진 추가 커서는 커서마다 한 조각.
    /// 조각이 없으면 빈 목록(선택 없음). 일반 선택 하나는 한 조각이다.
    /// </summary>
    IReadOnlyList<TextRange> SelectionSegments { get; }

    /// <summary>맨 위에 보이는 줄(1부터).</summary>
    int FirstVisibleLine { get; }

    void Cut();

    void Copy();

    void Paste();

    void SelectAll();

    void SelectRange(int start, int length);

    void ScrollToLine(int line);

    void Fold(FoldAction action);

    /// <summary>위(-1)·아래(+1) 줄에 커서를 더한다.</summary>
    void AddCursor(int direction);

    void ShowFind(bool replace);

    void FocusEditor();
}
