using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// La lista de trabajo de un destino: lo que tiene por copiar, lo que copia, lo entregado, lo fallido y
/// lo cancelado. Desde ella se cancela un fichero o se pide copiarlo primero.
/// </summary>
public sealed partial class CopyEngine
{
    /// <summary>Lo cancelado que se recuerda por destino para la lista de trabajo.</summary>
    internal const int CancelledKept = 2000;

    internal IReadOnlyList<WorkItem> GetWork(Target target)
    {
        lock (Sync)
        {
            List<WorkItem> items = [];
            // Lo vivo, en el orden en que se copiará: primero lo pedido primero, luego por llegada.
            var open = _transfers.Values.Where(t => t.Target == target && !t.IsTerminal && !t.IsCancelled)
                .OrderByDescending(t => t.State == TransferState.Running)
                .ThenByDescending(t => t.First)
                .ThenBy(t => t.First ? t.FirstOrder : 0)
                .ThenBy(t => QueuePosition(t))
                .ThenBy(t => t.Id);
            foreach (var t in open)
                items.Add(new WorkItem(t.Id, RelativeOf(t), t.File.Length,
                    t.State == TransferState.Running ? WorkState.Copying : WorkState.Queued,
                    t.State == TransferState.Running ? t.BytesWritten : 0, t.First));
            foreach (var t in target.Failed.Where(f => !_transfers.ContainsKey(f.Id)))
                items.Add(new WorkItem(t.Id, RelativeOf(t), t.File.Length, WorkState.Failed, Reason: t.FailReason));
            foreach (var (id, path, length) in target.CancelledLog)
                items.Add(new WorkItem(id, path, length, WorkState.Cancelled));
            foreach (var d in target.Delivered.Values.OrderBy(d => d.LastCopiedUtc))
                items.Add(new WorkItem(0, d.RelativePath, d.Length, WorkState.Done));
            return items;
        }
    }

    /// <summary>Cuántos ficheros tiene la lista de trabajo (lo mismo que <see cref="GetWork"/>, sin armarla).</summary>
    internal int WorkCount(Target target)
    {
        lock (Sync)
            return _transfers.Values.Count(t => t.Target == target && !t.IsTerminal && !t.IsCancelled)
                + target.Failed.Count(f => !_transfers.ContainsKey(f.Id))
                + target.CancelledLog.Count
                + target.Delivered.Count;
    }

    /// <summary>Su sitio en la cola de su lector (los aislados copian en ese orden).</summary>
    private int QueuePosition(Transfer t)
    {
        if (!t.Queued) return -1;
        var pending = t.Target.IsIsolated ? t.Target.Isolated?.Pending : _readers.GetValueOrDefault(t.Volume)?.Pending;
        return pending?.IndexOf(t) ?? int.MaxValue;
    }

    internal bool CancelFile(Target target, long transferId)
    {
        lock (Sync)
            if (!_transfers.TryGetValue(transferId, out var t) || t.Target != target || t.IsTerminal) return false;
        CancelAll([transferId]);
        return true;
    }

    internal int RemoveFromWork(Target target, IEnumerable<long> transferIds)
    {
        var ids = transferIds.ToHashSet();
        List<long> live = [];
        var removed = 0;
        lock (Sync)
        {
            foreach (var id in ids)
            {
                if (_transfers.TryGetValue(id, out var t))
                {
                    if (t.Target != target || t.IsTerminal) continue;
                    t.RemovedFromWork = true;
                    live.Add(id);
                    // Un fallo que esperaba reintento también está en la lista de fallidos.
                    target.Failed.Remove(t);
                    removed++;
                }
                else if (target.Failed.FirstOrDefault(f => f.Id == id) is { } failed)
                {
                    target.Failed.Remove(failed);
                    _journalDirty = true;
                    removed++;
                }
                else removed += target.CancelledLog.RemoveAll(c => c.Id == id);
            }
        }
        if (live.Count > 0) CancelAll(live);
        return removed;
    }

    private long _firstOrder;

    /// <summary>
    /// Pide copiar primero un fichero que espera. En un destino aislado pasa al principio de su cola
    /// (detrás de lo pedido antes). En uno compartido, el lector lo elige antes que lo demás de ese
    /// volumen en cuanto el destino tiene sitio (los demás destinos del mismo fichero lo reciben a la vez).
    /// </summary>
    internal bool CopyFirst(Target target, long transferId)
    {
        lock (Sync)
        {
            if (!_transfers.TryGetValue(transferId, out var t) || t.Target != target || t.IsTerminal || t.IsCancelled
                || t.State == TransferState.Running) return false;
            t.First = true;
            t.FirstOrder = ++_firstOrder;
            if (target.IsIsolated && t.Queued && target.Isolated is { } worker)
            {
                worker.Pending.Remove(t);
                var at = worker.Pending.FindIndex(p => !p.First);
                worker.Pending.Insert(at < 0 ? worker.Pending.Count : at, t);
            }
        }
        Kick();
        return true;
    }
}
