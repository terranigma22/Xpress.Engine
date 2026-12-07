using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Xpress.Engine.Host.Services;

/// <summary>Resultado de un borrado pedido desde el explorador: lo que devolver, o el error.</summary>
public sealed record DeleteOutcome(object? Result, string? Error);

/// <summary>Cómo van los borrados de un destino: el que se hace ahora y cuántos esperan detrás.</summary>
public sealed record DeleteStatus(DeleteProgress? Current, int Queued);

/// <summary>
/// Borrados en los destinos, en cola como en el Copier: un canal por destino con un solo consumidor.
/// Se pueden pedir borrados seguidos aunque otro esté en marcha: esperan su turno y se hacen en orden,
/// de uno en uno en cada destino. En un dispositivo lento tardan: su progreso sale en la foto del
/// destino («deleting») y el resultado llega al feed.
/// </summary>
public sealed class DeleteService(EventFeed feed, DeviceCatalog devices) : IAsyncDisposable
{
    // Lo que se espera a un borrado antes de dejarlo en segundo plano.
    private static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(400);

    /// <summary>Un borrado en cola: lo que hace y cómo avisa de que terminó.</summary>
    private sealed record Work(Func<DeleteJob, Task> Run);

    /// <summary>La cola de un destino: su canal, su consumidor y lo que está haciendo.</summary>
    private sealed class TargetQueue
    {
        public Channel<Work> Channel { get; } = System.Threading.Channels.Channel.CreateUnbounded<Work>(new UnboundedChannelOptions { SingleReader = true });
        public Task Consumer { get; set; } = Task.CompletedTask;
        public int Queued;
        public DeleteJob? Current;
    }

    private readonly ConcurrentDictionary<int, TargetQueue> _queues = new();
    private readonly Lock _sync = new();
    private readonly List<Task> _background = [];

    /// <summary>Cómo van los borrados de ese destino, o null si no borra ni tiene nada en cola.</summary>
    public DeleteStatus? StatusOf(int targetId)
    {
        if (!_queues.TryGetValue(targetId, out var queue)) return null;
        var current = Volatile.Read(ref queue.Current);
        var queued = Volatile.Read(ref queue.Queued);
        return current is null && queued == 0 ? null : new DeleteStatus(current?.Last, queued);
    }

    /// <summary>
    /// Borra esas rutas del destino. Si es lo único en cola y acaba enseguida, devuelve el resultado;
    /// si no, sigue en segundo plano (o espera su turno) y devuelve <c>running = true</c>.
    /// </summary>
    public async Task<DeleteOutcome> DeleteAsync(Target t, string[] paths)
    {
        if (devices.DeviceOf(t.Root) is { CanDelete: false } device)
            return new(null, $"{device.Name} no deja borrar: actívalo en Dispositivos.");
        var done = new TaskCompletionSource<DeleteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = Enqueue(t, async job =>
        {
            try { done.SetResult(await Task.Run(() => t.Delete(paths, job)).ConfigureAwait(false)); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                done.SetException(e);
            }
        });
        if (await Task.WhenAny(done.Task, Task.Delay(Wait)).ConfigureAwait(false) != done.Task)
        {
            // Sigue borrando, o espera a los de antes: el resultado irá al feed.
            Track(FinishAsync(t, done.Task));
            return new(new { Files = 0, Bytes = 0L, Running = true, Queued = queued, Failed = Array.Empty<object>() }, null);
        }
        try { return new(Done(t, await done.Task.ConfigureAwait(false)), null); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new(null, e.Message);
        }
    }

    /// <summary>
    /// Quitar tirando: encola en cada destino lo que dicen los planes. Devuelve en cuántos destinos se
    /// encoló; el resultado de cada uno va al feed.
    /// </summary>
    public int StartRemoval(IReadOnlyList<RemovalPlan> plans, IReadOnlyList<Target> targets)
    {
        var started = 0;
        foreach (var plan in plans)
        {
            var t = targets.First(x => x.Id == plan.TargetId);
            var name = devices.NameOf(t.Root);
            if (plan.Refused is not null || devices.DeviceOf(t.Root) is { CanDelete: false } || plan.Remove.Count == 0)
            {
                if (plan.Different.Count > 0) feed.Note($"{name}: {plan.Different.Count} distintos de lo tirado, se dejan", "warn");
                continue;
            }
            started++;
            Enqueue(t, job => RemoveAsync(t, name, plan, job));
        }
        return started;
    }

