using System.Globalization;
using Oranda.Core.Grid;

namespace Oranda.App.Features.ResultGrid;

// ResultGridModel 의 일부: 데이터 가져오기·셀 읽기(ResultGridModel.cs 에서 나눔, 동작 불변).
public sealed partial class ResultGridModel
{
    // ---- 데이터 가져오기 ----

    /// <summary>첫 페이지를 가져온다. 열이 없는 결과(DML 등)면 아무것도 하지 않는다.</summary>
    public Task LoadFirstPageAsync(CancellationToken ct = default) => HasResult ? FetchPageAsync(0, ct) : Task.CompletedTask;

    /// <summary>
    /// 가져온 행 다음 페이지 하나를 가져온다(셀 편집 중 ↓ 로 가져온 마지막 행을 넘어갈 때). 정렬·거르기가 걸린 결과이거나 더 가져올 행이 없으면 아무것도 하지 않는다.
    /// </summary>
    public async Task FetchNextPageAsync(CancellationToken ct = default)
    {
        if (!HasResult || !HasMoreRows || IsSorted || _match is not null)
        {
            return;
        }

        await FetchPageAsync((int)(_loadedRows / PageSize), ct).ConfigureAwait(true);
    }

    /// <summary>보이는 행 범위가 쓸 페이지를 백그라운드로 요청한다(Render 에서 불러도 싸다).</summary>
    public void Prefetch(long firstViewRow, long lastViewRow)
    {
        if (_disposed || RowCount == 0 && _loadedRows > 0)
        {
            return;
        }

        var first = (int)(SourceRow(Math.Max(0, Math.Min(firstViewRow, Math.Max(0, BaseRowCount - 1)))) / PageSize);
        var lastSrc = SourceRow(Math.Max(0, Math.Min(lastViewRow, Math.Max(0, BaseRowCount - 1))));
        var last = (int)(lastSrc / PageSize);
        for (var p = first; p <= last; p++)
        {
            if (!_cache.TryGetResident(p, out _) && (TotalRowCount is null || (long)p * PageSize < TotalRowCount))
            {
                RequestPage(p);
            }
        }

        // 끝에 가까우면 다음 페이지를 미리 받는다(화면 끝 근처에서 다음 페이지 요청, TRD 4.4).
        if (HasMoreRows && !IsSorted && _match is null && lastViewRow >= _loadedRows - PageSize / 2)
        {
            RequestPage((int)(_loadedRows / PageSize));
        }
    }

