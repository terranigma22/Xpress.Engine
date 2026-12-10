namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// El pulso del engine, una vez por <see cref="EngineOptions.TelemetryInterval"/>: velocidades de
/// lectores y destinos, sonda de escrituras atascadas, devolución de RAM que sobra y guardado del
/// diario. Un tick malo se registra en la salud y el siguiente sigue.
/// </summary>
internal sealed class TelemetryService(
    ITelemetryHost host,
    MemoryManager memory,
    SessionJournal journal,
    HealthMonitor health,
    BackgroundWork background,
    IEngineIo io,
    IClock clock,
    EngineOptions options,
    EngineTimings timings)
{
    // Sin trabajo durante este rato, se devuelven los búferes guardados.
    private static readonly TimeSpan IdleRelease = TimeSpan.FromSeconds(2);

    // Última devolución de RAM mientras había trabajo (cada MaintenanceInterval como máximo).
    private DateTime _lastMaintenanceUtc = clock.UtcNow;
    private DateTime _idleSince = clock.UtcNow;

    public async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(options.TelemetryInterval);
        _idleSince = clock.UtcNow;
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                // Un tick malo no puede dejar al engine sin velocidad, sin ETA ni sin liberar RAM.
                try
                {
                    io.OnTelemetryTick();
                    Tick();
                    health.Clear("telemetría");
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    health.Fault("telemetría", e);
                }
            }
        }
        catch (OperationCanceledException) { /* cierre normal */ }
    }

    private void Tick()
    {
        MaintainMemory();
        journal.SaveIfDue();

        List<ReaderStats> readers;
        lock (host.Sync) readers = [.. host.ReaderStats];
        foreach (var stats in readers) stats.UpdateSpeed(options.TelemetryInterval, options.SpeedWindow);

        lock (host.Sync)
            foreach (var target in host.RegisteredTargets) UpdateTarget(target);

        SampleFreeSpace();
    }

    /// <summary>
    /// Pregunta de fondo el espacio libre de los destinos conectados, para el libre de ahora y al
    /// terminar de la foto. Como mucho cada <see cref="EngineTimings.FreeSpaceInterval"/>, y en
    /// cuanto el destino quede quieto si un suceso dejó vieja la muestra. Con el destino escribiendo
    /// la medida puede quedarse corta (parcial ya reservado o caché sin soltar): solo se acepta si
    /// dice más libre, que es lo que pasa cuando algo se borró (dentro o fuera de la app). Quieto, se
    /// toma el valor exacto. Entre medias resta lo escrito y el número no baila.
    /// Fuera del candado y sin frenar el pulso: el driver puede ser lento (red).
    /// </summary>
    private void SampleFreeSpace()
    {
        List<Target> targets;
        lock (host.Sync)
        {
            var now = clock.UtcNow;
            targets = [.. host.RegisteredTargets.Where(t => t.IsConnected && !t.Work.FreeSampling
                && (now - t.Work.LastFreeUtc >= timings.FreeSpaceInterval || (t.Work.FreeStale && t.Work.IsQuiet)))];
            foreach (var t in targets)
            {
                t.Work.FreeSampling = true;
                t.Work.LastFreeUtc = now;
            }
        }
        if (targets.Count == 0) return;
        background.Track(Task.Run(() =>
        {
            foreach (var target in targets)
            {
                try
                {
                    // Lo escrito antes de preguntar: lo que se escriba mientras tanto ya no cuenta dos veces.
                    var written = target.Speed.Written;
                    long? free;
                    try { free = target.Driver.FreeSpace(); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { free = null; }
                    lock (host.Sync)
                    {
                        if (target.Work.IsQuiet)
                        {
                            // Quieto el libre es fiable: vale tal cual y la muestra deja de estar vieja.
                            target.Work.NoteFree(free, written);
                            target.Work.FreeStale = false;
                        }
                        else
                        {
                            // Escribiendo solo cuenta si sube: un borrado real. Así no baja por la caché.
                            target.Work.NoteFreeIfGrew(free, written);
                        }
                    }
                    // Con más sitio que antes (se borró desde fuera, o el disco tardó en soltar lo
                    // borrado), lo de «No caben» puede entrar ya.
                    if (free is long known) host.FreeSampled(target, known);
                }
                finally
                {
                    lock (host.Sync) target.Work.FreeSampling = false;
                }
            }
        }));
    }

    private void MaintainMemory()
    {
        var inUse = memory.InUse();
        if (inUse > 0)
        {
            _idleSince = clock.UtcNow;
            // Mientras hay trabajo: si el pool guarda más de lo que se usa (porque un destino ya
            // terminó), se devuelve al sistema aunque otro siga copiando. No se espera a que el
            // engine entero quede ocioso: con un disco aún copiando, eso no llega nunca.
            if (clock.UtcNow - _lastMaintenanceUtc >= timings.MaintenanceInterval)
            {
                _lastMaintenanceUtc = clock.UtcNow;
                memory.Maintain(inUse);
            }
        }
        else if (clock.UtcNow - _idleSince > IdleRelease && memory.ReleaseIdle())
        {
            BlockPool.ReleaseToSystem();
        }
    }

    /// <summary>Bajo el candado del núcleo: velocidad del destino y, si no avanza, sonda de atasco.</summary>
    private void UpdateTarget(Target target)
    {
        var speed = target.Speed;
        speed.Update(options.TelemetryInterval,
            writing: target.Work.Running.Count > 0,
            paused: !target.CanWork,
            idle: target.Work.Running.Count == 0 && target.Work.Deliveries.FilesDone == target.Work.Deliveries.FilesTotal,
            window: options.SpeedWindow);
        // Una escritura que no avanza: ¿sigue ahí el dispositivo? Si no, se corta.
        if (target.CanWork && !speed.Probing && target.Work.Running.Any(r => r.Writing)
            && clock.UtcNow - speed.LastProgressUtc > timings.StallProbeAfter)
        {
            speed.Probing = true;
            background.Track(ProbeStalledAsync(target));
        }
    }

    /// <summary>Un destino lleva rato sin escribir: si su dispositivo no responde, se da por desconectado. Nunca lanza.</summary>
    private async Task ProbeStalledAsync(Target target)
    {
        try
        {
            var responds = await ReconnectMonitor.RespondsAsync(target).ConfigureAwait(false);
            lock (host.Sync)
            {
                target.Speed.LastProgressUtc = clock.UtcNow;
                if (!responds) host.MarkDisconnected(target);
            }
        }
        finally
        {
            lock (host.Sync) target.Speed.Probing = false;
        }
    }
}
