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

// SqlEditorViewModel 의 일부: 커서 위치 문장·참조한 바인드 이름, 범위 깜박임, 짝 괄호로 가기.
public sealed partial class SqlEditorViewModel
{
    // ---- 문장·짝 ------------------------------------------------------------------------

    public SqlStatement? GetStatementAtCaret() => StatementSplitter.GetStatementAt(Text, CaretOffset, SplitOptions.Default);

    /// <summary>
    /// 글 전체가 참조하는 바인드 이름(처음 나온 순서, 대소문자만 다른 이름은 하나). 작업 공간·.sql 저장과 자동 저장 표지가 쓴다.
    /// 판(<see cref="Version"/>)이 그대로면 다시 나누지 않는다(자동 저장이 틱마다 부른다).
    /// </summary>
    public IReadOnlyList<string> ReferencedBindNames
    {
        get
        {
            if (_bindNamesVersion != Version)
            {
                _bindNames = [.. StatementSplitter.Split(Text, SplitOptions.Default)
                    .SelectMany(s => s.BindNames)
                    .Distinct(StringComparer.OrdinalIgnoreCase)];
                _bindNamesVersion = Version;
            }

            return _bindNames;
        }
    }

    /// <summary>실행한 범위를 잠깐 칠해 달라는 요청. View 가 옅은 배경을 칠했다가 서서히 지운다(View 가 없으면 아무 일도 없다).</summary>
    public event EventHandler<TextRange>? FlashRequested;

    /// <summary>떨어진 여러 범위를 함께 잠깐 칠해 달라는 요청(열 블록 실행). 범위가 하나면 <see cref="FlashRequested"/> 를 쓴다.</summary>
    public event EventHandler<IReadOnlyList<TextRange>>? FlashRangesRequested;

    /// <summary>
    /// 실행 범위 잠깐 강조(DataGrip·SQL Developer 의 실행 문장 표시). 실행 컨트롤러가 실행 직전에 부른다.
    /// 범위는 문서 안으로 자르고, 빈 범위는 무시한다.
    /// </summary>
    public void FlashRange(int start, int length)
    {
        start = Math.Clamp(start, 0, Document.TextLength);
        length = Math.Clamp(length, 0, Document.TextLength - start);
        if (length > 0)
        {
            FlashRequested?.Invoke(this, new TextRange(start, length));
        }
    }

    /// <summary>떨어진 여러 범위를 함께 잠깐 칠한다. 문서 안으로 자르고 빈 범위는 뺀다.</summary>
    public void FlashRanges(IReadOnlyList<TextRange> ranges)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        var clipped = new List<TextRange>(ranges.Count);
        foreach (var r in ranges)
        {
            int start = Math.Clamp(r.Start, 0, Document.TextLength);
            int length = Math.Clamp(r.Length, 0, Document.TextLength - start);
            if (length > 0)
            {
                clipped.Add(new TextRange(start, length));
            }
        }

        if (clipped.Count > 0)
        {
            FlashRangesRequested?.Invoke(this, clipped);
        }
    }

    /// <summary>커서 옆 괄호·BEGIN/END 의 짝으로 커서를 옮긴다(<c>oranda.edit.goToMatchingBracket</c>).</summary>
    public bool GoToMatchingBracket()
    {
        var match = SqlStructure.FindMatch(SqlStructure.FindPairs(Text), CaretOffset);
        if (match is not { } m)
        {
            return false;
        }

        // 닫는 쪽에서 열림으로, 열림에서 닫는 쪽 끝으로 간다.
        int target = m.Other.Start < m.Here.Start ? m.Other.Start : m.Other.End;
        Select(target, 0);
        return true;
    }
}
