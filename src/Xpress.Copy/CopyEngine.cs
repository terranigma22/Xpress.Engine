using System.Threading.Channels;
using Xpress.Copy.Internal;

namespace Xpress.Copy;

/// <summary>
/// Motor de copia multi-destino. Se le tiran ficheros sin detenerse: todo se encola y el engine
/// reparte el trabajo. Crea un lector temporal por cada volumen de origen mientras haya algo que
/// leer de él, y escritores temporales para los destinos. No sabe nada de dispositivos.
/// </summary>
public sealed class CopyEngine : IAsyncDisposable
{
    private readonly CancellationTokenSource _shutdown = new();
    private readonly EventHub _hub = new();
    private readonly List<Target> _targets = [];
    // Lectores vivos, uno por volumen de origen. Nacen con el primer fichero y mueren al quedarse sin trabajo.
    private readonly Dictionary<string, SharedReader> _readers = new(Planner.PathComparer);
    private readonly List<Task> _finishedLoops = [];
    // Transferencias no terminadas, por id (para cancelar). Las terminadas se quitan.
    private readonly Dictionary<long, Transfer> _transfers = [];
    // Destinos con una transferencia no terminada: nunca dos copias hacia el mismo fichero.
    private readonly Dictionary<string, Transfer> _activeDestinations = new(Planner.PathComparer);
    // Peticiones de copia: se planifican en segundo plano, en orden de llegada.
    private readonly Channel<PlanRequest> _plans = Channel.CreateUnbounded<PlanRequest>(new() { SingleReader = true });
    private readonly Dictionary<string, int> _activeReads = new(Planner.PathComparer);
    private readonly Dictionary<string, int> _maxReads = new(Planner.PathComparer);
    private readonly Task _telemetry;
    private readonly Task _planner;
    private long _transferIds;
    private long _jobIds;
    private int _targetIds;

