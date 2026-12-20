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

// SqlEditorViewModel 의 일부: 찾기·바꾸기 패널 상태와 찾기·바꾸기 동작.
public sealed partial class SqlEditorViewModel
{
    // ---- 찾기·바꾸기 ---------------------------------------------------------------------

    [ObservableProperty]
    public partial string FindText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ReplaceText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool UseRegex { get; set; }

    [ObservableProperty]
    public partial bool MatchCase { get; set; }

    [ObservableProperty]
    public partial bool WholeWord { get; set; }

    [ObservableProperty]
    public partial bool IsFindPanelOpen { get; set; }

    [ObservableProperty]
    public partial bool IsReplaceMode { get; set; }

    [ObservableProperty]
    public partial string FindStatus { get; set; } = string.Empty;

    public bool HasFindText => FindText.Length > 0;

    partial void OnFindTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasFindText));
        UpdateFindStatus();
    }

    partial void OnUseRegexChanged(bool value) => UpdateFindStatus();

    partial void OnMatchCaseChanged(bool value) => UpdateFindStatus();

    partial void OnWholeWordChanged(bool value) => UpdateFindStatus();

    public void OpenFind(bool replace)
    {
        IsFindPanelOpen = true;
        IsReplaceMode = replace && !IsReadOnly;
        if (SelectionLength > 0 && SelectionLength < 200)
        {
            var sel = Document.GetText(SelectionStart, SelectionLength);
            if (!sel.Contains('\n', StringComparison.Ordinal))
            {
                FindText = sel;
            }
        }

        Surface?.ShowFind(IsReplaceMode);
    }

    public void CloseFind()
    {
        IsFindPanelOpen = false;
        Surface?.FocusEditor();
    }

    private TextFinder CreateFinder() => new(new FindOptions
    {
        Pattern = FindText,
        UseRegex = UseRegex,
        MatchCase = MatchCase,
        WholeWord = WholeWord,
    });

    private void UpdateFindStatus()
    {
        if (FindText.Length == 0)
        {
            FindStatus = string.Empty;
            return;
        }

        var f = CreateFinder();
        FindStatus = f.Error is not null ? "정규식 오류" : $"{f.Count(Text)}건";
    }

    /// <summary>선택 끝(또는 커서) 뒤의 다음 일치를 고르고 true.</summary>
    public bool FindNext()
    {
        var f = CreateFinder();
        var m = f.FindNext(Text, SelectionStart + SelectionLength);
        if (m is not { } hit)
        {
            FindStatus = f.Error is not null ? "정규식 오류" : "없음";
            return false;
        }

        Select(hit.Start, hit.Length);
        Surface?.ScrollToLine(PositionOf(hit.Start).Line);
        UpdateFindStatus();
        return true;
    }

    public bool FindPrevious()
    {
        var f = CreateFinder();
        var m = f.FindPrevious(Text, SelectionStart);
        if (m is not { } hit)
        {
            FindStatus = f.Error is not null ? "정규식 오류" : "없음";
            return false;
        }

        Select(hit.Start, hit.Length);
        Surface?.ScrollToLine(PositionOf(hit.Start).Line);
        return true;
    }

    /// <summary>선택이 일치면 바꾸고 다음으로, 아니면 다음 일치만 고른다.</summary>
    public bool ReplaceCurrent()
    {
        if (IsReadOnly)
        {
            return false;
        }

        if (HasMultiPieceSelection)
        {
            return FindNext(); // 블록을 감싸는 범위를 바꾸면 블록 밖 글이 바뀐다
        }

        var f = CreateFinder();
        var rep = SelectionLength > 0 ? f.ReplacementFor(Text, SelectionStart, SelectionLength, ReplaceText) : null;
        if (rep is not null)
        {
            Document.Replace(SelectionStart, SelectionLength, rep);
            Select(SelectionStart + rep.Length, 0);
        }

        return FindNext();
    }

    /// <summary>모두 바꾼다(실행 취소 1단계). 바꾼 횟수를 돌려준다.</summary>
    public int ReplaceAll()
    {
        if (IsReadOnly)
        {
            return 0;
        }

        var f = CreateFinder();
        var (text, count) = f.ReplaceAll(Text, ReplaceText);
        if (count > 0)
        {
            Document.Replace(0, Document.TextLength, text);
        }

        FindStatus = $"{count}건 바꿈";
        return count;
    }
}
