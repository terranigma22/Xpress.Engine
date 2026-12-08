using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// La lista de trabajo de un destino: lo que tiene por copiar, lo que copia, lo entregado, lo fallido y
/// lo cancelado. Desde ella se cancela un fichero o se pide copiarlo primero.
/// </summary>
public sealed partial class CopyEngine
{
    internal IReadOnlyList<WorkItem> GetWork(Target target)
    {
        lock (Sync)
        {
            List<WorkItem> items = [];
            // El sitio en cada cola se mira una vez por cola, no buscando cada fichero en ella.
            var positions = new Dictionary<TransferQueue, Dictionary<Transfer, int>>(ReferenceEqualityComparer.Instance);
            int QueuePosition(Transfer t)
            {
                if (!t.Queued) return -1;
                var pending = t.Target.IsIsolated ? t.Target.Work.Isolated?.Pending : _readers.Find(t.Volume)?.Pending;
                if (pending is null) return int.MaxValue;
                if (!positions.TryGetValue(pending, out var at)) positions[pending] = at = pending.Positions();
                return at.GetValueOrDefault(t, int.MaxValue);
            }
            // Lo vivo, en el orden en que se copiará: primero lo pedido primero, luego por llegada.
            var open = _state.Transfers.Values.Where(t => t.Target == target && !t.IsTerminal && !t.IsCancelled)
                .OrderByDescending(t => t.State == TransferState.Running)
                .ThenByDescending(t => t.First)
                .ThenBy(t => t.First ? t.FirstOrder : 0)
                .ThenBy(t => QueuePosition(t))
                .ThenBy(t => t.Id);
            var live = new HashSet<string>(Planner.PathComparer);
            foreach (var t in open)
            {
                live.Add(t.DestinationPath);
                items.Add(new WorkItem(t.Id, RelativeOf(t), t.File.Length,
                    t.State == TransferState.Running ? WorkState.Copying : WorkState.Queued,
                    t.State == TransferState.Running ? t.BytesWritten : 0, t.First));
            }
            // Un fallo cuya ruta vuelve a estar en marcha sale solo como lo que es ahora. Lo cancelado
            // no sale: cancelar lo saca de la lista (los contadores de la sesión sí lo cuentan).
            foreach (var t in FailedShown(target, live))
                items.Add(new WorkItem(t.Id, RelativeOf(t), t.File.Length, WorkState.Failed, Reason: t.FailReason));
            var noRoom = Texts.Reason(ReasonCode.NoRoom).Text;
            foreach (var e in target.Work.NoRoom.All)
                items.Add(new WorkItem(e.Id, e.Relative, e.File.Length, WorkState.NoRoom, Reason: noRoom));
            foreach (var d in target.Work.Deliveries.All.OrderBy(d => d.LastCopiedUtc))
                items.Add(new WorkItem(0, d.RelativePath, d.Length, WorkState.Done));
            return items;
        }
    }

    /// <summary>Cuántos ficheros tiene la lista de trabajo (lo mismo que <see cref="GetWork"/>, sin armarla).</summary>
    internal int WorkCount(Target target)
    {
        lock (Sync)
        {
            var live = _state.Transfers.Values.Where(t => t.Target == target && !t.IsTerminal && !t.IsCancelled)
                .Select(t => t.DestinationPath).ToList();
            return live.Count
                + FailedShown(target, new HashSet<string>(live, Planner.PathComparer)).Count()
                + target.Work.NoRoom.Count
                + target.Work.Deliveries.Count;
        }
    }

    /// <summary>Los fallos que salen en la lista: los que no se están reintentando ni vuelven a estar en marcha.</summary>
    private IEnumerable<Transfer> FailedShown(Target target, HashSet<string> live) =>
        target.Work.Failed.Where(f => !_state.Transfers.ContainsKey(f.Id) && !live.Contains(f.DestinationPath));

    internal bool CancelFile(Target target, long transferId)
    {
        lock (Sync)
            if (!_state.Transfers.TryGetValue(transferId, out var t) || t.Target != target || t.IsTerminal) return false;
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
                if (_state.Transfers.TryGetValue(id, out var t))
                {
                    if (t.Target != target || t.IsTerminal) continue;
                    t.RemovedFromWork = true;
                    live.Add(id);
                    // Un fallo que esperaba reintento también está en la lista de fallidos.
                    target.Work.Failed.Remove(t);
                    removed++;
                }
                else if (target.Work.NoRoom.Remove(id) is not null)
                {
                    _journal.MarkDirty();
                    removed++;
                }
                else if (target.Work.Failed.FirstOrDefault(f => f.Id == id) is { } failed)
                {
                    target.Work.Failed.Remove(failed);
                    Finished(failed);   // ya no se reintentará: deja de leer su origen
                    _journal.MarkDirty();
                    removed++;
                }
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
            if (!_state.Transfers.TryGetValue(transferId, out var t) || t.Target != target || t.IsTerminal || t.IsCancelled
                || t.State == TransferState.Running) return false;
            t.First = true;
            t.FirstOrder = ++_firstOrder;
            if (target.IsIsolated && t.Queued && target.Work.Isolated is { } worker)
            {
                worker.Pending.MoveAfterFirsts(t);
            }
        }
        Kick();
        return true;
    }
}