    private CopyEngine(EngineOptions options)
    {
        if (options.SharedRam <= 0) throw new ArgumentException("SharedRam debe ser mayor que 0.", nameof(options));
        if (options.SharedChunk <= 0 || options.SharedChunk > int.MaxValue / 2)
            throw new ArgumentException("SharedChunk está fuera de rango.", nameof(options));
        if (options.SharedChunk > options.SharedRam)
            throw new ArgumentException(
                $"El trozo compartido ({options.SharedChunk} bytes) no cabe en SharedRam ({options.SharedRam} bytes).", nameof(options));
        if (options.KeepFreeRam < 0) throw new ArgumentException("KeepFreeRam no puede ser negativo.", nameof(options));
        if (options.TelemetryInterval <= TimeSpan.Zero) throw new ArgumentException("TelemetryInterval debe ser positivo.", nameof(options));

        Options = options;
        SharedBudget = new RamBudget(options.SharedRam);
        _telemetry = RunTelemetryAsync(_shutdown.Token);
        _planner = RunPlannerAsync(_shutdown.Token);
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
            var existing = _targets.FirstOrDefault(t => Planner.PathComparer.Equals(t.Root, full));
            if (existing is not null)
            {
                if (config is not null && config != existing.Config)
                    throw new InvalidOperationException($"El destino '{full}' ya existe con otra configuración.");
                return existing;
            }

            config ??= new TargetConfig();
            Validate(config);
            var target = new Target(this, ++_targetIds, full, config);
            _targets.Add(target);
            return target;
        }
    }

    /// <summary>Copia una carpeta o un fichero a varios destinos, con todo por defecto. Vuelve al instante.</summary>
    public CopyJob Copy(string path, IEnumerable<string> to, CopyOptions? options = null) =>
        Copy([path], to.Select(root => AddTarget(root)), options);

    /// <summary>
    /// Encola rutas (carpetas o ficheros, de uno o varios orígenes) hacia destinos ya registrados.
    /// Vuelve al instante: el recorrido de carpetas se hace en segundo plano, en orden de llegada.
    /// </summary>
    public CopyJob Copy(IEnumerable<string> paths, IEnumerable<Target> to, CopyOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var targets = to.Distinct().ToList();
        if (targets.Count == 0) throw new ArgumentException("Hace falta al menos un destino.", nameof(to));
        lock (Sync)
        {
            if (targets.Any(t => !_targets.Contains(t)))
                throw new ArgumentException("Todos los destinos deben estar registrados en este engine.", nameof(to));
        }
        options ??= new CopyOptions();
        if (options.Retries < 0) throw new ArgumentException("Retries no puede ser negativo.", nameof(options));
        if (options.RetryDelays is null || options.RetryDelays.Any(d => d < TimeSpan.Zero))
            throw new ArgumentException("RetryDelays no puede tener valores negativos.", nameof(options));

        var job = new CopyJob(this, Interlocked.Increment(ref _jobIds), targets, options);
        Enqueue(job, paths);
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
            return new EngineSnapshot(targets, SharedBudget.InUse, SharedBudget.Capacity, [.. _readers.Keys]);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_shutdown.IsCancellationRequested) return;
        await _shutdown.CancelAsync().ConfigureAwait(false);
        _plans.Writer.TryComplete();

        try { await _planner.ConfigureAwait(false); }
        catch (OperationCanceledException) { /* cierre normal */ }

        // Lo que no llegó a planificarse se da por cerrado: ningún trabajo se queda esperando.
        while (_plans.Reader.TryRead(out var pending)) PlanDropped(pending.Job);

        // Lectores y escritores salen solos al ver el cierre; se espera hasta que no quede ninguno.
        while (true)
        {
            List<Task> loops;
            lock (Sync)
            {
                loops = [.. _readers.Values.Select(r => r.Loop),
                    .. _targets.Where(t => t.Isolated is not null).Select(t => t.Isolated!.Loop),
                    .. _finishedLoops];
                _finishedLoops.Clear();
            }
            if (loops.Count == 0) break;
            try { await Task.WhenAll(loops).ConfigureAwait(false); }
            catch (OperationCanceledException) { /* cierre normal */ }
        }

        try { await _telemetry.ConfigureAwait(false); }
        catch (OperationCanceledException) { /* cierre normal */ }

        // Lo que quedó en cola o esperando un reintento se cierra como cancelado.
        lock (Sync)
        {
            foreach (var t in _transfers.Values.ToList()) OnCancelled(t);
        }
        _hub.Complete();
        _shutdown.Dispose();
    }

    // ───────────────────────── interno ─────────────────────────

    /// <summary>Protege colas, estados de transferencia y estadísticas de destinos.</summary>
    internal Lock Sync { get; } = new();

    internal RamBudget SharedBudget { get; }

    private sealed record PlanRequest(CopyJob Job, IReadOnlyList<string> Paths);

    /// <summary>Encola una petición para planificarla en segundo plano. No bloquea.</summary>
    internal void Enqueue(CopyJob job, IEnumerable<string> paths)
    {
        var list = paths.ToList();
        lock (Sync)
        {
            if (job.IsFinished)
                throw new InvalidOperationException("El trabajo ya terminó: crea uno nuevo.");
            if (_shutdown.IsCancellationRequested)
                throw new ObjectDisposedException(nameof(CopyEngine));
            job.BeginPlan();
        }
        if (!_plans.Writer.TryWrite(new PlanRequest(job, list)))
            PlanDropped(job);
    }

    private async Task RunPlannerAsync(CancellationToken ct)
    {
        await Task.Yield();
        try
        {
            await foreach (var request in _plans.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                Plan(request);
        }
        catch (OperationCanceledException) { /* cierre normal */ }
    }

    /// <summary>Recorre las rutas, crea las transferencias y las reparte a lectores y escritores.</summary>
    private void Plan(PlanRequest request)
    {
        var job = request.Job;
        var files = new List<SourceFile>();
        var failures = new List<(string Path, string Reason)>();
        foreach (var path in request.Paths)
        {
            try { files.AddRange(Planner.Expand([path], job.Options.Structure)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                failures.Add((path, e is FileNotFoundException or DirectoryNotFoundException
                    ? "No existe el origen." : e.Message));
            }
        }
        files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));
        var mounts = VolumeOf is null ? Volumes.Mounts() : [];

        lock (Sync)
        {
            foreach (var (path, reason) in failures)
            {
                job.PlanFailures++;
                _hub.Publish(new ItemFailed(job.Id, path, reason));
            }

            foreach (var target in job.Targets)
            {
                var free = Planner.FreeSpace(target.Root);
                var reserved = target.TotalBytes - target.CompletedBytes;

                foreach (var file in files)
                {
                    var destination = Path.GetFullPath(Path.Combine(target.Root, file.RelativePath));
                    var volume = VolumeOf?.Invoke(file.FullPath) ?? Volumes.Of(file.FullPath, mounts);
                    var t = new Transfer(Interlocked.Increment(ref _transferIds), job, target, volume, file, destination);
                    job.Transfers.Add(t);

                    if (Planner.PathComparer.Equals(destination, file.FullPath))
                        Skip(t, "Origen y destino son el mismo fichero.");
                    else if (_activeDestinations.ContainsKey(destination))
                        Skip(t, "Ya está en cola hacia este destino.");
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
                        _transfers[t.Id] = t;
                        _activeDestinations[destination] = t;
                        Enqueue(t);
                    }
                }
            }
            job.EndPlan();
            job.TryFinish(_hub);
        }
        Kick();
    }

    private void PlanDropped(CopyJob job)
    {
        lock (Sync)
        {
            job.EndPlan();
            job.TryFinish(_hub);
        }
    }

    internal void Kick()
    {
        // Se despierta fuera del candado (ver la regla en PauseGate).
        List<Action> kicks;
        lock (Sync)
        {
            kicks = [.. _readers.Values.Select(r => (Action)r.Kick),
                .. _targets.Where(t => t.Isolated is not null).Select(t => (Action)t.Isolated!.Kick)];
        }
        foreach (var kick in kicks) kick();
    }

    internal void MarkRunning(Transfer t)
    {
        lock (Sync)
        {
            t.State = TransferState.Running;
            t.Target.Running.Add(t);
        }
    }

    internal void OnStarted(Transfer t)
    {
        TestOnStarted?.Invoke(t.Info);
        _hub.Publish(new FileStarted(t.Info));
    }

    /// <summary>
    /// Vuelve a leer tamaño y fecha del origen al empezar un intento, y ajusta los totales del
    /// destino si cambió desde que se planificó. Devuelve la foto que se va a copiar.
    /// </summary>
    internal SourceFile RefreshSource(Transfer t)
    {
        var fresh = Planner.Refresh(t.File);
        lock (Sync)
        {
            t.Target.TotalBytes += fresh.Length - t.File.Length;
            t.File = fresh;
        }
        return fresh;
    }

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
            Forget(t);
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
            if (t.Queued) Dequeue(t);
            t.State = TransferState.Cancelled;
            t.Target.TotalBytes -= t.File.Length;
            t.Target.FilesTotal--;
            t.Job.Open--;
            Forget(t);
            _hub.Publish(new FileCancelled(t.Info));
            t.Job.TryFinish(_hub);
        }
    }

    /// <summary>Un destino compartido pausado se soltó: vuelve a la cola y se copiará entero.</summary>
    internal void Requeue(Transfer t, string reason)
    {
        lock (Sync)
        {
            if (t.IsTerminal) return;
            if (t.IsCancelled) { OnCancelled(t); return; }
            LeaveRunning(t);
            t.State = TransferState.Pending;
            Enqueue(t);
            _hub.Publish(new FileRequeued(t.Info, reason));
        }
        Kick();
    }

    /// <summary>
    /// Falló un intento. Si el error es definitivo (disco lleno, fichero demasiado grande...) falla
    /// ya. Si no, se reintenta entero tras una espera; agotados los reintentos, falla.
    /// </summary>
    internal void OnAttemptFailed(Transfer t, Exception error)
    {
        lock (Sync)
        {
            if (t.IsTerminal) return;
            if (t.IsCancelled) { OnCancelled(t); return; }
            if (t.State == TransferState.Running) LeaveRunning(t);
            t.Attempts++;

            var permanent = Errors.Permanent(error);
            if (permanent is null && t.Attempts <= t.Job.Options.Retries)
            {
                t.State = TransferState.Pending;
                _hub.Publish(new FileRetrying(t.Info, t.Attempts, error.Message));
                var delays = t.Job.Options.RetryDelays;
                var delay = delays.Count == 0 ? TimeSpan.Zero : delays[Math.Min(t.Attempts, delays.Count) - 1];
                if (delay <= TimeSpan.Zero) Enqueue(t);
                else _ = RequeueAfterAsync(t, delay);
            }
            else
            {
                t.Target.TotalBytes -= t.File.Length;
                t.Target.FilesTotal--;
                FailForGood(t, permanent ?? error.Message, countAsOpen: true);
            }
        }
        Kick();
    }

    /// <summary>Vuelve a poner en cola un reintento tras su espera. Nunca lanza.</summary>
    private async Task RequeueAfterAsync(Transfer t, TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, _shutdown.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            OnCancelled(t);   // el engine se cierra
            return;
        }
        lock (Sync)
        {
            // Si se canceló mientras esperaba, OnCancelled ya lo cerró.
            if (t.State != TransferState.Pending || t.Queued) return;
            Enqueue(t);
        }
        Kick();
    }

    internal void CancelTransfer(long transferId) => CancelAll([transferId]);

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
                if (!_transfers.TryGetValue(id, out var t) || t.IsTerminal) continue;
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
            return SharedBudget.InUse + _targets.Sum(t => t.IsolatedBudget?.InUse ?? 0);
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
            var worker = t.Target.Isolated;
            if (worker is null)
            {
                worker = new IsolatedWorker(this, t.Target);
                t.Target.Isolated = worker;
                worker.Start(_shutdown.Token);
            }
            worker.Pending.Add(t);
            return;
        }

        if (!_readers.TryGetValue(t.Volume, out var reader))
        {
            reader = new SharedReader(this, t.Volume);
            _readers[t.Volume] = reader;
            reader.Start(_shutdown.Token);
        }
        reader.Pending.Add(t);
    }

    /// <summary>Saca de su cola. Lo llama el lector al cogerla o el engine al cancelarla.</summary>
    internal void Dequeue(Transfer t)
    {
        if (!t.Queued) return;
        t.Queued = false;
        if (t.Target.IsIsolated) t.Target.Isolated?.Pending.Remove(t);
        else if (_readers.TryGetValue(t.Volume, out var reader)) reader.Pending.Remove(t);
    }

    /// <summary>
    /// Un lector se queda sin trabajo: desaparece. Se llama bajo <see cref="Sync"/> y solo si su
    /// cola está vacía, así que lo próximo que llegue de ese volumen crea un lector nuevo.
    /// </summary>
    internal void ReaderFinished(SharedReader reader)
    {
        if (_readers.TryGetValue(reader.Volume, out var current) && ReferenceEquals(current, reader))
        {
            _readers.Remove(reader.Volume);
            _finishedLoops.Add(reader.Loop);
        }
    }

    /// <summary>Un escritor aislado se queda sin trabajo: desaparece. Bajo <see cref="Sync"/>.</summary>
    internal void IsolatedFinished(Target target, IsolatedWorker worker)
    {
        if (ReferenceEquals(target.Isolated, worker))
        {
            target.Isolated = null;
            _finishedLoops.Add(worker.Loop);
        }
    }

    internal void ReadStarted(string volume)
    {
        lock (Sync)
        {
            var now = _activeReads.GetValueOrDefault(volume) + 1;
            _activeReads[volume] = now;
            if (now > _maxReads.GetValueOrDefault(volume)) _maxReads[volume] = now;
        }
    }

    internal void ReadEnded(string volume)
    {
        lock (Sync) _activeReads[volume] = _activeReads[volume] - 1;
    }

    /// <summary>Una transferencia terminó: libera su destino y deja de seguirla.</summary>
    private void Forget(Transfer t)
    {
        _transfers.Remove(t.Id);
        if (_activeDestinations.TryGetValue(t.DestinationPath, out var active) && ReferenceEquals(active, t))
            _activeDestinations.Remove(t.DestinationPath);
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
        Forget(t);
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

    // ── Solo para tests: ganchos y contadores internos ──

    /// <summary>Se llama de forma síncrona justo antes de empezar a copiar un fichero.</summary>
    internal Action<TransferInfo>? TestOnStarted { get; set; }

    /// <summary>Sustituye la detección de volumen (para simular varios discos en un test).</summary>
    internal Func<string, string>? VolumeOf { get; set; }

    internal int ActiveTransferCount { get { lock (Sync) return _transfers.Count; } }
    internal int ActiveDestinationCount { get { lock (Sync) return _activeDestinations.Count; } }
    internal int ActiveReaderCount { get { lock (Sync) return _readers.Count; } }
    internal int ActiveIsolatedWriterCount { get { lock (Sync) return _targets.Count(t => t.Isolated is not null); } }

    /// <summary>Máximo de lecturas simultáneas observado por volumen. Debe ser siempre 1.</summary>
    internal IReadOnlyDictionary<string, int> MaxReadsByVolume
    {
        get { lock (Sync) return new Dictionary<string, int>(_maxReads, Planner.PathComparer); }
    }

    /// <summary>Volcado del estado interno, para diagnosticar un test que no termina.</summary>
    internal string DebugState()
    {
        lock (Sync)
        {
            var lines = new List<string> { $"SharedRam en uso: {SharedBudget.InUse}/{SharedBudget.Capacity}" };
            lines.AddRange(_targets.Select(t =>
                $"Destino {t.Id} pausado={t.IsPaused} aislado={t.IsIsolated} running={t.Running.Count} " +
                $"hechos={t.FilesDone}/{t.FilesTotal} ram={(t.IsolatedBudget?.InUse ?? 0)} " +
                $"escritor={(t.Isolated is null ? "no" : $"cola {t.Isolated.Pending.Count}")}"));
            lines.AddRange(_readers.Values.Select(r => $"Lector {r.Volume} cola={r.Pending.Count} {r.DebugState}"));
            lines.AddRange(_transfers.Values.Select(t =>
                $"T{t.Id} job={t.Job.Id} destino={t.Target.Id} estado={t.State} enCola={t.Queued} " +
                $"intentos={t.Attempts} cancelado={t.IsCancelled} {Path.GetFileName(t.DestinationPath)}"));
            return string.Join(Environment.NewLine, lines);
        }
    }
}
