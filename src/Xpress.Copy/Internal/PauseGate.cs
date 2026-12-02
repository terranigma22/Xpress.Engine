namespace Xpress.Copy.Internal;

/// <summary>Pausa asíncrona sin sondeo: quien espera se despierta al continuar.</summary>
internal sealed class PauseGate
{
    private readonly Lock _sync = new();
    private TaskCompletionSource _open = NewOpen(completed: true);
    private CancellationTokenSource _pausedCts = new();

    public bool IsPaused { get; private set; }

    /// <summary>Se cancela en el momento en que se pausa. Sirve para despertar esperas.</summary>
    public CancellationToken PausedToken
    {
        get { lock (_sync) return _pausedCts.Token; }
    }

    public bool Pause()
    {
        lock (_sync)
        {
            if (IsPaused) return false;
            IsPaused = true;
            _open = NewOpen(completed: false);
            _pausedCts.Cancel();
            return true;
        }
    }

    public bool Resume()
    {
        lock (_sync)
        {
            if (!IsPaused) return false;
            IsPaused = false;
            _pausedCts.Dispose();
            _pausedCts = new CancellationTokenSource();
            _open.TrySetResult();
            return true;
        }
    }

    public Task WaitAsync(CancellationToken ct)
    {
        Task open;
        lock (_sync) open = _open.Task;
        return open.IsCompleted ? Task.CompletedTask : open.WaitAsync(ct);
    }

    private static TaskCompletionSource NewOpen(bool completed)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (completed) tcs.SetResult();
        return tcs;
    }
}
