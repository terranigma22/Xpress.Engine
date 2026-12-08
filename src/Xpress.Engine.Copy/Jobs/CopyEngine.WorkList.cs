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
            // La lista va en el orden en que se encoló (o en el que el usuario movió a mano), sea cual
            // sea el estado de cada fichero: copiarse o terminar no lo cambia de sitio. Lo entregado en
            // una sesión anterior no tiene sitio: va delante, en el orden en que se copió.
            var order = target.Work.Order;
            List<(WorkOrder.Slot Slot, long Tie, WorkItem Item)> rows = [];
            var live = new HashSet<string>(Planner.PathComparer);
            foreach (var t in _state.Transfers.Values)
            {
                if (t.Target != target || t.IsTerminal || t.IsCancelled) continue;
                live.Add(t.DestinationPath);
                var relative = RelativeOf(t);
                // «Copiando» solo lo que escribe de verdad: lo ya leído que espera su turno sigue en cola.
                var running = t.State == TransferState.Running && t.Writing;
                rows.Add((order.Of(relative, t.Id), long.MaxValue, new WorkItem(t.Id, relative, t.File.Length,
                    running ? WorkState.Copying : WorkState.Queued, running ? t.BytesWritten : 0, t.First)));
            }
            // Un fallo cuya ruta vuelve a estar en marcha sale solo como lo que es ahora. Lo cancelado
            // no sale: cancelar lo saca de la lista (los contadores de la sesión sí lo cuentan).
            foreach (var t in FailedShown(target, live))
            {
                var relative = RelativeOf(t);
                rows.Add((order.Of(relative, t.Id), long.MaxValue, new WorkItem(t.Id, relative, t.File.Length, WorkState.Failed, Reason: t.FailReason)));
            }
            var noRoom = Texts.Reason(ReasonCode.NoRoom).Text;
            foreach (var e in target.Work.NoRoom.All)
                rows.Add((order.Of(e.Relative, e.Id), long.MaxValue, new WorkItem(e.Id, e.Relative, e.File.Length, WorkState.NoRoom, Reason: noRoom)));
            // Lo entregado de una ruta que vuelve a copiarse sale justo antes de su copia nueva.
            foreach (var d in target.Work.Deliveries.All)
                rows.Add((order.Of(d.RelativePath, 0), d.LastCopiedUtc.Ticks, new WorkItem(0, d.RelativePath, d.Length, WorkState.Done)));
            rows.Sort(static (x, y) => x.Slot.CompareTo(y.Slot) is var c and not 0 ? c : x.Tie.CompareTo(y.Tie));
            return [.. rows.Select(r => r.Item)];
        }
    }

    /// <summary>Cuántos ficheros tiene la lista de trabajo (lo mismo que <see cref="GetWork"/>, sin armarla).</summary>
    internal int WorkCount(Target target)
    {
        lock (Sync)
        {
            // La foto lo pide por cada destino a cada rato, con el candado cogido: se cuenta sin armar
            // nada, y las rutas vivas solo se juntan si hay fallidos que comprobar.
            var live = 0;
            foreach (var t in _state.Transfers.Values)
                if (t.Target == target && !t.IsTerminal && !t.IsCancelled) live++;
            var failed = target.Work.Failed.Count == 0 ? 0
                : FailedShown(target, new HashSet<string>(_state.Transfers.Values
                    .Where(t => t.Target == target && !t.IsTerminal && !t.IsCancelled).Select(t => t.DestinationPath), Planner.PathComparer)).Count();
            return live + failed + target.Work.NoRoom.Count + target.Work.Deliveries.Count;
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
            // En la lista, justo delante del primer fichero que aún no se escribe (detrás de lo movido
            // antes al mismo sitio): ahí se quedará, también al cerrar y abrir la lista.
            var order = target.Work.Order;
            var before = _state.Transfers.Values
                .Where(x => x.Target == target && x != t && !x.First && !x.IsTerminal && !x.IsCancelled && x.State != TransferState.Running)
                .Select(x => order.Of(RelativeOf(x), x.Id))
                .DefaultIfEmpty(order.Of(RelativeOf(t), t.Id))
                .Min();
            order.MoveBefore(RelativeOf(t), before.Position, t.FirstOrder);
            if (target.IsIsolated && t.Queued && target.Work.Isolated is { } worker)
            {
                worker.Pending.MoveAfterFirsts(t);
                worker.Pending.MarkFirst(t);
            }
            // Su lector ya no puede cortar al elegir: hay algo que pasa delante.
            else if (!target.IsIsolated) _readers.Find(t.Volume)?.Pending.MarkFirst(t);
        }
        Kick();
        return true;
    }
}
