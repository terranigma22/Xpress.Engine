using System.Collections.Concurrent;

namespace Xpress.Engine.Server.Services;

/// <summary>Resultado de un borrado pedido desde el explorador: lo que devolver, o el error.</summary>
public sealed record DeleteOutcome(object? Result, string? Error);

/// <summary>
/// Borrados en los destinos, uno a la vez en cada uno. En un dispositivo lento tardan: siguen en
/// segundo plano con su progreso en la foto del destino («deleting») y el resultado llega al feed.
/// </summary>
public sealed class DeleteService(EventFeed feed, DeviceCatalog devices)
{
    // Lo que se espera a un borrado antes de dejarlo en segundo plano.
    private static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(400);

    private readonly ConcurrentDictionary<int, DeleteJob> _running = new();
    private readonly Lock _sync = new();
    private readonly List<Task> _background = [];

    /// <summary>Cómo va el borrado de ese destino, o null si no está borrando.</summary>
    public DeleteProgress? ProgressOf(int targetId) => _running.TryGetValue(targetId, out var job) ? job.Last : null;

    /// <summary>
    /// Borra esas rutas del destino. Si acaba enseguida devuelve el resultado; si no, sigue en
    /// segundo plano y devuelve <c>running = true</c>.
    /// </summary>
    public async Task<DeleteOutcome> DeleteAsync(Target t, string[] paths)
    {
        if (devices.DeviceOf(t.Root) is { CanDelete: false } device)
            return new(null, $"{device.Name} no deja borrar: actívalo en Dispositivos.");
        var job = new DeleteJob();
        if (!_running.TryAdd(t.Id, job))
            return new(null, $"Ya se está borrando en {devices.NameOf(t.Root)}: espera a que termine.");
        var task = Task.Run(() =>
        {
            try { return t.Delete(paths, job); }
            finally { _running.TryRemove(t.Id, out _); }
        });
        if (await Task.WhenAny(task, Task.Delay(Wait)) != task)
        {
            // Sigue borrando: el resultado irá al feed.
            Track(FinishAsync(t, task));
            return new(new { Files = 0, Bytes = 0L, Running = true, Failed = Array.Empty<object>() }, null);
        }
        try { return new(Done(t, await task), null); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new(null, e.Message);
        }
    }

    /// <summary>
    /// Quitar tirando: quita en segundo plano, destino a destino, lo que dicen los planes. Devuelve
    /// cuántos destinos empezaron; el resultado de cada uno va al feed.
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
            var job = new DeleteJob();
            if (!_running.TryAdd(t.Id, job))
            {
                feed.Note($"Ya se está borrando en {name}: espera a que termine.", "warn");
                continue;
            }
            started++;
            Track(RemoveAsync(t, name, plan, job));
        }
        return started;
    }

    private async Task RemoveAsync(Target t, string name, RemovalPlan plan, DeleteJob job)
    {
        try
        {
            var result = await Task.Run(() => t.RemoveDropped(plan, job));
            feed.Note($"{name}: quitados {result.Files} ficheros ({Format.Size(result.Bytes)})"
                + (plan.Different.Count > 0 ? $", {plan.Different.Count} distintos se dejaron" : "")
                + (result.Failed.Count > 0 ? $", {result.Failed.Count} sin quitar: {result.Failed[0].Reason}" : ""),
                result.Failed.Count > 0 || plan.Different.Count > 0 ? "warn" : "acc");
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            feed.Note($"{name}: no se pudo quitar: {e.Message}", "warn");
        }
        finally { _running.TryRemove(t.Id, out _); }
    }

    private object Done(Target t, DeleteResult result)
    {
        feed.Note($"{devices.NameOf(t.Root)}: borrados {result.Files} ficheros ({Format.Size(result.Bytes)})"
            + (result.Failed.Count > 0 ? $", {result.Failed.Count} sin borrar: {result.Failed[0].Reason}" : ""),
            result.Failed.Count > 0 ? "warn" : "acc");
        return new { result.Files, result.Bytes, Running = false, Failed = result.Failed.Select(f => new { f.Path, f.Reason }) };
    }

    private async Task FinishAsync(Target t, Task<DeleteResult> task)
    {
        try { Done(t, await task); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            feed.Note($"{devices.NameOf(t.Root)}: no se pudo borrar: {e.Message}", "warn");
        }
    }

    // Los borrados en segundo plano se guardan para que ninguna tarea quede sin esperar.
    private void Track(Task task)
    {
        lock (_sync)
        {
            _background.RemoveAll(x => x.IsCompleted);
            _background.Add(task);
        }
    }
}
