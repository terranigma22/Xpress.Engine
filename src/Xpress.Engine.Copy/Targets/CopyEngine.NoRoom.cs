using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// «No caben»: lo que no cupo en el espacio libre de un destino al encolarlo. Se ve, se re-encola (a
/// mano o solo, cuando hay sitio), se quita o se vacía. Re-encolar vuelve a planificar esos ficheros
/// con sus mismas rutas en el destino: lo que siga sin caber vuelve a la lista, en orden.
/// </summary>
public sealed partial class CopyEngine
{
    internal IReadOnlyList<NoRoomItem> GetNoRoom(Target target)
    {
        lock (Sync)
            return [.. target.Work.NoRoom.All.Select(e => new NoRoomItem(e.Id, e.Relative, e.File.FullPath, e.File.Length))];
    }

    /// <summary>
    /// Saca de la lista esos ficheros (todos si <paramref name="ids"/> es null) y los manda a planificar
    /// en un trabajo nuevo hacia ese destino. No bloquea. Null si no había nada que re-encolar.
    /// </summary>
    internal CopyJob? RequeueNoRoom(Target target, IEnumerable<long>? ids, bool auto = false)
    {
        var wanted = ids?.ToHashSet();
        List<NoRoomEntry> taken;
        lock (Sync)
        {
            if (!_state.Targets.Contains(target)) return null;
            var list = target.Work.NoRoom;
            // En el orden de la lista, no en el de los ids pedidos.
            taken = wanted is null ? list.TakeAll()
                : [.. list.All.Where(e => wanted.Contains(e.Id)).ToList().Select(e => list.Remove(e.Id)!)];
            if (taken.Count == 0) return null;
            _journal.MarkDirty();
        }
        CopyJob job;
        try
        {
            job = Copy([], [target], new CopyOptions(), [.. taken.Select(e => (e.File.FullPath, e.Relative))]);
        }
        catch (Exception e) when (e is ObjectDisposedException or ArgumentException or InvalidOperationException)
        {
            // No se pudo encolar (el engine se cierra, el destino ya no está): no se pierde nada.
            lock (Sync)
            {
                foreach (var entry in taken) target.Work.NoRoom.Add(entry);
                _journal.MarkDirty();
            }
            if (auto) return null;
            throw;
        }
        _hub.Publish(new NoRoomRequeued(job.Id, target.Id, taken.Count, taken.Sum(e => e.File.Length), auto));
        return job;
    }

    /// <summary>Vacía la lista. Devuelve cuántos había.</summary>
    internal int ClearNoRoom(Target target)
    {
        lock (Sync)
        {
            var count = target.Work.NoRoom.Count;
            if (count == 0) return 0;
            target.Work.NoRoom.Clear();
            _journal.MarkDirty();
            return count;
        }
    }

    /// <summary>
    /// Puede haber sitio nuevo en ese destino (se borró algo, se reconectó, terminó su trabajo): si
    /// re-encola solo (<see cref="TargetConfig.AutoRequeueNoRoom"/>) y tiene algo en «No caben», lo mira
    /// de fondo. Los avisos seguidos se agrupan: una comprobación en marcha y, como mucho, otra después.
    /// Nunca bloquea; se puede llamar con <see cref="Sync"/> cogido.
    /// </summary>
    private void RoomMayHaveFreed(Target target)
    {
        lock (Sync)
        {
            var work = target.Work;
            if (!target.Config.AutoRequeueNoRoom || work.NoRoom.Count == 0 || _shutdown.IsCancellationRequested) return;
            if (work.NoRoomChecking)
            {
                work.NoRoomRecheck = true;
                return;
            }
            work.NoRoomChecking = true;
        }
        // FreeSpace es síncrono y puede ser lento (un dispositivo remoto): en su propio hilo, nunca bajo el candado.
        _background.Track(Task.Run(() => AutoRequeue(target)));
    }

    /// <summary>
    /// Si lo primero de «No caben» ya cabe, re-encola la lista: el plan corta otra vez en orden en el
    /// primero que siga sin caber. Si no cabe ni el primero, no toca nada.
    /// </summary>
    private void AutoRequeue(Target target)
    {
        while (true)
        {
            long? free;
            try { free = target.Driver.FreeSpace(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                free = null;   // no se sabe: no se re-encola solo
            }
            bool fits;
            lock (Sync)
            {
                target.Work.NoRoomRecheck = false;
                fits = free is long available && target.IsConnected && !_shutdown.IsCancellationRequested
                    && target.Work.NoRoom.First is { } head && RemainingBytes(target) + head.File.Length <= available;
            }
            if (fits) RequeueNoRoom(target, null, auto: true);
            lock (Sync)
            {
                if (!target.Work.NoRoomRecheck || _shutdown.IsCancellationRequested)
                {
                    target.Work.NoRoomChecking = false;
                    return;
                }
            }
        }
    }
}
