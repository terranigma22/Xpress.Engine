using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>Colas: quién atiende cada transferencia (lector compartido o escritor aislado), despertar y cancelar.</summary>
public sealed partial class CopyEngine
{
    internal void Kick()
    {
        // Se despierta fuera del candado (ver la regla en PauseGate).
        List<Action> kicks;
        lock (Sync)
        {
            kicks = [.. _readers.Live.Select(r => (Action)r.Kick),
                .. _state.Targets.Where(t => t.Work.Isolated is not null).Select(t => (Action)t.Work.Isolated!.Kick)];
        }
        foreach (var kick in kicks) kick();
    }

    /// <summary>¿Responde el dispositivo? Con tope: un dispositivo medio desconectado puede no contestar.</summary>
    internal void CancelTransfer(long transferId) => CancelAll([transferId]);

    internal void CancelTarget(Target target)
    {
        List<long> ids;
        lock (Sync)
        {
            ids = [.. _state.Transfers.Values.Where(t => t.Target == target).Select(t => t.Id)];
            // Al mover, un destino cancelado entero deja de contar: lo demás decide si el origen se quita.
            foreach (var entry in _moves.Drop(target)) EvaluateMove(entry);
        }
        CancelAll(ids);
    }

    internal void CancelJob(CopyJob job)
    {
        List<long> ids;
        lock (Sync) ids = [.. job.Transfers.Select(t => t.Id)];
        CancelAll(ids);
    }

    private void CancelAll(IEnumerable<long> transferIds)
    {
        var running = new List<Transfer>();
        lock (Sync)
        {
            foreach (var id in transferIds)
            {
                if (!_state.Transfers.TryGetValue(id, out var t) || t.IsTerminal) continue;
                t.Cancelling = true;
                // Pendiente (en cola o esperando un reintento): se cierra ya.
                if (t.State == TransferState.Pending) OnCancelled(t);
                // En curso: su lector o escritor lo detiene y llama a OnCancelled.
                else running.Add(t);
            }
        }
        // La cancelación se dispara fuera del candado (ver la regla en PauseGate).
        foreach (var t in running) t.Cts.Cancel();
        // Un lector o escritor que solo esperaba ficheros cancelados se queda sin trabajo y debe desaparecer.
        Kick();
    }

    /// <summary>
    /// Pone una transferencia en la cola de quien la va a atender, creándolo si no existe: el
    /// lector del volumen de origen (compartido) o el escritor del destino (aislado).
    /// </summary>
    private void Enqueue(Transfer t)
    {
        if (t.Queued) return;
        t.Queued = true;

        if (t.Target.IsIsolated)
        {
            var worker = t.Target.Work.Isolated;
            if (worker is null)
            {
                worker = new IsolatedWorker(this, t.Target);
                t.Target.Work.Isolated = worker;
                worker.Start(_shutdown.Token);
            }
            worker.Pending.Add(t);
            return;
        }

        var reader = _readers.GetOrCreate(t.Volume, out var created);
        if (created) reader.Start(_shutdown.Token);
        reader.Pending.Add(t);
    }

    /// <summary>Saca de su cola. Lo llama el lector al cogerla o el engine al cancelarla.</summary>
    internal void Dequeue(Transfer t)
    {
        if (!t.Queued) return;
        t.Queued = false;
        if (t.Target.IsIsolated) t.Target.Work.Isolated?.Pending.Remove(t);
        else _readers.Find(t.Volume)?.Pending.Remove(t);
    }

    /// <summary>
    /// Un lector se queda sin trabajo: desaparece. Se llama bajo <see cref="Sync"/> y solo si su
    /// cola está vacía, así que lo próximo que llegue de ese volumen crea un lector nuevo.
    /// </summary>
    internal void ReaderFinished(SharedReader reader)
    {
        if (_readers.Retire(reader)) _state.FinishedLoops.Add(reader.Loop);
    }

    /// <summary>Un escritor aislado se queda sin trabajo: desaparece. Bajo <see cref="Sync"/>.</summary>
    internal void IsolatedFinished(Target target, IsolatedWorker worker)
    {
        if (ReferenceEquals(target.Work.Isolated, worker))
        {
            target.Work.Isolated = null;
            _state.FinishedLoops.Add(worker.Loop);
            // El escritor terminó: su RAM guardada se suelta ya, sin esperar a que el engine entero
            // se quede sin trabajo. Así varios dispositivos no acumulan búferes ociosos.
            worker.Budget.Pool.Clear();
        }
    }

    /// <summary>Las estadísticas de un lector (las mismas toda la sesión). Bajo <see cref="Sync"/> o fuera.</summary>
    internal ReaderStats ReaderStatsFor(string volume, int? targetId) => _readers.StatsFor(volume, targetId);

    /// <summary>Los lectores compartidos vivos.</summary>
    internal ReaderRegistry Readers => _readers;

    /// <summary>Una transferencia terminó: libera su destino y deja de seguirla.</summary>
    private void Forget(Transfer t)
    {
        _state.Transfers.Remove(t.Id);
        if (_state.ActiveDestinations.TryGetValue(t.DestinationPath, out var active) && ReferenceEquals(active, t))
            _state.ActiveDestinations.Remove(t.DestinationPath);
    }

    private void LeaveRunning(Transfer t, bool completed = false)
    {
        t.Writing = false;
        t.Target.Work.Running.Remove(t);
        var written = t.ResetBytes();
        if (t.CountsAsNew) t.Target.Work.AddRunningBytes(-written);
        // Un parcial que no llega a completarse se borra: lo escrito ya no ocupa, la cuenta del libre
        // se pasa. Se vuelve a preguntar en cuanto el destino esté quieto.
        if (!completed && written > 0) t.Target.Work.FreeStale = true;
    }
}
