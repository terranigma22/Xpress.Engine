namespace Xpress.Engine.Copy.Tests;

/// <summary>Guarda todos los eventos del engine desde que se crea, para revisarlos al final.</summary>
internal sealed class EventLog : IAsyncDisposable
{
    private readonly List<CopyEvent> _events = [];
    private readonly CancellationTokenSource _cts = new();
    private Task _reader = Task.CompletedTask;

    private EventLog() { }

    public static async Task<EventLog> StartAsync(CopyEngine engine)
    {
        var log = new EventLog();
        var listening = new TaskCompletionSource();
        log._reader = Task.Run(async () =>
        {
            try
            {
                await foreach (var e in engine.SubscribeEvents(log._cts.Token).WithPrologue(listening))
                    lock (log._events) log._events.Add(e);
            }
            catch (OperationCanceledException) { /* fin del test */ }
        });
        await listening.Task;
        return log;
    }

    public List<CopyEvent> All()
    {
        lock (_events) return [.. _events];
    }

    public IEnumerable<T> Of<T>() => All().OfType<T>();

    /// <summary>Espera a que llegue un evento (los eventos viajan por un canal y pueden ir un poco por detrás).</summary>
    public async Task WaitForAsync(Func<CopyEvent, bool> predicate, TimeSpan? timeout = null)
    {
        var limit = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (!All().Any(predicate))
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException("No llegó el evento esperado.");
            await Task.Delay(10);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        await _reader;
        _cts.Dispose();
    }
}
