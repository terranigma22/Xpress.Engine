namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Vigila los dispositivos: los sondea con plazo, da por desconectado al que desaparece y reengancha
/// el que vuelve solo si hay certeza (su marca, o identidad y ficheros ya completados). Su candado
/// solo guarda las esperas de las sondas colgadas; nunca se coge junto al del núcleo.
/// </summary>
internal sealed class ReconnectMonitor(IReconnectHost host, HealthMonitor health, IClock clock, EngineTimings timings)
{
    private enum ProbeResult { Alive, Dead, Unknown }

    // Plazo de la sonda de «¿responde?» tras un error de escritura o un atasco.
    private static readonly TimeSpan RespondsTimeout = TimeSpan.FromSeconds(3);

    private readonly Lock _sync = new();
    // Destinos cuya sonda se colgó: no se vuelven a sondear hasta que pase este tiempo.
    private readonly Dictionary<Target, DateTime> _backoff = [];
    private int _ticks;

    /// <summary>Ticks de reconexión completados (prueba que una sonda colgada no para el bucle).</summary>
    public int Ticks => Volatile.Read(ref _ticks);

    /// <summary>
    /// Mientras haya destinos desconectados, mira cada segundo si su ruta volvió. Solo se reengancha
    /// si tiene su marca (o, si nunca pudo tener marca, si están sus ficheros): otra memoria pudo
    /// coger la misma letra.
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                // Un fallo (o una ruta muerta) no puede parar la reconexión de los demás.
                try
                {
                    await TickAsync(ct).ConfigureAwait(false);
                    health.Clear("reconexión");
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    health.Fault("reconexión", e);
                }
            }
        }
        catch (OperationCanceledException) { /* cierre normal */ }
    }

    /// <summary>
    /// Un tick: sondea los dispositivos con plazo (una ruta muerta se abandona, no bloquea), marca
    /// desconectados y reengancha los que volvieron con su marca.
    /// </summary>
    private async Task TickAsync(CancellationToken ct)
    {
        List<Target> all;
        var now = clock.UtcNow;
        lock (host.Sync) all = [.. host.RegisteredTargets];

        var probes = new List<Task<(Target Target, ProbeResult Result)>>(all.Count);
        foreach (var target in all)
        {
            bool blocked;
            lock (_sync) blocked = _backoff.TryGetValue(target, out var until) && until > now;
            probes.Add(blocked
                ? Task.FromResult((target, ProbeResult.Unknown))
                : ProbeTargetAsync(target, ct));
        }
        var results = await Task.WhenAll(probes).ConfigureAwait(false);

        var alive = new HashSet<Target>();
        List<Target> reconnected = [];
        foreach (var (target, result) in results)
        {
            lock (host.Sync)
            {
                if (!host.RegisteredTargets.Contains(target)) continue;
                if (result == ProbeResult.Alive)
                {
                    alive.Add(target);
                    if (!target.IsConnected) reconnected.Add(target);
                }
                else if (result == ProbeResult.Dead && target.IsConnected)
                {
                    // La raíz ya no está: se da por desconectado y su E/S se corta. El resto sigue.
                    host.MarkDisconnected(target);
                }
                // Unknown (la sonda tardó): un dispositivo lento o saturado no es uno desconectado.
                // Se deja como está; si su escritura de verdad se colgó, lo corta la sonda de atasco.
            }
        }

        try { host.WatchDevices(alive); }
        catch (Exception e) when (e is not OperationCanceledException) { health.Fault("watcher", e); }

        foreach (var target in reconnected) await TryReattachAsync(target, ct).ConfigureAwait(false);

        Interlocked.Increment(ref _ticks);
    }

    /// <summary>Un destino desconectado cuya ruta responde: se reengancha solo si es el mismo dispositivo.</summary>
    private async Task TryReattachAsync(Target target, CancellationToken ct)
    {
        var driver = target.Driver;
        var (markerOk, marker) = await ProbeValueAsync(driver.ReadMarker, ct).ConfigureAwait(false);
        if (!markerOk) return;

        var hadMarker = target.Config.SessionMarker && !target.Marker.Failed;
        var same = marker == target.SessionId;
        if (!same)
        {
            if (marker is not null || hadMarker) return;
            var (evidenceOk, evidence) = await ProbeValueAsync(() => HasEvidence(target, driver), ct).ConfigureAwait(false);
            same = evidenceOk && evidence;
        }
        if (!same) return;

        lock (host.Sync)
        {
            if (target.IsConnected || !host.RegisteredTargets.Contains(target)) return;
            host.Reattach(target, driver, marker is null ? "ruta" : "marca");
        }
        host.AfterReattach(target);
    }

    /// <summary>
    /// Prueba sobre el propio dispositivo: algún fichero que esta sesión ya completó está en la
    /// nueva ruta con el mismo tamaño. Sin ficheros completados no hay prueba (no se reengancha solo).
    /// Se pregunta al driver en lote.
    /// </summary>
    public static bool HasEvidence(Target target, ITargetDriver driver)
    {
        var sample = target.Work.Deliveries.Sample.ToList();
        if (sample.Count == 0) return false;
        var stats = driver.Stat([.. sample.Select(c => PartFiles.Normalize(c.Relative))]);
        for (var i = 0; i < sample.Count; i++)
            if (stats[i] is { } stat && stat.Length == sample[i].Length) return true;
        return false;
    }

    /// <summary>Si el dispositivo de un destino responde, con plazo: si tarda, se da por que no.</summary>
    public static async Task<bool> RespondsAsync(Target target)
    {
        var probe = Task.Run(target.Responds);
        try { return await probe.WaitAsync(RespondsTimeout).ConfigureAwait(false); }
        catch (TimeoutException) { return false; }
    }

    // ───────── sondas con plazo ─────────

    /// <summary>Sondea un destino con plazo y recuerda un tiempo de espera si quedó colgado.</summary>
    private async Task<(Target Target, ProbeResult Result)> ProbeTargetAsync(Target target, CancellationToken ct)
    {
        var result = await ProbeAsync(() => target.RootExists, ct).ConfigureAwait(false);
        lock (_sync)
        {
            if (result == ProbeResult.Unknown) _backoff[target] = clock.UtcNow + timings.ProbeBackoff;
            else _backoff.Remove(target);
        }
        return (target, result);
    }

    /// <summary>
    /// Comprueba una condición del dispositivo fuera del bucle de fondo y con plazo. Una ruta muerta
    /// no bloquea al engine: se abandona la sonda y se cuarentena.
    /// </summary>
    private async Task<ProbeResult> ProbeAsync(Func<bool> probe, CancellationToken ct)
    {
        var task = Task.Run(probe, CancellationToken.None);
        try
        {
            return await task.WaitAsync(timings.ProbeTimeout, ct).ConfigureAwait(false) ? ProbeResult.Alive : ProbeResult.Dead;
        }
        catch (TimeoutException)
        {
            health.Observe(task, "sonda de dispositivo");
            return ProbeResult.Unknown;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return ProbeResult.Dead;
        }
    }

    /// <summary>Sonda que devuelve un valor (por ejemplo, la marca de sesión) con plazo.</summary>
    private async Task<(bool Ok, T? Value)> ProbeValueAsync<T>(Func<T> probe, CancellationToken ct)
    {
        var task = Task.Run(probe, CancellationToken.None);
        try
        {
            return (true, await task.WaitAsync(timings.ProbeTimeout, ct).ConfigureAwait(false));
        }
        catch (TimeoutException)
        {
            health.Observe(task, "sonda de dispositivo");
            return (false, default);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (false, default);
        }
    }
}
