using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Oranda.App.Features.ResultGrid;

namespace Oranda.App.Features.Ai.Assistant.Commands;

/// <summary>앱이 명령을 받고도 하지 않았다. <see cref="Exception.Message"/> 는 앱이 말한 까닭(화면 언어)이다.</summary>
internal sealed class AssistantNotDoneException(string reason) : Exception(reason);

/// <summary>앱이 명령을 실행했지만 서버 오류로 실패했다(오류는 화면에 보였다). <see cref="Exception.Message"/> 는 앱이 말한 까닭(화면 언어)이다.</summary>
internal sealed class AssistantFailedException(string reason) : Exception(reason);

/// <summary>
/// 처리기의 끝만 봐서는 끝났는지, 실패했는지, 거절했는지 알 수 없는 결과 그리드 명령 하나를 지켜본다. 결과 영역에 부탁만 하고 먼저 끝나거나
/// (행 수 세기·셀 값 거르기·외래키 따라가기), 실패를 기록에만 남기거나(모두 가져오기·정렬), 하지 않은 까닭을 상태 줄에만 쓴다(거르기·정렬·플래시백).
/// 실행하기 전에 만들고(새 결과 탭이 열리면 활성 결과가 바뀐다) 처리기가 끝난 뒤 <see cref="Finish"/> 를 부른다. UI 스레드에서 쓴다.
/// </summary>
internal sealed class AssistantStartedWork : IDisposable
{
    internal const string FetchAll = "oranda.grid.fetchAll";
    private const string ClearSort = "oranda.grid.clearSort";
    private const string SortAscending = "oranda.grid.sortAscending";
    private const string SortDescending = "oranda.grid.sortDescending";

    private static readonly Dictionary<string, (Func<SqlResultPaneViewModel, bool> Working, Func<SqlResultPaneViewModel, bool> Failed)> Jobs = new(StringComparer.Ordinal)
    {
        ["oranda.grid.countRows"] = (p => p.IsCountingRows, p => p.CountFailed),
        ["oranda.grid.filterByValue"] = (p => p.IsFiltering, p => p.FilterFailed),
        ["oranda.grid.filterExcludeValue"] = (p => p.IsFiltering, p => p.FilterFailed),
        ["oranda.grid.filterNullRows"] = (p => p.IsFiltering, p => p.FilterFailed),
        ["oranda.grid.followForeignKey"] = (p => p.IsOpeningRelatedRows, p => p.RelatedRowsFailed),
        ["oranda.grid.showReferencingRows"] = (p => p.IsOpeningRelatedRows, p => p.RelatedRowsFailed),
    };

    private readonly string _id;
    private readonly SqlResultPaneViewModel _pane;
    private readonly ResultGridModel _grid;
    private readonly Sort? _sort;
    private string _notice = string.Empty;

    private AssistantStartedWork(string id, SqlResultPaneViewModel pane, ResultGridModel grid)
    {
        (_id, _pane, _grid, _sort) = (id, pane, grid, SortOf(id, grid));
        _grid.NoticeRequested += OnNotice;
    }

    /// <param name="id">정식 id.</param>
    /// <param name="pane">명령이 적용되는 결과(<see cref="AssistantVisibleDocument.VisibleResult"/>). 결과에 쓰는 명령이 아니면 null.</param>
    public static AssistantStartedWork? Watch(string id, SqlResultPaneViewModel? pane) =>
        pane?.Model is { } grid ? new AssistantStartedWork(id, pane, grid) : null;

    /// <summary>
    /// 시킨 일이 끝나면 끝난다. 실패했으면 예외로, 앱이 하지 않았으면 그 까닭을 담은 <see cref="AssistantNotDoneException"/> 으로 끝난다(사람이 취소한 조회는 실패가 아니다).
    /// </summary>
    public Task Finish()
    {
        Dispose();
        if (_id == FetchAll)
        {
            return _grid.FetchAllError is { } error ? Task.FromException(error) : Task.CompletedTask;
        }

        if (Jobs.TryGetValue(_id, out var job))
        {
            return FinishAsync(_pane, job.Working, job.Failed);
        }

        // 명령이 되었으면 앱은 알림을 지운다(빈 글). 남아 있으면 하지 않은 까닭이다.
        if (_notice.Length > 0)
        {
            return Task.FromException(new AssistantNotDoneException(AssistantCommandText.L(_notice)));
        }

        // 서버에서 다시 정렬하면 결과의 모델이 바뀐다.
        return _sort is { } sort && _pane.Model is { } now && !sort.IsReached(now)
            ? Task.FromException(new AssistantNotDoneException(AssistantCommandText.L(AssistantCommandText.NotSorted)))
            : Task.CompletedTask;
    }

    public void Dispose() => _grid.NoticeRequested -= OnNotice;

    /// <summary>정렬하거나 푸는 명령. 큰 결과는 사람이 고르면 서버에서 다시 조회한다.</summary>
    internal static bool IsSort(string id) => id is ClearSort or SortAscending or SortDescending;

    /// <summary>정렬 명령이 만들 차례. 정렬 명령이 아니거나 정렬할 열이 없으면 null.</summary>
    internal static Sort? SortOf(string id, ResultGridModel grid) => id switch
    {
        ClearSort => new Sort(-1, false),
        SortAscending => ResultGridCommandHandler.SortTarget(grid) is { } column ? new Sort(column, false) : null,
        SortDescending => ResultGridCommandHandler.SortTarget(grid) is { } column ? new Sort(column, true) : null,
        _ => null,
    };

    /// <param name="Column">정렬한 열(ordinal). 정렬하지 않았으면 -1.</param>
    internal readonly record struct Sort(int Column, bool Descending)
    {
        public bool IsReached(ResultGridModel grid) => grid.SortColumn == Column && (Column < 0 || grid.SortDescending == Descending);
    }

    /// <summary>지켜보는 사이 스크롤로 이어 읽기가 실패한 알림은 이 명령의 까닭이 아니다. DB 오류 글이 들어 있어 AI 에 가면 안 되기도 하다.</summary>
    private void OnNotice(object? sender, string message)
    {
        if (!message.StartsWith(SqlResultPaneView.NextRowsFailed, StringComparison.Ordinal))
        {
            _notice = message;
        }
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
