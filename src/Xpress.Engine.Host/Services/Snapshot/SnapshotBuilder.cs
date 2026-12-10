namespace Xpress.Engine.Host.Services;

/// <summary>La foto del estado para pintar la interfaz (<c>/api/snapshot</c>).</summary>
public sealed class SnapshotBuilder(CopyEngine engine, Settings settings, DeviceCatalog devices, DeleteService deletes, ServerInfo info)
{
    /// <param name="remote">
    /// Con los destinos que son discos de otro equipo. Sin ellos es la foto que se le enseña a otro
    /// equipo: solo lo que maneja esta app (cada disco sale en la pantalla de su equipo).
    /// </param>
    public object Build(bool remote = true)
    {
        var snapshot = engine.GetSnapshot();
        var memory = ProcessMemory.Read();
        var targets = Targets(snapshot, remote);
        return new
        {
            targets,
            // Lectores activos: volúmenes de origen que se están leyendo; si uno es también destino, su id.
            readers = snapshot.Readers.Select(r => Reader(snapshot, r)).ToList(),
            snapshot.SharedRamInUse,
            snapshot.SharedRamCapacity,
            // Búferes libres guardados en el pool y modo de memoria del lector compartido.
            snapshot.SharedRamRetained,
            // Techo automático (RAM del sistema − reserva) o fijado a mano.
            sharedRamAuto = settings.SharedRamMb == 0,
            memoryMode = EngineStatus.MemoryModeText(engine),
            // El nivel con el que está corriendo el engine (puede pedir reinicio si el ajuste cambió).
            memoryPreset = MemoryPresets.Name(engine.Preset),
            process = EngineStatus.ProcessJson(memory),
            // Salud de los servicios de fondo: el engine nunca falla en silencio.
            health = EngineStatus.HealthJson(snapshot.Health),
            // RAM del equipo: el total lo da el runtime; la disponible, el sondeo del engine.
            systemRamTotal = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
            systemRamAvailable = MemoryProbe.Default?.AvailableBytes(),
            paused = snapshot.IsPaused,
            sessionBytes = targets.Sum(t => t.BytesDone),
            sessionFiles = targets.Sum(t => t.FilesDone),
            // La barra general es progreso (incluye recopias); los totales de la sesión, lo entregado.
            // Con algo aún abierto no llega a 100 (como el % de cada destino).
            sessionPercent = targets.Sum(t => t.ProgressTotal) is var all and > 0
                ? Math.Round(Math.Min(100.0 * targets.Sum(t => t.ProgressDone) / all, targets.Any(t => t.State is "copy" or "queued") ? 99.9 : 100), 1) : 0,
            startedAt = info.StartedAt,
        };
    }

    /// <summary>Solo los destinos (los mismos que la foto) y si la copia está en pausa: para la página en vivo.</summary>
    public (bool Paused, List<TargetView> Targets) TargetViews()
    {
        var snapshot = engine.GetSnapshot();
        return (snapshot.IsPaused, Targets(snapshot, remote: true));
    }

    private List<TargetView> Targets(EngineSnapshot snapshot, bool remote)
    {
        // Los ocultos no salen, salvo con trabajo en curso (como el Copier con los que leen).
        var hidden = engine.Targets.Where(t => !devices.IsVisible(t)).Select(t => t.Id).ToHashSet();
        return snapshot.Targets
            .Where(t => !hidden.Contains(t.Id) || TargetStates.StateOf(t) is "copy" or "queued" or "paused")
            // Desconectado y sin nada pendiente: ya no hace nada, sale de la lista. El engine guarda su
            // sesión: si vuelve, reaparece con sus contadores.
            .Where(t => t.IsConnected || TargetStates.HasWork(t))
            .Where(t => remote || !Network.RemoteDeviceProvider.IsRemoteRoot(t.Root))
            .Select(Target)
            .ToList();
    }

    private TargetView Target(TargetSnapshot t)
    {
        var name = devices.TargetName(t);
        return Target(t, name);
    }