    /// <summary>커서 끝까지 모두 가져온다(PRD 「모두 가져오기」).</summary>
    public async Task FetchAllAsync(CancellationToken ct = default)
    {
        if (IsFetchingAll)
        {
            return; // 이미 가져오는 중(단추를 두 번 눌러도 한 번만)
        }

        using var own = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _fetchAllCts = own;
        IsFetchingAll = true;
        FetchAllError = null;
        RaiseChanged();
        try
        {
            var p = (int)(_loadedRows / PageSize);
            while (HasMoreRows)
            {
                var page = await FetchPageAsync(p, own.Token).ConfigureAwait(true);
                if (page.IsLast || page.RowCount == 0)
                {
                    break;
                }

                p++;
            }

            await ExtendLocalFilterAsync(own.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && !_disposed)
        {
            // 「취소」 단추(CancelFetchAll)로 멈췄다: 가져온 만큼은 그대로 두고 조용히 끝낸다.
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            FetchAllError = ex; // 상태 줄에 보인다. 호출한 쪽으로도 던진다(다시 누를 수 있어 Error 에는 넣지 않는다)
            throw;
        }
        finally
        {
            _fetchAllCts = null;
            IsFetchingAll = false;
            RaiseChanged();
        }
    }

    /// <summary>모두 가져오는 중이면 멈춘다(이미 가져온 행은 남는다).</summary>
    public void CancelFetchAll() => _fetchAllCts?.Cancel();

    /// <summary>「모두 가져오기」가 도는 중(상태 줄 단추가 「취소」로 바뀐다).</summary>
    public bool IsFetchingAll { get; private set; }

    /// <summary>마지막 「모두 가져오기」의 실패(없으면 null). 다시 시작하면 지운다.</summary>
    public Exception? FetchAllError { get; private set; }

    /// <summary>페이지를 서버에서 받는 중(스크롤 미리 읽기·모두 가져오기·정렬용 읽기). 실행 중 막대의 근거.</summary>
    public bool IsFetching => _fetching > 0 || IsFetchingAll;

    private CancellationTokenSource? _fetchAllCts;
    private int _fetching;

    private async Task<ResultPage> FetchPageAsync(int pageIndex, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        if (_fetching++ == 0)
        {
            RaiseChanged();
        }

        try
        {
            var page = await _cache.GetPageAsync(pageIndex, linked.Token).ConfigureAwait(true);
            OnPage(page);
            return page;
        }
        finally
        {
            if (--_fetching == 0)
            {
                RaiseChanged();
            }
        }
    }

    private void RequestPage(int pageIndex)
    {
        if (_disposed || !_pending.Add(pageIndex))
        {
            return;
        }

        _ = LoadInBackgroundAsync(pageIndex);
    }

    private async Task LoadInBackgroundAsync(int pageIndex)
    {
        try
        {
            await FetchPageAsync(pageIndex, _cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 닫는 중
        }
        catch (Exception ex)
        {
            Error = ex;
            RaiseChanged();
        }
        finally
        {
            _pending.Remove(pageIndex);
        }
    }

    private void OnPage(ResultPage page)
    {
        var end = page.FirstRowIndex + page.RowCount;
        var changed = false;
        if (end > _loadedRows)
        {
            _loadedRows = end;
            changed = true;
        }

        if (page.IsLast || page.RowCount == 0)
        {
            _knownRows = _loadedRows;
            changed = true;
        }

        if (changed)
        {
            FetchAllError = null; // 커서가 다시 나아갔다(스크롤 미리 읽기 포함): 지난 실패 문구는 낡았다
        }

        if (changed || page.RowCount > 0)
        {
            RaiseChanged();
        }

        if (page.RowCount > 0 && !_disposed)
        {
            PageArrived?.Invoke(this, page); // 코드 값 풀이가 받은 행의 키를 모은다(구독자가 없으면 비용 없음)
        }
    }

    // ---- 셀 읽기 ----

    // 화면 행 → 질의 결과 행. 정렬 순열·거르기 결과를 합친 _view 를 거친다(없으면 그대로). 거르기 중에는 범위 밖을 -1 로 돌려 숨긴 행을 읽지 않게 한다.
    private long SourceRow(long viewRow)
    {
        if (_view is not { } v)
        {
            return viewRow;
        }

        return viewRow >= 0 && viewRow < v.Length ? v[viewRow] : _match is null ? viewRow : -1;
    }

    /// <summary>화면 행 → 질의 결과 행(정렬 순서표를 거치기 전의 순번). 편집 모드에서 새로 더한 행이면 -1.</summary>
    public long BaseRowOf(long viewRow) => EditOverlay is { } edit ? edit.BaseRowOf(viewRow) : viewRow;

    /// <summary>원시 값. 페이지가 아직 없으면 <c>false</c>(백그라운드 요청은 <see cref="Prefetch"/> 몫).</summary>
    public bool TryGetValue(long viewRow, int ordinal, out object? value)
    {
        // 편집 모드: 바꾼 값이 원본보다 앞서고, 질의 결과 뒤의 행은 새로 더한 행이다(페이지가 없다).
        if (EditOverlay is { } edit)
        {
            if (edit.TryGetValue(viewRow, ordinal, out value))
            {
                return true;
            }

            viewRow = edit.BaseRowOf(viewRow);
            if (viewRow < 0)
            {
                value = null;
                return true;
            }
        }

        return TryGetBaseValue(viewRow, ordinal, out value);
    }

    /// <summary>
    /// 질의 결과의 원래 값(편집 모드에서 바꾼 값을 거치지 않는다). <paramref name="baseRow"/> 는 질의 결과 행(<see cref="BaseRowOf"/>, 편집 세션의 행 번호와 같다).
    /// 편집 세션이 UPDATE·DELETE 의 WHERE 키, 낙관적 잠금의 원래 값, 「원래 값과 같으면 변경 지움」에 쓴다(<c>GridEditBinding.OriginalValues</c>).
    /// 새 행(질의 결과 밖)이거나 페이지가 메모리에 없으면 false.
    /// </summary>
    public bool TryGetBaseValue(long baseRow, int ordinal, out object? value)
    {
        if (baseRow >= 0 && baseRow < BaseRowCount)
        {
            var src = SourceRow(baseRow);
            if (_cache.TryGetResident((int)(src / PageSize), out var page))
            {
                var i = (int)(src - page.FirstRowIndex);
                if (i >= 0 && i < page.RowCount)
                {
                    value = page.Columns[ordinal][i];
                    return true;
                }
            }
        }

        value = null;
        return false;
    }

    /// <summary>셀 표시 글자. 페이지가 아직 없으면 빈 글자(그리기 쪽이 곧 다시 그린다). 같은 값 숨김이 켜져 있으면 앞 행과 같을 때 빈 글자.</summary>
    public string GetCellText(long viewRow, int ordinal)
    {
        if (!TryGetValue(viewRow, ordinal, out var v))
        {
            RequestPage((int)(SourceRow(BaseRowOf(viewRow)) / PageSize));
            return string.Empty;
        }

        var text = CellValueFormatter.Format(Columns[ordinal], v, Display);
        if (HideRepeatedValues && viewRow > 0 && TryGetValue(viewRow - 1, ordinal, out var prev)
            && CellValueFormatter.Format(Columns[ordinal], prev, Display) == text)
        {
            return string.Empty;
        }

        return text;
    }

    /// <summary>값이 NULL 이면 true(NULL 표시 색 구분용). 페이지가 없으면 false.</summary>
    public bool IsNull(long viewRow, int ordinal) => TryGetValue(viewRow, ordinal, out var v) && v is null or DBNull;

    /// <summary>숫자·날짜·간격 열은 오른쪽 맞춤.</summary>
    public bool IsRightAligned(int ordinal) => Columns[ordinal].Kind is ColumnDataKind.Number or ColumnDataKind.BinaryFloat;
}
