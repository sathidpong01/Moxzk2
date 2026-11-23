namespace Moxzk.Desktop.Cleaning;

// One native model per processor, shared by windows/queues. A request owns its RunOptions,
// tensors and cancellation; waiting callers can cancel without terminating another run.
internal sealed class SerializedModel<T> : IDisposable where T : class, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private T? _model;
    private string? _key;
    private int _disposed;

    public TResult Run<TResult>(string key, Func<T> create, Func<T, TResult> run, CancellationToken token)
    {
        _gate.Wait(token); // Called only inside the processing worker, never on the UI thread.
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            token.ThrowIfCancellationRequested();
            if (_key != key)
            {
                _model?.Dispose(); _model = null; _key = null;
            }
            _model ??= create();
            _key = key;
            token.ThrowIfCancellationRequested();
            return run(_model);
        }
        finally { Release(); }
    }

    private void Release()
    {
        try
        {
            if (Volatile.Read(ref _disposed) != 0) { _model?.Dispose(); _model = null; _key = null; }
        }
        finally { _gate.Release(); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0 && _gate.Wait(0)) Release();
        // An active request releases native resources in its finally; shutdown never waits on it.
    }

    internal bool TryReleaseCache()
    {
        if (!_gate.Wait(0)) return false;
        try { _model?.Dispose(); _model = null; _key = null; return true; }
        finally { _gate.Release(); }
    }
}