    /// <summary>
    /// Pone un borrado en la cola del destino (creándola, con su consumidor, si no existe). Nunca
    /// bloquea. Devuelve cuántos tiene delante.
    /// </summary>
    private int Enqueue(Target t, Func<DeleteJob, Task> run)
    {
        var queue = _queues.GetOrAdd(t.Id, _ => new TargetQueue());
        lock (_sync)
        {
            if (queue.Consumer.IsCompleted) queue.Consumer = ConsumeAsync(queue);
        }
        var ahead = Interlocked.Increment(ref queue.Queued) - 1 + (Volatile.Read(ref queue.Current) is null ? 0 : 1);
        if (!queue.Channel.Writer.TryWrite(new Work(run)))
            Interlocked.Decrement(ref queue.Queued);   // solo al cerrar: no se acepta nada más
        return ahead;
    }

    /// <summary>El consumidor de un destino: un borrado tras otro, en el orden en que se pidieron.</summary>
    private async Task ConsumeAsync(TargetQueue queue)
    {
        await Task.Yield();
        await foreach (var work in queue.Channel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            Interlocked.Decrement(ref queue.Queued);
            var job = new DeleteJob();
            Volatile.Write(ref queue.Current, job);
            try { await work.Run(job).ConfigureAwait(false); }
            finally { Volatile.Write(ref queue.Current, null); }
        }
    }

    private async Task RemoveAsync(Target t, string name, RemovalPlan plan, DeleteJob job)
    {
        try
        {
            var result = await Task.Run(() => t.RemoveDropped(plan, job)).ConfigureAwait(false);
            feed.Note($"{name}: quitados {result.Files} ficheros ({Format.Size(result.Bytes)})"
                + (plan.Different.Count > 0 ? $", {plan.Different.Count} distintos se dejaron" : "")
                + (result.Failed.Count > 0 ? $", {result.Failed.Count} sin quitar: {result.Failed[0].Reason}" : ""),
                result.Failed.Count > 0 || plan.Different.Count > 0 ? "warn" : "acc");
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            feed.Note($"{name}: no se pudo quitar: {e.Message}", "warn");
        }
    }

    private object Done(Target t, DeleteResult result)
    {
        feed.Note($"{devices.NameOf(t.Root)}: borrados {result.Files} ficheros ({Format.Size(result.Bytes)})"
            + (result.Failed.Count > 0 ? $", {result.Failed.Count} sin borrar: {result.Failed[0].Reason}" : ""),
            result.Failed.Count > 0 ? "warn" : "acc");
        return new { result.Files, result.Bytes, Running = false, Queued = 0, Failed = result.Failed.Select(f => new { f.Path, f.Reason }) };
    }

    private async Task FinishAsync(Target t, Task<DeleteResult> task)
    {
        try { Done(t, await task.ConfigureAwait(false)); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            feed.Note($"{devices.NameOf(t.Root)}: no se pudo borrar: {e.Message}", "warn");
        }
    }

    // Los avisos en segundo plano se guardan para que ninguna tarea quede sin esperar.
    private void Track(Task task)
    {
        lock (_sync)
        {
            _background.RemoveAll(x => x.IsCompleted);
            _background.Add(task);
        }
    }

    /// <summary>Al cerrar: no se aceptan más borrados y se terminan los que están en cola.</summary>
    public async ValueTask DisposeAsync()
    {
        foreach (var queue in _queues.Values) queue.Channel.Writer.TryComplete();
        Task[] pending;
        lock (_sync) pending = [.. _queues.Values.Select(q => q.Consumer), .. _background];
        await Task.WhenAll(pending).ConfigureAwait(false);
    }
}
