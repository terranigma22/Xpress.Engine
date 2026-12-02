using Xpress.Copy.Internal;

namespace Xpress.Copy;

/// <summary>
/// Motor de copia multi-destino. No sabe nada de dispositivos: recibe rutas y copia exactamente
/// como se le configura. Todo tiene valores por defecto.
/// </summary>
public sealed class CopyEngine : IAsyncDisposable
{
    private readonly CancellationTokenSource _shutdown = new();
    private readonly EventHub _hub = new();
    private readonly List<Target> _targets = [];
    private readonly Dictionary<Source, SharedReader> _readers = [];
    private readonly Dictionary<long, Transfer> _transfers = [];
    private readonly Task _telemetry;
    private long _transferIds;
    private long _jobIds;
    private int _targetIds;

    private CopyEngine(EngineOptions options)
    {
        if (options.SharedRam <= 0) throw new ArgumentException("SharedRam debe ser mayor que 0.", nameof(options));
        if (options.KeepFreeRam < 0) throw new ArgumentException("KeepFreeRam no puede ser negativo.", nameof(options));
        if (options.TelemetryInterval <= TimeSpan.Zero) throw new ArgumentException("TelemetryInterval debe ser positivo.", nameof(options));

        Options = options;
        SharedBudget = new RamBudget(options.SharedRam);
        _telemetry = RunTelemetryAsync(_shutdown.Token);
    }

    /// <summary>Crea un engine. Sin argumentos, usa los valores por defecto.</summary>
    public static CopyEngine Create(EngineOptions? options = null) => new(options ?? new EngineOptions());

    public EngineOptions Options { get; }

    /// <summary>
    /// Eventos del engine. Cada enumeración es un suscriptor nuevo que recibe los eventos desde
    /// que empieza a enumerar: suscríbete antes de copiar.
    /// </summary>
    public IAsyncEnumerable<CopyEvent> Events => _hub.Subscribe(_shutdown.Token);

    public IAsyncEnumerable<CopyEvent> SubscribeEvents(CancellationToken ct = default) => _hub.Subscribe(ct);

    public IReadOnlyList<Target> Targets
    {
        get { lock (Sync) return [.. _targets]; }
    }

    /// <summary>
    /// Registra un destino. Si ya existe uno con la misma raíz, lo devuelve (la configuración debe
    /// coincidir o no indicarse).
    /// </summary>
    public Target AddTarget(string root, TargetConfig? config = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (full.Length == 0 || full.EndsWith(':')) full = Path.GetFullPath(root);
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException($"No existe el destino '{root}'.");

        lock (Sync)
        {
            var existing = _targets.FirstOrDefault(t => PathEquals(t.Root, full));
            if (existing is not null)
            {
                if (config is not null && config != existing.Config)
                    throw new InvalidOperationException($"El destino '{full}' ya existe con otra configuración.");
                return existing;
            }

            config ??= new TargetConfig();
            Validate(config);
            var target = new Target(this, ++_targetIds, full, config);
            if (target.IsIsolated)
            {
                target.Isolated = new IsolatedWorker(this, target);
                target.Isolated.Start(_shutdown.Token);
            }
            _targets.Add(target);
            return target;
        }
    }

    /// <summary>Copia un origen a varios destinos con todo por defecto.</summary>
    public CopyJob Copy(string source, IEnumerable<string> to, CopyOptions? options = null) =>
        Copy(Source.Paths(source), to.Select(root => AddTarget(root)), options);

    /// <summary>Copia un origen a varios destinos ya registrados.</summary>
    public CopyJob Copy(Source source, IEnumerable<Target> to, CopyOptions? options = null)
    {
        var targets = to.Distinct().ToList();
        if (targets.Count == 0) throw new ArgumentException("Hace falta al menos un destino.", nameof(to));
        if (targets.Any(t => !_targets.Contains(t)))
            throw new ArgumentException("Todos los destinos deben estar registrados en este engine.", nameof(to));
        options ??= new CopyOptions();
        if (options.Retries < 0) throw new ArgumentException("Retries no puede ser negativo.", nameof(options));

        var job = new CopyJob(this, Interlocked.Increment(ref _jobIds), targets, options);
        AddToJob(job, source);
        return job;
    }

