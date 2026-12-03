using System.Threading.Channels;
using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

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
    private readonly Task _watch;
    private long _transferIds;
    private long _jobIds;
    private int _targetIds;

    private CopyEngine(EngineOptions options)
    {
        var sharedRam = options.SharedRam ?? AdaptiveSharedRam(options);
        if (sharedRam <= 0) throw new ArgumentException("SharedRam debe ser mayor que 0.", nameof(options));
        if (options.SharedChunk <= 0 || options.SharedChunk > int.MaxValue / 2)
            throw new ArgumentException("SharedChunk está fuera de rango.", nameof(options));
        if (options.SharedChunk > sharedRam)
            throw new ArgumentException(
                $"El trozo compartido ({options.SharedChunk} bytes) no cabe en SharedRam ({sharedRam} bytes).", nameof(options));
        if (options.ProcessRam <= 0) throw new ArgumentException("ProcessRam debe ser positivo.", nameof(options));
        if (options.ExtraRam < 0) throw new ArgumentException("ExtraRam no puede ser negativo.", nameof(options));
        if (options.KeepFreeRam < 0) throw new ArgumentException("KeepFreeRam no puede ser negativo.", nameof(options));
        if (options.TelemetryInterval <= TimeSpan.Zero) throw new ArgumentException("TelemetryInterval debe ser positivo.", nameof(options));

        Options = options;
        SharedBudget = new RamBudget(sharedRam, options.SharedChunk);
        LimitRam = options.LimitRam;
        ProcessRam = options.ProcessRam;
        ExtraRam = options.ExtraRam;
        KeepFreeRam = options.KeepFreeRam;
        _telemetry = RunTelemetryAsync(_shutdown.Token);
        _planner = RunPlannerAsync(_shutdown.Token);
        _watch = RunReconnectWatchAsync(_shutdown.Token);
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
    /// Registra un dispositivo como destino. Si es uno que se había desconectado (lo reconoce por su
    /// marca de sesión o, con más cautela, por su identidad), devuelve <b>ese mismo</b> destino, ya
    /// reenganchado en la nueva ruta y con su sesión intacta. Si ya hay uno conectado en esa ruta,
    /// lo devuelve (la configuración debe coincidir o no indicarse).
    /// </summary>
    public Target AddTarget(string root, TargetConfig? config = null, DeviceIdentity? identity = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var full = NormalizeRoot(root);
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException($"No existe el destino '{root}'.");
        identity ??= DeviceIdentity.Empty;
        var marker = SessionMarker.Read(full);

        Target? reattached = null;
        Target created;
        lock (Sync)
        {
            // 1. La marca de sesión manda: es ese dispositivo, con certeza.
            var owner = marker is Guid id ? _targets.FirstOrDefault(t => t.SessionId == id) : null;
            if (owner is { IsConnected: false })
            {
                Reattach(owner, full, "marca");
                reattached = owner;
            }
            else if (owner is not null && Planner.PathComparer.Equals(owner.Root, full))
            {
                return owner;   // el mismo dispositivo, registrado otra vez
            }
            else
            {
                // 2. Ya hay un destino conectado en esa ruta.
                var existing = _targets.FirstOrDefault(t => t.IsConnected && Planner.PathComparer.Equals(t.Root, full));
                if (existing is not null && owner is null)
                {
                    if (config is not null && config != existing.Config)
                        throw new InvalidOperationException($"El destino '{full}' ya existe con otra configuración.");
                    return existing;
                }

                // 3. Sin marca: por identidad, solo con sesiones desconectadas, todas las claves
                //    comunes iguales y algún fichero ya completado presente en la nueva ruta.
                var candidates = owner is null && !identity.IsEmpty
                    ? _targets.Where(t => !t.IsConnected && t.Identity.Matches(identity) && HasEvidence(t, full)).ToList()
                    : [];
                if (candidates.Count == 1)
                {
                    Reattach(candidates[0], full, "identidad");
                    reattached = candidates[0];
                }
                else
                {
                    config ??= new TargetConfig();
                    Validate(config);
                    created = new Target(this, ++_targetIds, full, config, identity);
                    _targets.Add(created);

                    if (candidates.Count > 1)
                        _hub.Publish(new ReconnectAmbiguous(created.Id, [.. candidates.Select(c => c.Id)]));
                    // Mismos datos que un dispositivo conectado (o una marca clonada): se acepta y se avisa.
                    var twin = owner ?? (identity.IsEmpty ? null
                        : _targets.FirstOrDefault(t => t != created && t.IsConnected && t.Identity.Matches(identity)));
                    if (twin is not null) _hub.Publish(new DuplicateIdentity(created.Id, twin.Id));
                    return created;
                }
            }
        }
        AfterReattach(reattached!);
        return reattached!;
    }

    private static string NormalizeRoot(string root)
    {
        var full = Path.GetFullPath(root);
        // La raíz de un volumen ("G:\", "\\?\Volume{...}\", "/") conserva su barra final.
        return Path.GetPathRoot(full) is { } volumeRoot && Planner.PathComparer.Equals(full, volumeRoot)
            ? full
            : Path.TrimEndingDirectorySeparator(full);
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
                // Las recopias no suman a lo entregado (no son entregas nuevas), pero sí al progreso que
                // se ve y al tiempo que queda: volver a tirar baja el % y lo sube hasta 100 de nuevo.
                var repeatWritten = t.Running.Where(r => r.Repeat).Sum(r => r.BytesWritten);
                var progressDone = done + t.RecopiedBytes + repeatWritten;
                // Lo cancelado desde la última tirada sigue en el total: cancelar no se ve como «100 %».
                var progressTotal = t.TotalBytes + t.RecopiedBytes + t.RepeatBytesOpen + t.CancelledRecentBytes;
                var remaining = Math.Max(0, t.TotalBytes - done) + Math.Max(0, t.RepeatBytesOpen - repeatWritten);
                // La ETA sale de la media, no de la instantánea: así no salta con la caché del sistema.
                TimeSpan? eta = t.AverageSpeed > 1 && remaining > 0 ? TimeSpan.FromSeconds(remaining / t.AverageSpeed) : null;
                return new TargetSnapshot(t.Id, t.Root, t.IsIsolated, t.IsPaused, t.IsConnected, t.Priority,
                    done, t.TotalBytes, t.FilesDone, t.FilesTotal, t.FilesFailed, t.FilesSkipped,
                    t.AverageSpeed, t.CurrentSpeed, eta,
                    [.. t.Running.Select(r => new RunningFile(r.Id, RelativeOf(r), r.BytesWritten, r.File.Length))],
                    t.FilesRecopied, t.WorkingTime, progressDone, progressTotal, t.RepeatsOpen,
                    t.FilesCancelled, t.CancelledRecentFiles);
            }).ToList();
            List<ReaderSnapshot> readers = [
                .. _readers.Values.Select(r => r.Stats.Snapshot()),
                .. _targets.Where(t => t.Isolated is not null).Select(t => t.Isolated!.Stats.Snapshot())];
            return new EngineSnapshot(targets, SharedBudget.InUse, SharedBudget.Capacity, readers);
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

        try { await Task.WhenAll(_telemetry, _watch).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* cierre normal */ }

        // Las marcas de sesión pendientes (se ponen o quitan en otro hilo) terminan antes de cerrar.
        Task[] markers;
        lock (_markerTasks) markers = [.. _markerTasks];
        await Task.WhenAll(markers).ConfigureAwait(false);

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

    /// <summary>Solo para tests: se llama antes de escribir cada bloque compartido (para frenar un destino).</summary>
    internal Func<Target, int, Task>? TestBeforeWrite { get; set; }

    /// <summary>RAM compartida efectiva (la configurada o la adaptada a la RAM libre).</summary>
    public long SharedRam => SharedBudget.Capacity;

    /// <summary>«Limitar RAM» (ver <see cref="EngineOptions.LimitRam"/>). Se puede cambiar en marcha.</summary>
    public bool LimitRam { get; set; }

    /// <summary>«RAM por proceso» (ver <see cref="EngineOptions.ProcessRam"/>). Se puede cambiar en marcha.</summary>
    public long ProcessRam { get; set; }

    /// <summary>«RAM extra por proceso» (ver <see cref="EngineOptions.ExtraRam"/>). Se puede cambiar en marcha.</summary>
    public long ExtraRam { get; set; }

    /// <summary>«RAM libre» (ver <see cref="EngineOptions.KeepFreeRam"/>). Se puede cambiar en marcha.</summary>
    public long KeepFreeRam { get; set; }

    internal Action<string>? TestOnRead { get; set; }

    /// <summary>
    /// RAM compartida por defecto, como el Copier: la mitad de la RAM libre menos la reserva, entre
    /// 512 MB y 4 GB. Sin forma de medir la RAM libre, 1 GB.
    /// </summary>
    private static long AdaptiveSharedRam(EngineOptions options)
    {
        var free = options.MemoryProbe?.AvailableBytes();
        if (free is not long available) return 1.GB();
        return Math.Clamp((available - options.KeepFreeRam) / 2, 512.MB(), 4.GB());
    }

    /// <summary>Tope de RAM compartida de un destino (lo que puede tener esperando a ser escrito).</summary>
    /// <summary>Hasta dónde puede estar un destino para sumarse a una lectura: su RAM por proceso más la extra, sin pasar de la mitad de la compartida.</summary>
    internal long SharedRamWithExtraOf(Target target)
    {
        var cap = SharedRamOf(target);
        return Math.Max(cap, Math.Min(cap + ExtraRam, SharedBudget.Capacity / 2));
    }

    internal long SharedRamOf(Target target) =>
        Math.Max(Options.SharedChunk, (target.Config.Read as SharedRead)?.MaxRam ?? Math.Min(ProcessRam, SharedBudget.Capacity / 2));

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
        var mounts = VolumeOf is null ? Volumes.Mounts() : [];
        string VolumeFor(string path) => VolumeOf?.Invoke(path) ?? Volumes.Of(path, mounts);
        foreach (var path in request.Paths)
        {
            try { files.AddRange(Planner.Expand([path], VolumeFor)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                failures.Add((path, e is FileNotFoundException or DirectoryNotFoundException
                    ? "No existe el origen." : e.Message));
            }
        }
        files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.FullPath, b.FullPath));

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
                // Cada destino con su estructura: el cliente puede dar una distinta a cada uno.
                var structure = StructureFor(job.Options, target);

                foreach (var file in files)
                {
                    var relative = StructureResolver.Relative(file, structure, job.Options.OnlyFiles);
                    var destination = Path.GetFullPath(Path.Combine(target.Root, relative));
                    var volume = file.VolumeRoot;
                    var t = new Transfer(Interlocked.Increment(ref _transferIds), job, target, volume, file, destination);
                    job.Transfers.Add(t);

                    if (file.Length == 0 && !Options.CopyEmptyFiles)
                        Skip(t, Errors.EmptyFile);
                    else if (Planner.PathComparer.Equals(destination, file.FullPath))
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
                        t.Repeat = IsDelivered(target, relative);
                        // Una tirada nueva: lo cancelado antes deja de pesar en el progreso.
                        target.CancelledRecentFiles = 0;
                        target.CancelledRecentBytes = 0;
                        Count(t, +1);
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
            Count(t, -1);
            t.File = fresh;
            // Si el origen cambió, ya no es el mismo fichero entregado: es contenido nuevo y cuenta.
            Count(t, +1);
        }
        return fresh;
    }

    internal void OnProgress(Transfer t, int bytes)
    {
        t.AddBytes(bytes);
        if (!t.Repeat) t.Target.AddRunningBytes(bytes);
        t.Target.AddWritten(bytes);
    }

    internal void OnCompleted(Transfer t)
    {
        bool idle;
        lock (Sync)
        {
            LeaveRunning(t);
            t.State = TransferState.Completed;
            if (t.Repeat)
            {
                Count(t, -1);   // una recopia no es una entrega nueva: sale de lo abierto y no suma
                t.Target.FilesRecopied++;
                t.Target.RecopiedBytes += t.File.Length;
            }
            else
            {
                t.Target.CompletedBytes += t.File.Length;
                t.Target.FilesDone++;
            }
            Deliver(t);
            t.Job.Open--;
            var sample = t.Target.CompletedSample;
            sample.Add((Path.GetRelativePath(t.Target.Root, t.DestinationPath), t.File.Length));
            if (sample.Count > 20) sample.RemoveAt(0);
            Forget(t);
            _hub.Publish(new FileCompleted(t.Info, t.Repeat));
            idle = !t.Target.HasOpenWork;
            if (!idle) t.Job.TryFinish(_hub);
        }
        if (!idle) return;
        // Era lo último de este dispositivo: se quita su marca ANTES de dar el trabajo por terminado,
        // así nunca queda en la memoria del cliente aunque la retire en cuanto termina.
        SyncMarker(t.Target);
        lock (Sync) t.Job.TryFinish(_hub);
    }

    internal void OnCancelled(Transfer t)
    {
        lock (Sync)
        {
            if (t.IsTerminal) return;
            if (t.State == TransferState.Running) LeaveRunning(t);
            if (t.Queued) Dequeue(t);
            t.State = TransferState.Cancelled;
            Count(t, -1);
            t.Target.FilesCancelled++;
            t.Target.CancelledRecentFiles++;
            t.Target.CancelledRecentBytes += t.File.Length;
            t.Job.Open--;
            Forget(t);
            _hub.Publish(new FileCancelled(t.Info));
            t.Job.TryFinish(_hub);
            if (!t.Target.HasOpenWork) SyncMarkerLater(t.Target);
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
        // ¿Falló porque el dispositivo ya no está? Eso no es un error del fichero: es una desconexión.
        var disconnected = !t.Target.RootExists;
        lock (Sync)
        {
            if (t.IsTerminal) return;
            if (t.IsCancelled) { OnCancelled(t); return; }
            if (t.State == TransferState.Running) LeaveRunning(t);

            if (disconnected)
            {
                MarkDisconnected(t.Target);
                t.State = TransferState.Pending;
                Enqueue(t);   // espera en su cola, sin gastar reintentos, hasta que vuelva
                _hub.Publish(new FileRequeued(t.Info, "Dispositivo desconectado: se copiará entero al volver."));
                return;
            }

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
                Count(t, -1);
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

    internal void CancelTarget(Target target)
    {
        List<long> ids;
        lock (Sync) ids = [.. _transfers.Values.Where(t => t.Target == target).Select(t => t.Id)];
        CancelAll(ids);
    }

    // ───────── desconexión y reconexión ─────────

    /// <summary>El dispositivo se fue: su sesión sigue viva y su trabajo espera. Bajo <see cref="Sync"/>.</summary>
    private void MarkDisconnected(Target target)
    {
        if (!target.IsConnected) return;
        target.SetConnected(false);
        _hub.Publish(new TargetDisconnected(target.Id, target.Root));
    }

    /// <summary>
    /// Reengancha una sesión desconectada en una ruta (la misma u otra): reubica las rutas de destino
    /// de todo lo pendiente y la marca como conectada. Bajo <see cref="Sync"/>.
    /// </summary>
    private void Reattach(Target target, string newRoot, string how)
    {
        var oldRoot = target.Root;
        if (!Planner.PathComparer.Equals(oldRoot, newRoot))
        {
            foreach (var t in _transfers.Values.Where(x => x.Target == target).ToList())
            {
                var relative = Path.GetRelativePath(oldRoot, t.DestinationPath);
                var moved = Path.GetFullPath(Path.Combine(newRoot, relative));
                if (_activeDestinations.TryGetValue(t.DestinationPath, out var active) && ReferenceEquals(active, t))
                {
                    _activeDestinations.Remove(t.DestinationPath);
                    _activeDestinations[moved] = t;
                }
                t.DestinationPath = moved;
            }
            target.SetRoot(newRoot);
        }
        target.MarkerOnDisk = false;   // se reescribirá antes del próximo fichero
        target.SetConnected(true);
        _hub.Publish(new TargetReconnected(target.Id, oldRoot, newRoot, how));
    }

    /// <summary>Tras reenganchar: se despierta a quien tenga su trabajo (fuera del candado).</summary>
    private void AfterReattach(Target target) => Kick();

    internal void ReconnectManually(Target target, string? newRoot)
    {
        var full = newRoot is null ? target.Root : NormalizeRoot(newRoot);
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException($"No existe '{full}'.");
        lock (Sync)
        {
            if (target.IsConnected) return;
            // Si el dispositivo ya entró como destino nuevo (caso ambiguo) y no tiene nada, ese sobra.
            var other = _targets.FirstOrDefault(t => t != target && t.IsConnected && Planner.PathComparer.Equals(t.Root, full));
            if (other is not null)
            {
                if (other.FilesTotal + other.FilesSkipped + other.FilesFailed > 0 || other.Running.Count > 0)
                    throw new InvalidOperationException($"En '{full}' ya hay otro destino con trabajo.");
                _targets.Remove(other);
            }
            Reattach(target, full, "manual");
        }
        AfterReattach(target);
    }

    /// <summary>
    /// Prueba sobre el propio dispositivo: algún fichero que esta sesión ya completó está en la
    /// nueva ruta con el mismo tamaño. Sin ficheros completados no hay prueba (no se reengancha solo).
    /// </summary>
    private static bool HasEvidence(Target target, string root) =>
        target.CompletedSample.Any(c =>
        {
            var info = new FileInfo(Path.Combine(root, c.Relative));
            return info.Exists && info.Length == c.Length;
        });

    /// <summary>
    /// Mientras haya destinos desconectados, mira cada segundo si su ruta volvió. Solo se reengancha
    /// si tiene su marca (o, si nunca pudo tener marca, si están sus ficheros): otra memoria pudo
    /// coger la misma letra.
    /// </summary>
    private async Task RunReconnectWatchAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                List<Target> offline;
                lock (Sync) offline = [.. _targets.Where(t => !t.IsConnected)];
                foreach (var target in offline)
                {
                    var root = target.Root;
                    if (!target.RootExists) continue;
                    var marker = SessionMarker.Read(root);
                    var hadMarker = target.Config.SessionMarker && !target.MarkerFailed;
                    var same = marker == target.SessionId || (marker is null && !hadMarker && HasEvidence(target, root));
                    if (!same) continue;
                    lock (Sync)
                    {
                        if (target.IsConnected || !_targets.Contains(target)) continue;
                        Reattach(target, root, marker is null ? "ruta" : "marca");
                    }
                    AfterReattach(target);
                }
            }
        }
        catch (OperationCanceledException) { /* cierre normal */ }
    }

    // ───────── marca de sesión ─────────

    /// <summary>Antes de escribir en un dispositivo: deja su marca si aún no la tiene. Nunca bloquea la copia.</summary>
    internal void EnsureMarker(Target target)
    {
        if (!target.Config.SessionMarker) return;
        lock (target.MarkerLock)
        {
            if (target.MarkerOnDisk) return;
            try
            {
                SessionMarker.Write(target.Root, target.SessionId);
                target.MarkerOnDisk = true;
                target.MarkerFailed = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Si el dispositivo sigue ahí, no admite la marca (llena, solo lectura...): se
                // reconocerá por identidad y ficheros completados. Si se acaba de desconectar, no
                // cuenta: lo detectará la escritura del fichero.
                if (target.RootExists) target.MarkerFailed = true;
            }
        }
    }

    /// <summary>Si el dispositivo ya no tiene trabajo, quita su marca. E/S fuera del candado del engine.</summary>
    private void SyncMarker(Target target)
    {
        lock (target.MarkerLock)
        {
            bool open;
            lock (Sync) open = target.HasOpenWork;
            if (open || !target.MarkerOnDisk || !target.IsConnected) return;
            try
            {
                SessionMarker.Delete(target.Root);
                target.MarkerOnDisk = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Se reintentará la próxima vez que el destino quede sin trabajo.
            }
        }
    }

    /// <summary>Igual que <see cref="SyncMarker"/>, pero desde dentro del candado: se hace en otro hilo.
    /// El cierre del engine las espera: después de <see cref="DisposeAsync"/> no se toca el disco.</summary>
    private void SyncMarkerLater(Target target)
    {
        lock (_markerTasks)
        {
            _markerTasks.RemoveAll(t => t.IsCompleted);
            _markerTasks.Add(Task.Run(() => SyncMarker(target)));
        }
    }

    private readonly List<Task> _markerTasks = [];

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
    internal async Task WaitForFreeRamAsync(CancellationToken ct, ReaderStats? stats = null)
    {
        var probe = Options.MemoryProbe;
        if (probe is null) return;
        try
        {
            while (KeepFreeRam > 0 && probe.AvailableBytes() is long available && available < KeepFreeRam && EngineRamInUse() > 0)
            {
                if (stats is not null) stats.State = ReaderState.WaitingFreeRam;
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            if (stats is { State: ReaderState.WaitingFreeRam }) stats.State = ReaderState.Reading;
        }
    }

    /// <summary>Vacía los búferes guardados si se usaron. Devuelve si había algo que soltar.</summary>
    private bool ReleaseIdleRam()
    {
        List<BlockPool> pools;
        lock (Sync) pools = [SharedBudget.Pool, .. _targets.Where(t => t.IsolatedBudget is not null).Select(t => t.IsolatedBudget!.Pool)];
        var used = pools.Where(p => p.Used).ToList();
        foreach (var pool in used) pool.Clear();
        return used.Count > 0;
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

    private readonly Dictionary<string, ReaderStats> _readerStats = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Las estadísticas de un lector (las mismas toda la sesión). Bajo <see cref="Sync"/> o fuera.</summary>
    internal ReaderStats ReaderStatsFor(string volume, int? targetId)
    {
        lock (Sync)
        {
            var key = targetId is { } id ? $"#{id}" : volume;
            if (!_readerStats.TryGetValue(key, out var stats)) _readerStats[key] = stats = new ReaderStats(volume, targetId);
            return stats;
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
        var written = t.ResetBytes();
        if (!t.Repeat) t.Target.AddRunningBytes(-written);
    }

    /// <summary>
    /// Suma (+1) o quita (−1) un fichero abierto de los contadores de su destino. Una recopia va
    /// aparte: no es una entrega nueva. Bajo <see cref="Sync"/>.
    /// </summary>
    private static void Count(Transfer t, int sign)
    {
        if (t.Repeat)
        {
            t.Target.RepeatsOpen += sign;
            t.Target.RepeatBytesOpen += sign * t.File.Length;
        }
        else
        {
            t.Target.FilesTotal += sign;
            t.Target.TotalBytes += sign * t.File.Length;
        }
    }

    /// <summary>La estructura de un destino en un trabajo: la que diga el cliente para él, o la general.</summary>
    private static Structure StructureFor(CopyOptions options, Target target) =>
        options.StructureOf?.Invoke(target) ?? options.Structure;

    /// <summary>Ruta del fichero dentro de su destino (la clave del registro de entregados).</summary>
    private static string RelativeOf(Transfer t) => Path.GetRelativePath(t.Target.Root, t.DestinationPath);

    /// <summary>¿Este mismo fichero (ruta, tamaño y fecha del origen) ya se entregó a ese destino? Bajo <see cref="Sync"/>.</summary>
    /// <summary>
    /// ¿Esa ruta del destino ya se entregó en la sesión? Una ruta cuenta como una sola entrega: si se
    /// vuelve a copiar (desde otro origen, o con otra fecha u otro tamaño) se reemplaza, pero nunca
    /// se cuenta ni se cobra dos veces. Bajo <see cref="Sync"/>.
    /// </summary>
    private static bool IsDelivered(Target target, string relative) => target.Delivered.ContainsKey(relative);

    /// <summary>Anota la entrega: nueva, o una copia más de una ya entregada. Bajo <see cref="Sync"/>.</summary>
    private static void Deliver(Transfer t)
    {
        var now = DateTime.UtcNow;
        var f = t.File;
        var relative = RelativeOf(t);
        // Un reemplazo actualiza el registro (de dónde vino y cómo es ahora) sin sumar una entrega nueva.
        t.Target.Delivered[relative] = t.Target.Delivered.TryGetValue(relative, out var d)
            ? d with { SourcePath = f.FullPath, Length = f.Length, SourceLastWriteUtc = f.LastWriteUtc, LastCopiedUtc = now, Copies = d.Copies + 1 }
            : new DeliveredFile(relative, f.FullPath, f.Length, f.LastWriteUtc, now, now, 1);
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
        if (!t.Target.HasOpenWork) SyncMarkerLater(t.Target);
    }

    private void Validate(TargetConfig config)
    {
        // Sin caché, cada escritura empieza en un múltiplo del trozo: el trozo tiene que estar alineado.
        if (config.WriteMode == WriteMode.Unbuffered)
        {
            var chunk = config.Read is IsolatedRead own ? own.Chunk : Options.SharedChunk;
            if (chunk % Internal.Unbuffered.Alignment != 0)
                throw new ArgumentException(
                    $"WriteMode.Unbuffered: el trozo ({chunk} bytes) tiene que ser múltiplo de {Internal.Unbuffered.Alignment}.");
        }
        switch (config.Read)
        {
            case SharedRead { MaxRam: <= 0 }:
                throw new ArgumentException("Read.Shared: MaxRam debe ser mayor que 0.");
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
        var idleSince = DateTime.UtcNow;
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                // Sin bloques en uso durante 2 s: se devuelve al sistema la RAM de la copia.
                if (EngineRamInUse() > 0) idleSince = DateTime.UtcNow;
                else if (DateTime.UtcNow - idleSince > TimeSpan.FromSeconds(2) && ReleaseIdleRam()) BlockPool.ReleaseToSystem();

                List<ReaderStats> readerStats;
                lock (Sync) readerStats = [.. _readerStats.Values];
                foreach (var stats in readerStats) stats.UpdateSpeed(Options.TelemetryInterval);
                lock (Sync)
                {
                    foreach (var target in _targets)
                        target.UpdateSpeed(Options.TelemetryInterval,
                            writing: target.Running.Count > 0,
                            paused: !target.CanWork,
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
