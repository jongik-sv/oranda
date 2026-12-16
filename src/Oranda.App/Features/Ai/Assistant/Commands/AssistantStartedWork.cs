using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Oranda.App.Features.ResultGrid;

namespace Oranda.App.Features.Ai.Assistant.Commands;

/// <summary>
/// 처리기의 끝만 봐서는 끝났는지, 실패했는지 알 수 없는 결과 그리드 명령. 결과 영역에 부탁만 하고 먼저 끝나거나(행 수 세기·셀 값 거르기·외래키 따라가기),
/// 실패를 실행 엔진이 기록에만 남긴다(모두 가져오기). 그래서 결과 영역의 표시를 따로 본다. UI 스레드에서 부른다.
/// </summary>
internal static class AssistantStartedWork
{
    private static readonly Dictionary<string, (Func<SqlResultPaneViewModel, bool> Working, Func<SqlResultPaneViewModel, bool> Failed)> Jobs = new(StringComparer.Ordinal)
    {
        ["oranda.grid.countRows"] = (p => p.IsCountingRows, p => p.CountFailed),
        ["oranda.grid.filterByValue"] = (p => p.IsFiltering, p => p.FilterFailed),
        ["oranda.grid.filterExcludeValue"] = (p => p.IsFiltering, p => p.FilterFailed),
        ["oranda.grid.filterNullRows"] = (p => p.IsFiltering, p => p.FilterFailed),
        ["oranda.grid.followForeignKey"] = (p => p.IsOpeningRelatedRows, p => p.RelatedRowsFailed),
        ["oranda.grid.showReferencingRows"] = (p => p.IsOpeningRelatedRows, p => p.RelatedRowsFailed),
    };

    /// <summary>
    /// 실행하기 전에 부른다(새 결과 탭이 열리면 활성 결과가 바뀐다). 따로 볼 것이 없는 명령이면 null.
    /// 돌려준 함수는 처리기가 끝난 뒤에 부른다: 그 답은 시킨 일이 끝나면 끝나고, 되지 않았으면 예외로 끝난다(사람이 취소한 것은 실패가 아니다).
    /// 함수의 답이 null 이면 알 수 없다.
    /// </summary>
    /// <param name="pane">명령이 적용되는 결과(<see cref="AssistantVisibleDocument.VisibleResult"/>).</param>
    public static Func<Task?>? Watch(string id, SqlResultPaneViewModel? pane)
    {
        if (id == "oranda.grid.fetchAll")
        {
            var model = pane?.Model;
            return () => model?.FetchAllError is { } error ? Task.FromException(error) : Task.CompletedTask;
        }

        if (!Jobs.TryGetValue(id, out var job))
        {
            return null;
        }

        return () => pane is null ? null : FinishAsync(pane, job.Working, job.Failed);
    }

    private static async Task FinishAsync(SqlResultPaneViewModel pane, Func<SqlResultPaneViewModel, bool> working, Func<SqlResultPaneViewModel, bool> failed)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, PropertyChangedEventArgs? e)
        {
            if (!working(pane))
            {
                finished.TrySetResult();
            }
        }

        pane.PropertyChanged += OnChanged;
        try
        {
            OnChanged(pane, null);
            await finished.Task.ConfigureAwait(true);
        }
        finally
        {
            pane.PropertyChanged -= OnChanged;
        }

        if (failed(pane))
        {
            throw new InvalidOperationException("The result pane did not finish the query; its status line shows why.");
        }
    }
}
