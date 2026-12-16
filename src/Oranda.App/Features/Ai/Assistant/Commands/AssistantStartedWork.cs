using System;
using System.Collections.Generic;
using Oranda.App.Features.ResultGrid;

namespace Oranda.App.Features.Ai.Assistant.Commands;

/// <summary>
/// 처리기가 결과 영역에 부탁만 하고 먼저 끝나는 명령. 처리기가 끝나도 질의는 아직 돌 수 있으므로 결과 영역의 표시를 따로 본다.
/// 실패·취소는 결과 영역의 상태 줄에만 보이고 밖으로 나오지 않는다. UI 스레드에서 부른다.
/// </summary>
internal static class AssistantStartedWork
{
    private static readonly Dictionary<string, Func<SqlResultPaneViewModel, bool>> Working = new(StringComparer.Ordinal)
    {
        ["oranda.grid.countRows"] = p => p.IsCountingRows,
        ["oranda.grid.filterByValue"] = p => p.IsFiltering,
        ["oranda.grid.filterExcludeValue"] = p => p.IsFiltering,
        ["oranda.grid.filterNullRows"] = p => p.IsFiltering,
        ["oranda.grid.followForeignKey"] = p => p.IsOpeningRelatedRows,
        ["oranda.grid.showReferencingRows"] = p => p.IsOpeningRelatedRows,
    };

    /// <summary>
    /// 시킨 일이 아직 도는지 묻는 함수. 실행하기 전에 부른다(새 결과 탭이 열리면 활성 결과가 바뀐다). 그런 명령이 아니면 null.
    /// 함수의 답이 null 이면 알 수 없다(객체 상세의 데이터처럼 SQL 탭의 결과가 아니다).
    /// </summary>
    public static Func<bool?>? Watch(string id)
    {
        if (!Working.TryGetValue(id, out var working))
        {
            return null;
        }

        var pane = AssistantToggleStates.ActiveResult()?.Pane;
        return () => pane is null ? null : working(pane);
    }
}
