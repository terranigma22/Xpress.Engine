using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>La foto del engine para la interfaz: destinos, lectores, RAM y salud.</summary>
public sealed partial class CopyEngine
{
    /// <summary>Foto del estado actual, para pintar una interfaz.</summary>
    public EngineSnapshot GetSnapshot()
    {
        List<TargetSnapshot> targets;
        List<DeviceIndex?> indexes;
        List<ReaderSnapshot> readers;
        long ramInUse, ramCapacity, ramRetained;
        bool paused;
        EngineHealthInfo health;
        lock (Sync)
        {
            indexes = new List<DeviceIndex?>(_state.Targets.Count);
            targets = _state.Targets.Select(t =>
            {
                indexes.Add(_explorer.IndexOf(t));
                var deliveries = t.Deliveries;
                var done = deliveries.CompletedBytes + t.RunningBytes;
                // Una recopia reemplaza al fichero ya entregado: no suma a lo entregado (no es una entrega
                // nueva), pero en lo que se ve vuelve a estar por copiar. Copiar 6, borrarlos y volver a
                // tirarlos se ve como una copia normal: de 0 a 6, no de 6 a 12.
                var repeatWritten = t.Running.Where(r => !r.CountsAsNew).Sum(r => r.BytesWritten);
                // Lo cancelado desde la última tirada sigue en el total: cancelar no se ve como «100 %».
                var progressTotal = deliveries.TotalBytes + t.CancelledRecentBytes;
                var progressDone = Math.Clamp(done - t.RepeatBytesOpen + repeatWritten, 0, progressTotal);
                var remaining = Math.Max(0, deliveries.TotalBytes - done) + Math.Max(0, t.RepeatBytesOpen - repeatWritten);
                // La ETA sale de la media, no de la instantánea: así no salta con la caché del sistema.
                TimeSpan? eta = t.Speed.Average > 1 && remaining > 0 ? TimeSpan.FromSeconds(remaining / t.Speed.Average) : null;
                return new TargetSnapshot(t.Id, t.Root, t.IsIsolated, t.IsPaused, t.IsConnected, t.Priority,
                    done, deliveries.TotalBytes, deliveries.FilesDone, deliveries.FilesTotal, t.FilesFailed, t.FilesSkipped,
                    t.Speed.Average, t.Speed.Current, eta,
                    [.. t.Running.OrderBy(r => r.Id).Select(r => new RunningFile(r.Id, RelativeOf(r), r.BytesWritten, r.File.Length, r.Writing))],
                    t.FilesRecopied, t.Speed.WorkingTime, progressDone, progressTotal, t.RepeatsOpen,
                    t.FilesCancelled, t.CancelledRecentFiles, t.FilesDeleted, t.FilesMoved,
                    RamInUse: t.IsolatedBudget?.InUse ?? t.SharedQueued,
                    RamLimit: t.IsolatedBudget?.Capacity ?? Memory.SharedRamWithExtraOf(t));
            }).ToList();
            // Lo que le queda a cada lector: cada fichero de origen una vez, aunque vaya a varios destinos.
            static ReaderSnapshot WithPending(ReaderStats stats, List<Transfer> pending)
            {
                var files = pending.DistinctBy(t => t.File.FullPath, StringComparer.Ordinal).ToList();
                return stats.Snapshot(files.Sum(t => t.File.Length), files.Count);
            }
            readers = [
                .. _readers.Live.Select(r => WithPending(r.Stats, r.Pending)),
                .. _state.Targets.Where(t => t.Isolated is not null).Select(t => WithPending(t.Isolated!.Stats, t.Isolated!.Pending))];

            ramInUse = Memory.Shared.InUse;
            ramCapacity = Memory.Shared.Capacity;
            ramRetained = Memory.Shared.Pool.RetainedBytes
                + _state.Targets.Sum(t => t.IsolatedBudget?.Pool.RetainedBytes ?? 0);
            paused = IsPaused;
            health = Health;
        }

        // El estado del índice se lee fuera del candado: su lector de fondo también puede necesitarlo.
        for (var i = 0; i < targets.Count; i++)
            if (indexes[i] is { } index) targets[i] = targets[i] with { Index = index.State };
        return new EngineSnapshot(targets, ramInUse, ramCapacity, readers, paused, health, ramRetained);
    }
}
