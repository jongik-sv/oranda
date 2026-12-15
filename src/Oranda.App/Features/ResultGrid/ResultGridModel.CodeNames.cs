using Oranda.App.Features.Localization;
using Oranda.Core.Grid;

namespace Oranda.App.Features.ResultGrid;

// ResultGridModel 의 일부: 코드 값 풀이(idea §2.4) — 외래키 열 옆에 흐리게 덧붙이는 부모 이름. 그리기만 읽는다.
public sealed partial class ResultGridModel
{
    /// <summary>
    /// 이 결과의 코드 값 풀이 상태. 없으면 null(꺼짐·풀이할 열 없음) — 그리기는 이 값 하나만 보고 건너뛴다.
    /// 셀 글자·복사·내보내기·찾기·거르기·텍스트 모드는 이것을 읽지 않는다(원래 값만).
    /// </summary>
    public CodeAnnotations? CodeNames { get; private set; }

    /// <summary>페이지를 받았다(스크롤 미리 읽기·모두 가져오기·정렬용 읽기 모두). 코드 값 풀이가 받은 행의 키를 모은다.</summary>
    public event EventHandler<ResultPage>? PageArrived;

    /// <summary>코드 값 풀이 상태를 바꾸고 다시 그린다. null 이면 풀이를 지운다.</summary>
    public void SetCodeNames(CodeAnnotations? names)
    {
        CodeNames = names;
        RaiseChanged();
    }

    /// <summary>풀이한 이름이 늘었거나 실패가 생겼으니 다시 그린다.</summary>
    public void NotifyCodeNamesChanged() => RaiseChanged();

    /// <summary>지금 메모리에 있는 페이지(앞에서부터). 코드 값 풀이를 켰을 때 이미 받은 행을 훑는다.</summary>
    public IEnumerable<ResultPage> ResidentPages()
    {
        var pages = _loadedRows == 0 ? 0 : (int)((_loadedRows - 1) / PageSize) + 1;
        for (var p = 0; p < pages; p++)
        {
            if (_cache.TryGetResident(p, out var page))
            {
                yield return page;
            }
        }
    }

    /// <summary>
    /// 칸 옆에 흐리게 보일 부모 이름(<c>영업부</c>). 풀이하지 않는 열·NULL·아직 읽지 못한 키·텍스트 모드면 false.
    /// </summary>
    public bool TryGetCodeName(long viewRow, int ordinal, out string name)
    {
        name = string.Empty;
        if (CodeNames?.For(ordinal) is not { } column || IsTextMode || !TryGetValue(viewRow, ordinal, out var value))
        {
            return false;
        }

        return CodeNameRule.NormalizeKey(value, column.Column.Numeric) is { } key && column.TryGetName(key, out name);
    }

    /// <summary>
    /// 머리글 풍선 도움말: 풀이하는 열이면 출처(<c>코드 값 풀이: DEPT.DNAME</c>), 풀이하지 못했으면 그 이유. 풀이하지 않는 열이면 null.
    /// </summary>
    public string? CodeNameTip(int ordinal)
    {
        if (CodeNames?.For(ordinal) is not { } column)
        {
            return null;
        }

        return column.Failure is { } failure
            ? UiText.Format("CodeLookup.tip.failed", "코드 값 풀이({0})를 하지 못했습니다: {1}", column.Column.SourceLabel, failure)
            : UiText.Format("CodeLookup.tip.source", "코드 값 풀이: {0}", column.Column.SourceLabel);
    }

    /// <summary>머리글에 실패 표시(흐린 <c>?</c>)를 붙일 열인가.</summary>
    public bool HasCodeNameFailure(int ordinal) => CodeNames?.For(ordinal) is { Failure: not null };
}
