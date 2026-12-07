namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Tareas sueltas de fondo (comprobar un dispositivo, poner o quitar su marca, cortar su E/S). El
/// cierre del engine las espera todas, también las que lancen otras mientras tanto.
/// </summary>
internal sealed class BackgroundWork(HealthMonitor health)
{
    private readonly List<Task> _tasks = [];

    /// <summary>Sigue una tarea: el cierre la espera.</summary>
    public void Add(Task task)
    {
        lock (_tasks)
        {
            _tasks.RemoveAll(t => t.IsCompleted);
            _tasks.Add(task);
        }
    }

    /// <summary>Sigue una tarea y, si falla, lo apunta en la salud.</summary>
    public void Track(Task task)
    {
        Add(task);
        health.Observe(task, "fondo");
    }

    /// <summary>Espera hasta que no quede ninguna. Nunca lanza: nada debe impedir el cierre.</summary>
    public async Task DrainAsync()
    {
        while (true)
        {
            Task[] pending;
            lock (_tasks)
            {
                _tasks.RemoveAll(t => t.IsCompleted);
                pending = [.. _tasks];
            }
            if (pending.Length == 0) return;
            try { await Task.WhenAll(pending).ConfigureAwait(false); }
            catch (Exception) { /* cada una ya trata sus errores; nada debe impedir el cierre */ }
        }
    }
}