    /// <summary>Foto del estado actual, para pintar una interfaz.</summary>
    public EngineSnapshot GetSnapshot()
    {
        lock (Sync)
        {
            var targets = _targets.Select(t =>
            {
                var done = t.CompletedBytes + t.RunningBytes;
                var remaining = Math.Max(0, t.TotalBytes - done);
                // La ETA sale de la media, no de la instantánea: así no salta con la caché del sistema.
                TimeSpan? eta = t.AverageSpeed > 1 && remaining > 0 ? TimeSpan.FromSeconds(remaining / t.AverageSpeed) : null;
                return new TargetSnapshot(t.Id, t.Root, t.IsIsolated, t.IsPaused, t.Priority,
                    done, t.TotalBytes, t.FilesDone, t.FilesTotal, t.FilesFailed, t.FilesSkipped,
                    t.AverageSpeed, t.CurrentSpeed, eta,
                    [.. t.Running.Select(r => new RunningFile(r.Id, r.File.RelativePath, r.BytesWritten, r.File.Length))]);
            }).ToList();
            return new EngineSnapshot(targets, SharedBudget.InUse, SharedBudget.Capacity);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_shutdown.IsCancellationRequested) return;
        await _shutdown.CancelAsync().ConfigureAwait(false);

        List<Task> loops;
        lock (Sync)
        {
            loops = [_telemetry, .. _readers.Values.Select(r => r.Loop),
                .. _targets.Where(t => t.Isolated is not null).Select(t => t.Isolated!.Loop)];
        }
        try { await Task.WhenAll(loops).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* cierre normal */ }
        _hub.Complete();
        _shutdown.Dispose();
    }

    // ───────────────────────── interno ─────────────────────────

    /// <summary>Protege colas, estados de transferencia y estadísticas de destinos.</summary>
    internal Lock Sync { get; } = new();

    internal RamBudget SharedBudget { get; }