    private TargetView Target(TargetSnapshot t, string name) => new()
    {
        Id = t.Id,
        Root = t.Root,
        Name = t.Alias ?? name,
        Alias = t.Alias,
        DeviceName = name,
        Mode = t.IsIsolated ? "isolated" : "shared",
        State = TargetStates.StateOf(t),
        IsPaused = t.IsPaused,
        IsConnected = t.IsConnected,
        // Cuántos ficheros tiene su lista de trabajo (la pestaña del explorador lo enseña).
        WorkCount = engine.FindTarget(t.Id)?.WorkCount ?? 0,
        // Borrando en segundo plano: cuántos ficheros de cuántos, y cuántos borrados esperan detrás.
        Deleting = deletes.StatusOf(t.Id) is { } ds ? new { Files = ds.Current?.Files ?? 0, Total = ds.Current?.Total ?? 0, ds.Queued } : null,
        // Cómo va el indexado del explorador (no afecta a la copia).
        Index = t.Index is { } idx
            ? new { Depth = DeviceScanner.IndexDepthText(idx.Depth), idx.Folders, idx.Pending, idx.Complete, idx.DiskReads }
            : null,
        Priority = t.Priority,
        BytesDone = t.BytesDone,
        BytesTotal = t.BytesTotal,
        Percent = Math.Round(t.Percent, 1),
        FilesDone = t.FilesDone,
        FilesTotal = t.FilesTotal,
        FilesFailed = t.FilesFailed,
        FilesNoRoom = t.FilesNoRoom,
        BytesNoRoom = t.BytesNoRoom,
        BytesRemaining = t.BytesRemaining,
        FreeBytes = t.FreeBytes,
        FreeAfter = t.FreeAfter,
        FilesSkipped = t.FilesSkipped,
        FilesRecopied = t.FilesRecopied,
        Unbuffered = engine.FindTarget(t.Id)?.WriteMode == WriteMode.Unbuffered,
        FilesRecopying = t.FilesRecopying,
        FilesCancelled = t.FilesCancelled,
        FilesCancelledRecent = t.FilesCancelledRecent,
        ProgressDone = t.ProgressDone,
        ProgressTotal = t.ProgressTotal,
        ElapsedSeconds = (int)t.Elapsed.TotalSeconds,
        Device = devices.DeviceOf(t.Root) is { } d ? new { d.Id, d.Name, d.Alias, d.Format, d.FreeBytes, d.TotalBytes, d.Kind, d.DetectedKind, d.Bus } : null,
        Speed = Math.Round(t.BytesPerSecond),
        // La del momento: la media de las muestras cerradas de la ventana (EngineOptions.SpeedWindow).
        CurrentSpeed = Math.Round(t.CurrentBytesPerSecond),
        // Lo leído que espera en RAM a escribirse en este destino, y su tope.
        RamInUse = t.RamInUse,
        RamLimit = t.RamLimit,
        EtaSeconds = t.Eta is { } eta ? (int?)Math.Round(eta.TotalSeconds) : null,
        // El fichero que se escribe ahora (uno) y cuántos esperan turno ya leídos.
        Current = t.Running.FirstOrDefault(r => r.IsWriting) is { } w
            ? new CurrentFile(Path.GetFileName(w.Name), w.Length == 0 ? 100 : Math.Round(100.0 * w.BytesWritten / w.Length, 1))
            : null,
        Queued = t.Running.Count(r => !r.IsWriting),
    };

    private object Reader(EngineSnapshot snapshot, ReaderSnapshot r) => new
    {
        r.Id,
        Root = r.Volume,
        Name = devices.ReaderName(r.Volume),
        // De qué disco leía antes de cambiar de lector.
        Previous = r.Previous is null ? null : devices.DeviceOf(r.Previous) is { IsSystem: false } p ? p.Name : DeviceCatalog.DisplayName(r.Previous),
        r.Reading,
        r.Parallel,
        r.Paused,
        Helpers = (r.Helpers ?? []).Select(h => new
        {
            Name = devices.ReaderName(h.Volume),
            h.Folder,
            h.Volume,
            h.Reading,
            h.FilesRead,
            h.BytesRead,
            Speed = Math.Round(h.BytesPerSecond),
        }).ToList(),
        r.IsIsolated,
        r.TargetId,
        File = r.File is null ? null : Path.GetFileName(r.File),
        r.FileLength,
        r.FileRead,
        r.BytesRead,
        r.FilesRead,
        r.BytesTotal,
        r.FilesTotal,
        Speed = Math.Round(r.BytesPerSecond),
        State = r.State switch
        {
            ReaderState.Reading => "reading",
            ReaderState.WaitingFreeRam => "waitingFreeRam",
            ReaderState.WaitingWriters => "waitingWriters",
            ReaderState.WaitingPaused => "waitingPaused",
            ReaderState.Finished => "finished",
            ReaderState.Paused => "paused",
            _ => "idle",
        },
        // A quién tira ahora; si no lee nada, los destinos que están en ese volumen (origen y destino a la vez).
        r.TargetIds,
        SourceOfTargetIds = snapshot.Targets.Where(t => devices.SameVolume(t.Root, r.Volume)).Select(t => t.Id).ToList(),
    };
}
