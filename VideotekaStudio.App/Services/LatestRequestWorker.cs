namespace VideotekaStudio.App.Services;

// Finish the active request, then process only the newest pending request.
// Continuous input must not cancel every decode before it produces a frame.
public sealed class LatestRequestWorker<T>(Func<T, CancellationToken, Task> process) : IDisposable
{
    private readonly object _gate = new();
    private CancellationTokenSource? _active;
    private T _pending = default!;
    private bool _hasPending;
    private bool _disposed;
    public event Action<Exception>? Failed;

    public void Request(T request)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _pending = request;
            _hasPending = true;
            if (_active is not null) return;
            var cancellation = new CancellationTokenSource();
            _active = cancellation;
            _ = Task.Run(() => RunAsync(cancellation));
        }
    }

    private async Task RunAsync(CancellationTokenSource cancellation)
    {
        try
        {
            while (true)
            {
                T request;
                lock (_gate)
                {
                    if (cancellation.IsCancellationRequested || !_hasPending) return;
                    request = _pending;
                    _pending = default!;
                    _hasPending = false;
                }
                try { await process(request, cancellation.Token); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
                catch (Exception exception) { Failed?.Invoke(exception); }
                lock (_gate)
                {
                    if (!ReferenceEquals(_active, cancellation)) return;
                    if (!_hasPending)
                    {
                        _active = null;
                        return;
                    }
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_active, cancellation)) _active = null;
                cancellation.Dispose();
            }
        }
    }

    public void Cancel()
    {
        lock (_gate)
        {
            _hasPending = false;
            _pending = default!;
            _active?.Cancel();
            _active = null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            Cancel();
        }
    }
}
