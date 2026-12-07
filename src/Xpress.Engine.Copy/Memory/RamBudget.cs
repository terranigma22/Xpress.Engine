namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Presupuesto de RAM asíncrono. Quien pide más de lo disponible espera, en orden de llegada,
/// hasta que alguien devuelve memoria.
/// </summary>
internal sealed class RamBudget(long capacity, long chunk)
{
    /// <summary>Los búferes de los bloques de este presupuesto.</summary>
    public BlockPool Pool { get; } = new(chunk);

    private readonly Lock _sync = new();
    private readonly LinkedList<Waiter> _waiters = new();
    private long _available = capacity;

    public long Capacity { get; } = capacity;
    public long InUse { get { lock (_sync) return Capacity - _available; } }

    /// <summary>Bytes que hay que reservar para leer <paramref name="size"/> (el tamaño real del búfer).</summary>
    public int CapacityFor(int size) => Pool.CapacityFor(size);

    public async ValueTask RentAsync(long bytes, CancellationToken ct)
    {
        if (bytes > Capacity)
            throw Texts.Current.Error(m => new ArgumentOutOfRangeException(nameof(bytes), m), MessageCode.RamBudgetExceeded, bytes, Capacity);

        Waiter waiter;
        LinkedListNode<Waiter> node;
        lock (_sync)
        {
            if (_waiters.Count == 0 && _available >= bytes)
            {
                _available -= bytes;
                return;
            }
            waiter = new Waiter(bytes);
            node = _waiters.AddLast(waiter);
        }

        await using (ct.Register(() =>
        {
            lock (_sync)
            {
                if (!waiter.Tcs.Task.IsCompleted && node.List is not null)
                {
                    _waiters.Remove(node);
                    waiter.Tcs.TrySetCanceled(ct);
                }
            }
        }))
        {
            await waiter.Tcs.Task.ConfigureAwait(false);
        }
    }

    public void Return(long bytes)
    {
        lock (_sync)
        {
            _available += bytes;
            while (_waiters.First is { } first && first.Value.Bytes <= _available)
            {
                _waiters.RemoveFirst();
                _available -= first.Value.Bytes;
                first.Value.Tcs.TrySetResult();
            }
        }
    }

    private sealed class Waiter(long bytes)
    {
        public long Bytes { get; } = bytes;
        public TaskCompletionSource Tcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