    internal void AddToJob(CopyJob job, Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (job.Completion.IsCompleted)
            throw new InvalidOperationException("El trabajo ya terminó: crea uno nuevo.");
        if (source.Chunk <= 0 || source.Chunk > int.MaxValue / 2)
            throw new ArgumentException("Source.Chunk está fuera de rango.", nameof(source));
        if (job.Targets.Any(t => !t.IsIsolated) && source.Chunk > Options.SharedRam)
            throw new ArgumentException(
                $"El trozo del origen ({source.Chunk} bytes) no cabe en SharedRam ({Options.SharedRam} bytes).", nameof(source));

        var files = Planner.Expand(source, job.Options.Structure);

        lock (Sync)
        {
            foreach (var target in job.Targets)
            {
                var free = Planner.FreeSpace(target.Root);
                var reserved = target.TotalBytes - target.CompletedBytes;
                var destinations = new HashSet<string>(OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

                foreach (var file in files)
                {
                    var destination = Path.Combine(target.Root, file.RelativePath);
                    var t = new Transfer(Interlocked.Increment(ref _transferIds), job, target, source, file, destination);
                    job.Transfers.Add(t);
                    _transfers[t.Id] = t;

                    if (!destinations.Add(destination))
                        Skip(t, "Ya hay otro fichero con ese nombre en este trabajo.");
                    else if (job.Options.SkipIdentical && Planner.IsIdentical(file, destination, job.Options.IdenticalTolerance))
                        Skip(t, "Ya está en el destino.");
                    else if (free is long available && reserved + file.Length > available)
                        FailForGood(t, "No hay espacio suficiente en el destino.", countAsOpen: false);
                    else
                    {
                        reserved += file.Length;
                        target.TotalBytes += file.Length;
                        target.FilesTotal++;
                        job.Open++;
                        Enqueue(t);
                    }
                }
            }
            job.TryFinish(_hub);
        }
        Kick();
    }

    internal void Kick()
    {
        lock (Sync)
        {
            foreach (var reader in _readers.Values) reader.Kick();
            foreach (var target in _targets) target.Isolated?.Kick();
        }
    }

    internal void MarkRunning(Transfer t)
    {
        lock (Sync)
        {
            t.State = TransferState.Running;
            t.Target.Running.Add(t);
        }
    }

    internal void OnStarted(Transfer t) => _hub.Publish(new FileStarted(t.Info));

    internal void OnProgress(Transfer t, int bytes)
    {
        t.AddBytes(bytes);
        t.Target.AddRunningBytes(bytes);
        t.Target.AddWritten(bytes);
    }

    internal void OnCompleted(Transfer t)
    {
        lock (Sync)
        {
            LeaveRunning(t);
            t.State = TransferState.Completed;
            t.Target.CompletedBytes += t.File.Length;
            t.Target.FilesDone++;
            t.Job.Open--;
            _hub.Publish(new FileCompleted(t.Info));
            t.Job.TryFinish(_hub);
        }
    }

    internal void OnCancelled(Transfer t)
    {
        lock (Sync)
        {
            if (t.IsTerminal) return;
            if (t.State == TransferState.Running) LeaveRunning(t);
            t.State = TransferState.Cancelled;
            t.Target.TotalBytes -= t.File.Length;
            t.Target.FilesTotal--;
            t.Job.Open--;
            _hub.Publish(new FileCancelled(t.Info));
            t.Job.TryFinish(_hub);
        }
    }

    /// <summary>Un destino compartido pausado se soltó: vuelve a la cola y se copiará entero.</summary>
    internal void Requeue(Transfer t, string reason)
    {
        lock (Sync)
        {
            if (t.Cts.IsCancellationRequested) { OnCancelled(t); return; }
            LeaveRunning(t);
            t.State = TransferState.Pending;
            Enqueue(t);
            _hub.Publish(new FileRequeued(t.Info, reason));
        }
        Kick();
    }

    /// <summary>Falló un intento: se reintenta entero o, agotados los reintentos, falla.</summary>
    internal void OnAttemptFailed(Transfer t, Exception error)
    {
        var retry = false;
        lock (Sync)
        {
            if (t.IsTerminal) return;
            if (t.Cts.IsCancellationRequested) { OnCancelled(t); return; }
            if (t.State == TransferState.Running) LeaveRunning(t);
            t.Attempts++;

            if (t.Attempts <= t.Job.Options.Retries)
            {
                t.State = TransferState.Pending;
                Enqueue(t);
                _hub.Publish(new FileRetrying(t.Info, t.Attempts, error.Message));
                retry = true;
            }
            else
            {
                t.Target.TotalBytes -= t.File.Length;
                t.Target.FilesTotal--;
                FailForGood(t, error.Message, countAsOpen: true);
            }
        }
        if (retry) Kick();
    }

    internal void CancelTransfer(long transferId)
    {
        lock (Sync)
        {
            if (!_transfers.TryGetValue(transferId, out var t) || t.IsTerminal) return;
            t.Cts.Cancel();
            if (t.State == TransferState.Pending)
            {
                if (t.Target.IsIsolated) t.Target.Isolated!.Pending.Remove(t);
                else _readers[t.Source].Pending.Remove(t);
                OnCancelled(t);
            }
            // Si está en curso, su lector o escritor lo detiene y llama a OnCancelled.
        }
    }

    internal void CancelJob(CopyJob job)
    {
        lock (Sync)
        {
            foreach (var t in job.Transfers.ToList()) CancelTransfer(t.Id);
        }
    }

    /// <summary>
    /// Si el sistema tiene menos RAM libre que <see cref="EngineOptions.KeepFreeRam"/> y el engine
    /// está ocupando memoria, espera a que se libere. Única espera por sondeo, a propósito.
    /// </summary>
    internal async Task WaitForFreeRamAsync(CancellationToken ct)
    {
        var probe = Options.MemoryProbe;
        if (probe is null || Options.KeepFreeRam == 0) return;
        while (probe.AvailableBytes() is long available && available < Options.KeepFreeRam && EngineRamInUse() > 0)
            await Task.Delay(250, ct).ConfigureAwait(false);
    }

    private long EngineRamInUse()
    {
        lock (Sync)
            return SharedBudget.InUse + _targets.Sum(t => t.Isolated?.Budget.InUse ?? 0);
    }

    private void Enqueue(Transfer t)
    {
        if (t.Target.IsIsolated)
        {
            t.Target.Isolated!.Pending.Add(t);
            return;
        }
        if (!_readers.TryGetValue(t.Source, out var reader))
        {
            reader = new SharedReader(this, t.Source);
            _readers[t.Source] = reader;
            reader.Start(_shutdown.Token);
        }
        reader.Pending.Add(t);
    }

    private void LeaveRunning(Transfer t)
    {
        t.Target.Running.Remove(t);
        t.Target.AddRunningBytes(-t.ResetBytes());
    }

    private void Skip(Transfer t, string reason)
    {
        t.State = TransferState.Skipped;
        t.Target.FilesSkipped++;
        _hub.Publish(new FileSkipped(t.Info, reason));
    }

    private void FailForGood(Transfer t, string reason, bool countAsOpen)
    {
        t.State = TransferState.Failed;
        t.Target.FilesFailed++;
        if (countAsOpen) t.Job.Open--;
        _hub.Publish(new FileFailed(t.Info, reason));
        t.Job.TryFinish(_hub);
    }

    private static void Validate(TargetConfig config)
    {
        switch (config.Read)
        {
            case SharedRead shared when shared.MaxLag <= 0:
                throw new ArgumentException("Read.Shared: MaxLag debe ser mayor que 0.");
            case IsolatedRead isolated when isolated.Chunk <= 0 || isolated.Chunk > int.MaxValue / 2:
                throw new ArgumentException("Read.Isolated: el trozo está fuera de rango.");
            case IsolatedRead isolated when isolated.Chunk > isolated.MaxRam:
                throw new ArgumentException("Read.Isolated: el trozo no cabe en su MaxRam.");
            case null:
                throw new ArgumentException("TargetConfig.Read es obligatorio.");
        }
    }

    private static bool PathEquals(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private async Task RunTelemetryAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Options.TelemetryInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                lock (Sync)
                {
                    foreach (var target in _targets)
                        target.UpdateSpeed(Options.TelemetryInterval,
                            writing: target.Running.Count > 0,
                            paused: target.IsPaused,
                            idle: target.Running.Count == 0 && target.FilesDone == target.FilesTotal);
                }
            }
        }
        catch (OperationCanceledException) { /* cierre normal */ }
    }
}
