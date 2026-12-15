using System.Diagnostics;
using Oranda.App.Features.Localization;
using Oranda.Core.Execution;
using Oranda.Core.Grid;
using Oranda.Core.Sessions;

namespace Oranda.App.Features.ResultGrid;

/// <summary>
/// 결과 하나의 코드 값 풀이(idea §2.4)를 돌린다: 풀이할 열을 정하고(<see cref="ICodeNameSource.PlanAsync"/>), 받은 페이지마다 열별로
/// 아직 묻지 않은 키를 모아(페이지·열마다 <see cref="CodeNameRule.MaxKeysPerQuery"/> 개까지) 한 번에 묻는다. UI 스레드에서 만들고 쓴다.
/// 그리드를 막지 않는다: 질의는 뒤에서 돌고, 답이 오면 다시 그리기만 한다. 세션이 바쁘면 잠시 뒤 다시 하고(<see cref="BusyRetries"/>번까지),
/// 권한 없음·시간 초과 같은 실패는 그 열만 멈추고 머리글에 표시한다(오류 창 없음). 결과가 바뀌거나 끄면 부른 쪽이 토큰을 취소한다.
/// </summary>
internal sealed class CodeLookupRun
{
    /// <summary>세션이 바쁠 때 다시 하기 전 기다림. 시험이 바꾼다.</summary>
    internal static Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    internal static readonly TimeSpan BusyRetryDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>세션이 바빠 다시 하는 횟수(약 20초). 넘으면 이번 키는 두고 다음 페이지 때 다시 묻는다.</summary>
    internal const int BusyRetries = 40;

    private readonly ResultGridModel _model;
    private readonly ICodeNameSource _source;
    private readonly ISession _session;
    private readonly SqlStatement _query;
    private readonly CancellationToken _ct;
    private readonly Queue<ResultPage> _queue = new();
    private CodeAnnotations? _names;
    private bool _pumping;
    private bool _stopped;

    public CodeLookupRun(ResultGridModel model, ICodeNameSource source, ISession session, SqlStatement query, CancellationToken ct)
    {
        _model = model;
        _source = source;
        _session = session;
        _query = query;
        _ct = ct;
    }

    /// <summary>지금 하고 있는(또는 마지막으로 한) 일. 시험이 기다린다.</summary>
    public Task Work { get; private set; } = Task.CompletedTask;

    public void Start() => Work = StartAsync();

    /// <summary>페이지 알림을 끊는다(토큰 취소는 부른 쪽 몫). 그린 풀이는 부른 쪽이 지운다.</summary>
    public void Stop()
    {
        _stopped = true;
        _model.PageArrived -= OnPage;
        _queue.Clear();
    }

    private async Task StartAsync()
    {
        try
        {
            var plan = await RetryBusyAsync(() => _source.PlanAsync(_session, _query, _model.Columns, _ct)).ConfigureAwait(true);
            if (plan is not { Count: > 0 } || _stopped || _ct.IsCancellationRequested)
            {
                return;
            }

            _names = new CodeAnnotations(plan);
            _model.SetCodeNames(_names);
            _model.PageArrived += OnPage;
            foreach (var page in _model.ResidentPages())
            {
                _queue.Enqueue(page);
            }

            await PumpAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_ct.IsCancellationRequested)
        {
            // 결과가 바뀌었거나 풀이를 껐다.
        }
        catch (Exception e)
        {
            // 열·외래키를 읽지 못했다(메타데이터 권한 등): 어느 열인지 모르므로 표시 없이 풀이만 하지 않는다.
            Trace.TraceWarning("코드 값 풀이: 풀이할 열을 정하지 못했다: {0}", e.Message);
        }
    }

    private void OnPage(object? sender, ResultPage page)
    {
        if (_stopped || _ct.IsCancellationRequested)
        {
            return;
        }

        _queue.Enqueue(page);
        if (!_pumping)
        {
            Work = PumpSafelyAsync();
        }
    }

    private async Task PumpSafelyAsync()
    {
        try
        {
            await PumpAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_ct.IsCancellationRequested)
        {
            // 결과가 바뀌었거나 풀이를 껐다.
        }
    }

    // 한 번에 하나씩(같은 세션에 풀이 질의를 겹쳐 보내지 않는다). 도는 동안 온 페이지는 줄에 쌓였다가 이어서 한다.
    private async Task PumpAsync()
    {
        if (_pumping || _names is null)
        {
            return;
        }

        _pumping = true;
        try
        {
            while (!_stopped && !_ct.IsCancellationRequested && _queue.TryDequeue(out var page))
            {
                foreach (var column in _names.Columns)
                {
                    if (column.Failure is null && !_stopped)
                    {
                        await LookupPageAsync(column, page).ConfigureAwait(true);
                    }
                }
            }
        }
        finally
        {
            _pumping = false;
        }
    }

    private async Task LookupPageAsync(CodeColumnNames column, ResultPage page)
    {
        var ordinal = column.Column.Ordinal;
        if (ordinal >= page.Columns.Count)
        {
            return;
        }

        var resultColumn = _model.Columns[ordinal];
        var values = page.Columns[ordinal];
        var keys = new List<CodeKey>();
        for (var i = 0; i < page.RowCount && i < values.Count && keys.Count < CodeNameRule.MaxKeysPerQuery; i++)
        {
            var value = values[i];
            if (CodeNameRule.NormalizeKey(value, column.Column.Numeric) is not { } key || column.WasAsked(key)
                || ResultFilter.ToBind(resultColumn, value!) is not { } bind)
            {
                continue;
            }

            column.MarkAsked(key);
            keys.Add(new CodeKey(key, bind));
        }

        if (keys.Count == 0)
        {
            return;
        }

        try
        {
            var names = await RetryBusyAsync(() => _source.LookupAsync(_session, column.Column, keys, _ct)).ConfigureAwait(true);
            if (names is null)
            {
                column.ForgetAsked(keys.Select(k => k.Normalized)); // 세션이 계속 바빴다: 다음 페이지 때 다시 묻는다
                return;
            }

            column.Add(names);
        }
        catch (OperationCanceledException) when (_ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            column.Fail(Reason(e));
        }

        if (!_stopped)
        {
            _model.NotifyCodeNamesChanged();
        }
    }

    /// <summary>세션이 바쁘면(<see cref="SessionBusyException"/>) 잠시 뒤 다시 한다. 끝내 바쁘면 null.</summary>
    private async Task<T?> RetryBusyAsync<T>(Func<Task<T>> work)
        where T : class
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await work().ConfigureAwait(true);
            }
            catch (SessionBusyException) when (attempt < BusyRetries && !_ct.IsCancellationRequested)
            {
                await Delay(BusyRetryDelay, _ct).ConfigureAwait(true);
            }
            catch (SessionBusyException)
            {
                return null;
            }
        }
    }

    /// <summary>머리글 풍선 도움말에 쓸 한 줄 이유.</summary>
    internal static string Reason(Exception e) => e switch
    {
        TimeoutException or OperationCanceledException => UiText.Get("CodeLookup.reason.timeout", "시간 초과"),
        _ => e.Message.ReplaceLineEndings(" ").Trim(),
    };
}
