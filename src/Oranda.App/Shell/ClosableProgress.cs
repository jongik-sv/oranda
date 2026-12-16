namespace Oranda.App.Shell;

/// <summary>
/// 닫은 뒤에 도착한 진행 알림을 버리는 <see cref="IProgress{T}"/>. <see cref="Progress{T}"/> 는 알림을 나중에 부르므로(UI 문맥이 없으면 풀 스레드에서),
/// 일이 끝나 화면에 결과를 적은 뒤에 남은 알림이 「진행 중」 글로 되돌릴 수 있다. 기다리던 일이 끝나면 먼저 닫고 결과를 적는다.
/// </summary>
internal sealed class ClosableProgress<T> : IProgress<T>, IDisposable
{
    private readonly Lock _gate = new();
    private readonly Progress<T> _inner;
    private bool _closed;

    /// <summary>만든 스레드의 동기화 문맥(UI)에서 <paramref name="handler"/> 를 부른다.</summary>
    public ClosableProgress(Action<T> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _inner = new Progress<T>(value =>
        {
            lock (_gate)
            {
                if (!_closed)
                {
                    handler(value);
                }
            }
        });
    }

    public void Report(T value) => ((IProgress<T>)_inner).Report(value);

    /// <summary>이 뒤로는 처리기를 부르지 않는다. 부르는 중이면 끝나기를 기다린다.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _closed = true;
        }
    }
}
