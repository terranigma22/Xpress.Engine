using System.Threading.Channels;
using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// Motor de copia multi-destino. Se le tiran ficheros sin detenerse: todo se encola y el engine
/// reparte el trabajo. Crea un lector temporal por cada volumen de origen mientras haya algo que
/// leer de él, y escritores temporales para los destinos. No sabe nada de dispositivos.
/// </summary>
public sealed partial class CopyEngine : IAsyncDisposable
{
    private readonly CancellationTokenSource _shutdown = new();
    private readonly EventHub _hub = new();
    private readonly HistoryWriter? _history;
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

    // Salud: un fallo de un servicio de fondo se apunta y se borra en cuanto vuelve a responder.
    private readonly Lock _healthSync = new();
    private readonly Dictionary<string, string> _faults = new(StringComparer.Ordinal);
    private int _faultCount;
    private DateTime _healthSinceUtc = DateTime.UtcNow;
    // Destinos cuya sonda se colgó: no se vuelven a sondear hasta que pase este tiempo.
    private readonly Dictionary<Target, DateTime> _probeBackoff = [];
    // Última devolución de RAM mientras había trabajo (cada 5 s como máximo).
    private DateTime _lastMaintenanceUtc = DateTime.UtcNow;

    private CopyEngine(EngineOptions options)
    {
        // Un preset manda: se resuelve para la RAM del equipo y sustituye a los valores sueltos.
        var profile = MemoryPresets.For(options.Preset, MachineRam(), options.SharedChunk)
            ?? new MemoryProfile(
                MemoryPreset.Advanced,
                options.MemoryMode,
                options.SharedRam ?? AutoSharedRam(options.SharedChunk, options.KeepFreeRam),
                options.ProcessRam,
                options.ExtraRam,
                options.KeepFreeRam,
                options.LimitRam);
        var sharedRam = profile.SharedRam;
        if (sharedRam <= 0) throw new ArgumentException("SharedRam debe ser mayor que 0.", nameof(options));
        if (options.SharedChunk <= 0 || options.SharedChunk > int.MaxValue / 2)
            throw new ArgumentException("SharedChunk está fuera de rango.", nameof(options));
        if (options.SharedChunk > sharedRam)
            throw new ArgumentException(
                $"El trozo compartido ({options.SharedChunk} bytes) no cabe en SharedRam ({sharedRam} bytes).", nameof(options));
        if (profile.ProcessRam <= 0) throw new ArgumentException("ProcessRam debe ser positivo.", nameof(options));
        if (profile.ExtraRam < 0) throw new ArgumentException("ExtraRam no puede ser negativo.", nameof(options));
        if (profile.KeepFreeRam < 0) throw new ArgumentException("KeepFreeRam no puede ser negativo.", nameof(options));
        if (options.TelemetryInterval <= TimeSpan.Zero) throw new ArgumentException("TelemetryInterval debe ser positivo.", nameof(options));

        Options = options;
        Preset = profile.Preset;
        Profile = profile;
        SharedBudget = new RamBudget(sharedRam, options.SharedChunk);
        LimitRam = profile.LimitRam;
        MemoryMode = profile.Mode;
        ProcessRam = profile.ProcessRam;
        ExtraRam = profile.ExtraRam;
        KeepFreeRam = profile.KeepFreeRam;
        // Los servicios de fondo se supervisan: si uno falla, se registra y se reinicia; el engine
        // sigue vivo y coherente. Un bucle nunca puede quedarse muerto en silencio.
        _telemetry = SuperviseAsync("telemetría", RunTelemetryAsync, _shutdown.Token);
        _planner = SuperviseAsync("planificador", RunPlannerAsync, _shutdown.Token);
        _history = options.HistoryDir is { Length: > 0 } dir ? new HistoryWriter(dir) : null;
        _watch = SuperviseAsync("reconexión", RunReconnectWatchAsync, _shutdown.Token);
    }

    /// <summary>
    /// Techo automático: toda la RAM que ve el runtime menos la reserva del sistema. No se reserva
    /// de golpe; solo acota lo que el presupuesto compartido puede llegar a usar.
    /// </summary>
    private static long AutoSharedRam(long chunk, long keepFree)
    {
        var total = MachineRam();
        return Math.Max(chunk, total - keepFree);
    }

    /// <summary>RAM del equipo que ve el runtime; si no la da, la de un PC de 4 GB.</summary>
    internal static long MachineRam()
    {
        var total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return total > 0 ? total : 4L * 1024 * 1024 * 1024;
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
    /// <summary>Pausa general: está todo el engine en pausa (<see cref="Pause"/>).</summary>
    public bool IsPaused => Volatile.Read(ref _paused);

    private bool _paused;

    /// <summary>
    /// Pausa todo el trabajo: ningún destino escribe ni se lee nada para ellos, y lo que llegue se
    /// encola y espera. Aparte de la pausa de cada destino: al continuar, el que se pausó él solo
    /// sigue pausado.
    /// </summary>
    public void Pause()
    {
        Volatile.Write(ref _paused, true);
        foreach (var target in Targets) target.Gate.Pause();
    }

    /// <summary>Continúa tras <see cref="Pause"/>. Cada destino vuelve a su estado.</summary>
    public void Resume()
    {
        Volatile.Write(ref _paused, false);
        foreach (var target in Targets.Where(t => !t.IsPausedByItself)) target.Gate.Resume();
        Kick();
    }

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
    public CopyJob Copy(IEnumerable<string> paths, IEnumerable<Target> to, CopyOptions? options = null) =>
        Copy(paths, to, options, null);

    private CopyJob Copy(IEnumerable<string> paths, IEnumerable<Target> to, CopyOptions? options,
        IReadOnlyList<(string Source, string Relative)>? fixedItems)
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
        Enqueue(job, paths, fixedItems);
        return job;
    }

    /// <summary>
    /// «Clonar lista»: da a otros destinos lo mismo que tiene <paramref name="from"/> en la sesión (lo
    /// entregado y lo que tiene en cola), en la misma ruta dentro de cada destino, sin mirar su
    /// estructura. Se lee siempre del origen original; si ya no existe, ese fichero falla
    /// (<see cref="ItemFailed"/>): nunca se lee del dispositivo <paramref name="from"/>.
    /// Lo cancelado y lo fallido no se clona.
    /// </summary>
    public CopyJob Clone(Target from, IEnumerable<Target> to, CopyOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(from);
        var targets = to.Distinct().ToList();
        if (targets.Contains(from)) throw new ArgumentException("El origen del clon no puede ser también destino.", nameof(to));
        if (options is { Mode: not CopyMode.Copy }) throw new ArgumentException("Clonar solo copia: el modo debe ser Copy.", nameof(options));
        List<(string Source, string Relative)> items;
        lock (Sync)
        {
            if (!_targets.Contains(from)) throw new ArgumentException("El origen debe estar registrado en este engine.", nameof(from));
            var list = new Dictionary<string, string>(Planner.PathComparer);
            foreach (var d in from.Deliveries.All) list[d.RelativePath] = d.SourcePath;
            // Lo que tiene en cola o copiándose (lo cancelado y lo fallido ya no está aquí).
            foreach (var t in _transfers.Values.Where(t => t.Target == from)) list[RelativeOf(t)] = t.File.FullPath;
            items = [.. list.Select(e => (e.Value, e.Key))];
        }
        if (items.Count == 0) throw new InvalidOperationException("El origen no tiene ficheros que clonar.");
        return Copy([], targets, options, items);
    }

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
            indexes = new List<DeviceIndex?>(_targets.Count);
            targets = _targets.Select(t =>
            {
                indexes.Add(t.Index);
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
                TimeSpan? eta = t.AverageSpeed > 1 && remaining > 0 ? TimeSpan.FromSeconds(remaining / t.AverageSpeed) : null;
                return new TargetSnapshot(t.Id, t.Root, t.IsIsolated, t.IsPaused, t.IsConnected, t.Priority,
                    done, deliveries.TotalBytes, deliveries.FilesDone, deliveries.FilesTotal, t.FilesFailed, t.FilesSkipped,
                    t.AverageSpeed, t.CurrentSpeed, eta,
                    [.. t.Running.OrderBy(r => r.Id).Select(r => new RunningFile(r.Id, RelativeOf(r), r.BytesWritten, r.File.Length, r.Writing))],
                    t.FilesRecopied, t.WorkingTime, progressDone, progressTotal, t.RepeatsOpen,
                    t.FilesCancelled, t.CancelledRecentFiles, t.FilesDeleted, t.FilesMoved,
                    RamInUse: t.IsolatedBudget?.InUse ?? t.SharedQueued,
                    RamLimit: t.IsolatedBudget?.Capacity ?? SharedRamWithExtraOf(t));
            }).ToList();
            // Lo que le queda a cada lector: cada fichero de origen una vez, aunque vaya a varios destinos.
            static ReaderSnapshot WithPending(ReaderStats stats, List<Transfer> pending)
            {
                var files = pending.DistinctBy(t => t.File.FullPath, StringComparer.Ordinal).ToList();
                return stats.Snapshot(files.Sum(t => t.File.Length), files.Count);
            }
            readers = [
                .. _readers.Values.Select(r => WithPending(r.Stats, r.Pending)),
                .. _targets.Where(t => t.Isolated is not null).Select(t => WithPending(t.Isolated!.Stats, t.Isolated!.Pending))];

            ramInUse = SharedBudget.InUse;
            ramCapacity = SharedBudget.Capacity;
            ramRetained = SharedBudget.Pool.RetainedBytes
                + _targets.Sum(t => t.IsolatedBudget?.Pool.RetainedBytes ?? 0);
            paused = IsPaused;
            health = Health;
        }

        // El estado del índice se lee fuera del candado: su lector de fondo también puede necesitarlo.
        for (var i = 0; i < targets.Count; i++)
            if (indexes[i] is { } index) targets[i] = targets[i] with { Index = index.State };
        return new EngineSnapshot(targets, ramInUse, ramCapacity, readers, paused, health, ramRetained);
    }

    public async ValueTask DisposeAsync()
    {
        if (_shutdown.IsCancellationRequested) return;
        // Lo pendiente queda en el diario tal cual antes de cerrar: al cerrar, todo se cancela.
        SaveJournal(closing: true);
        await _shutdown.CancelAsync().ConfigureAwait(false);
        _plans.Writer.TryComplete();
        // El lector de fondo de cada índice se para con el engine; no queda nada abierto.
        List<DeviceIndex> indexes;
        lock (Sync)
        {
            indexes = [.. _targets.Select(t => t.Index).OfType<DeviceIndex>()];
            foreach (var target in _targets) target.Index = null;
        }
        foreach (var index in indexes) index.Dispose();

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
        // Igual con las tareas de fondo (comprobar un dispositivo, cortar su E/S), que pueden lanzar otras.
        while (true)
        {
            Task[] markers;
            lock (_markerTasks)
            {
                _markerTasks.RemoveAll(t => t.IsCompleted);
                markers = [.. _markerTasks];
            }
            if (markers.Length == 0) break;
            try { await Task.WhenAll(markers).ConfigureAwait(false); }
            catch (Exception) { /* cada una ya trata sus errores; nada debe impedir el cierre */ }
        }

        // Lo que quedó en cola o esperando un reintento se cierra como cancelado.
        lock (Sync)
        {
            foreach (var t in _transfers.Values.ToList()) OnCancelled(t);
        }
        if (_history is not null) await _history.DisposeAsync().ConfigureAwait(false);
        _hub.Complete();
        _shutdown.Dispose();
    }

    /// <summary>Anota un fichero en el historial del día (si hay). Bajo <see cref="Sync"/>.</summary>
    private void LogHistory(Transfer t, HistoryEvent what, string? reason = null)
    {
        if (_history is null) return;
        var now = DateTime.UtcNow;
        var ms = t.StartedUtc is { } started ? Math.Max(0, (long)(now - started).TotalMilliseconds) : 0;
        _history.Add(new HistoryEntry(now, what, t.Target.SessionId, t.Target.Root, t.Target.Identity.Values, t.Target.Labels,
            Path.GetRelativePath(t.Target.Root, t.DestinationPath), t.File.FullPath, t.File.Length,
            what == HistoryEvent.Copied && t.Repeat, ms, reason));
    }

    // ───────────────────────── interno ─────────────────────────

    /// <summary>Protege colas, estados de transferencia y estadísticas de destinos.</summary>
    internal Lock Sync { get; } = new();

    internal RamBudget SharedBudget { get; }

    /// <summary>Solo para tests: se llama antes de escribir cada bloque compartido (para frenar un destino).</summary>
    internal Func<Target, int, Task>? TestBeforeWrite { get; set; }

    /// <summary>RAM compartida efectiva (la configurada al crear el engine, o la automática).</summary>
    public long SharedRam => SharedBudget.Capacity;

    /// <summary>
    /// Nivel de memoria con el que se creó el engine (ver <see cref="EngineOptions.Preset"/>). Un
    /// preset se resuelve para este equipo y no deja valores sueltos a medias.
    /// </summary>
    public MemoryPreset Preset { get; private set; }

    /// <summary>
    /// Valores de memoria del engine. Con Básico o Intermedio, ya vienen recortados a la RAM del
    /// equipo; con Avanzado, reflejan lo que se pidió al crear el engine. El techo del perfil es el
    /// objetivo: el efectivo es <see cref="SharedRam"/> hasta que se cree otro engine.
    /// </summary>
    public MemoryProfile Profile { get; private set; }

    /// <summary>
    /// Aplica un perfil de memoria. Los topes por dispositivo y la reserva cambian al momento; el
    /// techo compartido solo cambia al crear otro engine. Devuelve <c>true</c> si el techo cambia y
    /// hace falta reiniciar. Con un preset, el engine lo vuelve a resolver para este equipo.
    /// </summary>
    public bool ApplyMemory(MemoryProfile profile)
    {
        if (profile.ProcessRam <= 0)
            throw new ArgumentException("ProcessRam debe ser positivo.", nameof(profile));
        if (profile.ExtraRam < 0)
            throw new ArgumentException("ExtraRam no puede ser negativo.", nameof(profile));
        if (profile.KeepFreeRam < 0)
            throw new ArgumentException("KeepFreeRam no puede ser negativo.", nameof(profile));

        var effective = MemoryPresets.For(profile.Preset, MachineRam(), Options.SharedChunk) ?? profile;
        Preset = effective.Preset;
        Profile = effective;
        LimitRam = effective.LimitRam;
        MemoryMode = effective.Mode;
        ProcessRam = effective.ProcessRam;
        ExtraRam = effective.ExtraRam;
        KeepFreeRam = effective.KeepFreeRam;
        return effective.SharedRam != SharedRam;
    }

    /// <summary>«Limitar RAM» (ver <see cref="EngineOptions.LimitRam"/>). Se puede cambiar en marcha.</summary>
    public bool LimitRam { get; set; }

    /// <summary>
    /// Qué hace el lector con un destino lento a mitad de fichero (ver <see cref="EngineOptions.MemoryMode"/>).
    /// Se puede cambiar en marcha; afecta a los ficheros que empiecen después.
    /// </summary>
    public MemoryMode MemoryMode { get; set; }

    /// <summary>«RAM por proceso» (ver <see cref="EngineOptions.ProcessRam"/>). Se puede cambiar en marcha.</summary>
    public long ProcessRam { get; set; }

    /// <summary>«RAM extra por proceso» (ver <see cref="EngineOptions.ExtraRam"/>). Se puede cambiar en marcha.</summary>
    public long ExtraRam { get; set; }

    /// <summary>«RAM libre» (ver <see cref="EngineOptions.KeepFreeRam"/>). Se puede cambiar en marcha.</summary>
    public long KeepFreeRam { get; set; }

    internal Action<string>? TestOnRead { get; set; }

    /// <summary>Para tests: se llama antes de borrar cada fichero desde el explorador.</summary>
    internal Action<string>? TestOnDelete { get; set; }

    /// <summary>Para pruebas: se llama antes de leer cada trozo del origen (ruta, tamaño), p. ej. para simular un disco lento.</summary>
    internal Func<string, int, Task>? TestBeforeRead { get; set; }

    /// <summary>Tope de RAM compartida de un destino: su <c>MaxRam</c> o la RAM por proceso configurada.</summary>
    internal long SharedRamOf(Target target) =>
        Math.Max(Options.SharedChunk, (target.Config.Read as SharedRead)?.MaxRam ?? ProcessRam);

    /// <summary>Hasta dónde puede estar un destino para sumarse a una lectura: su RAM por proceso más la extra.</summary>
    internal long SharedRamWithExtraOf(Target target) =>
        Math.Max(SharedRamOf(target), SharedRamOf(target) + ExtraRam);

    /// <summary>
    /// Bloques que caben en la cola de un destino para un fichero, según el modo. Devuelve 0 en
    /// <see cref="MemoryMode.Throughput"/> (cola sin tope). En <see cref="MemoryMode.Bounded"/>:
    /// el fichero entero si cabe en la RAM libre y no se limita; si no, ProcessRam + ExtraRam.
    /// Nunca pasa de lo que cabe en el presupuesto compartido.
    /// </summary>
    internal int LaneCapacityChunks(SourceFile file, Target target)
    {
        if (MemoryMode != MemoryMode.Bounded) return 0;
        var chunk = Options.SharedChunk;
        var cap = !LimitRam && FitsInFreeRam(file.Length) ? file.Length : SharedRamWithExtraOf(target);
        var budgetChunks = Math.Max(1, SharedBudget.Capacity / chunk);
        var chunks = Math.Max(1, (cap + chunk - 1) / chunk);
        return (int)Math.Min(int.MaxValue, Math.Min(chunks, budgetChunks));
    }

    /// <summary>Si el fichero cabe en la RAM libre que el engine puede ocupar (libre − reserva).</summary>
    private bool FitsInFreeRam(long length)
    {
        if (Options.MemoryProbe?.AvailableBytes() is not long available) return false;
        return length <= Math.Max(0, available - KeepFreeRam);
    }

    // Fixed: ficheros con su ruta dentro del destino ya decidida (Clonar lista).
    private sealed record PlanRequest(CopyJob Job, IReadOnlyList<string> Paths, IReadOnlyList<(string Source, string Relative)>? Fixed = null);

    /// <summary>Encola una petición para planificarla en segundo plano. No bloquea.</summary>
    internal void Enqueue(CopyJob job, IEnumerable<string> paths, IReadOnlyList<(string Source, string Relative)>? fixedItems = null)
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
        if (!_plans.Writer.TryWrite(new PlanRequest(job, list, fixedItems)))
            PlanDropped(job);
    }

    private async Task RunPlannerAsync(CancellationToken ct)
    {
        await Task.Yield();
        try
        {
            await foreach (var request in _plans.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                // Un plan malo no puede llevarse por delante al planificador ni dejar el trabajo colgado.
                try
                {
                    await WaitForDeletesAsync(request.Job.Targets, ct).ConfigureAwait(false);
                    Plan(request);
                    ReportClear("planificador");
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    ReportFault("planificador", e);
                    PlanDropped(request.Job);
                }
            }
        }
        catch (OperationCanceledException) { /* cierre normal */ }
    }

    /// <summary>Espera a que terminen los borrados en curso de esos destinos: el plan ve el disco ya borrado.</summary>
    private Task WaitForDeletesAsync(IReadOnlyList<Target> targets, CancellationToken ct)
    {
        List<Task> waits;
        lock (Sync) waits = [.. targets.Select(t => t.DeletesDone?.Task).OfType<Task>()];
        return waits.Count == 0 ? Task.CompletedTask : Task.WhenAll(waits).WaitAsync(ct);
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
        // Clonar lista: cada fichero ya trae su ruta en el destino; se lee solo del original.
        var fixedRelative = new Dictionary<SourceFile, string>(ReferenceEqualityComparer.Instance);
        foreach (var (source, relative) in request.Fixed ?? [])
        {
            var info = new FileInfo(source);
            if (!info.Exists) { failures.Add((source, "No existe el origen.")); continue; }
            var file = new SourceFile(info.FullName, info.Length, info.LastWriteTimeUtc, VolumeFor(info.FullName), null);
            files.Add(file);
            fixedRelative[file] = relative;
        }
        files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.FullPath, b.FullPath));

        // Diferencias, Espejo, Sincronización: primero se borra y se mueve (fuera del candado: es disco),
        // y después se copia lo que falte. Si algún origen no se pudo recorrer, no se borra nada:
        // faltaría en lo tirado y se tomaría por sobrante.
        var mode = job.Options.Mode;
        var synced = mode == CopyMode.Copy ? null
            : job.Targets.ToDictionary(t => t, t => failures.Count > 0
                ? (Work: SyncRefused(t, "No se pudo recorrer todo el origen: no se borra nada."), Done: default)
                : SyncTarget(t, request.Paths, files, job.Options, VolumeFor));

        lock (Sync)
        {
            foreach (var (path, reason) in failures)
            {
                job.PlanFailures++;
                _hub.Publish(new ItemFailed(job.Id, path, reason));
            }

            foreach (var target in job.Targets)
            {
                HashSet<string>? moved = null;
                if (synced is not null)
                {
                    var (work, done) = synced[target];
                    if (work.Refused is { } refused)
                    {
                        job.PlanFailures++;
                        _hub.Publish(new ItemFailed(job.Id, target.Root, refused));
                        continue;   // ese destino no se toca
                    }
                    moved = PublishSync(job, target, done);
                    if (mode == CopyMode.Differences) continue;
                }
                var free = Planner.FreeSpace(target.Root);
                var reserved = target.Deliveries.TotalBytes - target.Deliveries.CompletedBytes;
                // Cada destino con su estructura: el cliente puede dar una distinta a cada uno.
                var structure = StructureFor(job.Options, target);

                foreach (var file in files)
                {
                    var relative = fixedRelative.TryGetValue(file, out var cloned) ? cloned
                        : StructureResolver.Relative(file, structure, job.Options.OnlyFiles);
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
                    else if (moved is not null && moved.Contains(destination))
                        Skip(t, "Movido a su sitio en el destino.");
                    else if ((job.Options.SkipIdentical || mode != CopyMode.Copy) && Planner.IsIdentical(file, destination, job.Options.IdenticalTolerance))
                        Skip(t, "Ya está en el destino.");
                    else if (free is long available && reserved + file.Length > available)
                        FailForGood(t, "No hay espacio suficiente en el destino.", countAsOpen: false);
                    else
                    {
                        reserved += file.Length;
                        t.Repeat = IsDelivered(target, relative);
                        // Entregado pero ya no está (borrado fuera y aún sin aviso): deja de contar ya,
                        // y el total vuelve a sumarlo desde ahora como pendiente, no al terminar.
                        if (t.Repeat && target.Deliveries.Contains(relative) && !File.Exists(destination))
                            target.Deliveries.Forget(relative);
                        t.Returning = t.Repeat && !target.Deliveries.Contains(relative);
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
            _journalDirty = true;
        }
        Kick();
    }

    private SyncPlanner.Work SyncRefused(Target target, string reason) => new(target.Root, [], [], [], [], [], reason);

    /// <summary>Calcula y hace el borrado y el movido de un destino. Fuera del candado.</summary>
    private (SyncPlanner.Work Work, SyncDone Done) SyncTarget(Target target, IReadOnlyList<string> paths,
        IReadOnlyList<SourceFile> files, CopyOptions options, Func<string, string> volumeOf)
    {
        var work = ComputeSync(target, paths, files, options, volumeOf);
        if (work.Refused is not null) return (work, default);
        // La memoria del explorador sabe que esto lo borra o mueve el engine, no alguien de fuera.
        var index = target.Index;
        string Rel(string path) => Path.GetRelativePath(work.Root, path);
        var touched = work.Delete.Select(d => Rel(d.Path)).Concat(work.Move.SelectMany(m => new[] { Rel(m.From), Rel(m.To) })).ToList();
        foreach (var rel in touched) index?.Expect(rel);
        var (moved, deleted, failed) = SyncPlanner.Apply(work);
        if (index is not null)
        {
            foreach (var (path, _) in deleted ?? []) index.Removed(Rel(path));
            foreach (var (from, to, _) in moved ?? [])
            {
                index.Removed(Rel(from));
                index.MarkStale(Path.GetDirectoryName(Rel(to)) ?? "");
            }
            foreach (var rel in touched) index.Done(rel);
        }
        return (work, new SyncDone(moved, deleted, failed));
    }

    private SyncPlanner.Work ComputeSync(Target target, IReadOnlyList<string> paths, IReadOnlyList<SourceFile> files,
        CopyOptions options, Func<string, string> volumeOf)
    {
        string root;
        HashSet<string> busy;
        lock (Sync)
        {
            if (!target.IsConnected) return SyncRefused(target, "El destino no está conectado.");
            root = target.Root;
            // Lo que otro trabajo está copiando ahí no se toca.
            busy = _activeDestinations.Keys.ToHashSet(Planner.PathComparer);
        }
        try
        {
            return SyncPlanner.Compute(paths, files, root, StructureFor(options, target), options, volumeOf,
                busy.Contains, Options.CopyEmptyFiles);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return SyncRefused(target, $"No se pudo leer el destino: {e.Message}");
        }
    }

    private readonly record struct SyncDone(
        List<(string From, string To, long Length)>? Moved,
        List<(string Path, long Length)>? Deleted,
        List<(string Path, string Reason)>? Failed);

    /// <summary>Publica lo borrado y movido y lo anota. Devuelve los destinos ya puestos en su sitio. Bajo <see cref="Sync"/>.</summary>
    private HashSet<string> PublishSync(CopyJob job, Target target, SyncDone done)
    {
        var placed = new HashSet<string>(Planner.PathComparer);
        string Rel(string path) => Path.GetRelativePath(target.Root, path);
        foreach (var (from, to, length) in done.Moved ?? [])
        {
            placed.Add(to);
            // Lo movido sigue contando, con su ruta nueva.
            var oldRel = Rel(from);
            var newRel = Rel(to);
            target.Deliveries.Move(oldRel, newRel);
            target.FilesMoved++;
            LogSync(target, HistoryEvent.Moved, newRel, oldRel, length);
            _hub.Publish(new FileMoved(job.Id, target.Id, oldRel, newRel, length));
        }
        foreach (var (path, length) in done.Deleted ?? [])
        {
            // Ya no está: deja de contar en el dispositivo.
            target.Deliveries.Forget(Rel(path));
            target.FilesDeleted++;
            LogSync(target, HistoryEvent.Deleted, Rel(path), "", length);
            _hub.Publish(new FileDeleted(job.Id, target.Id, Rel(path), length));
        }
        foreach (var (path, reason) in done.Failed ?? [])
        {
            job.PlanFailures++;
            LogSync(target, HistoryEvent.Failed, Rel(path), "", 0, reason);
            _hub.Publish(new ItemFailed(job.Id, path, reason));
        }
        return placed;
    }

    private void LogSync(Target target, HistoryEvent what, string path, string source, long size, string? reason = null) =>
        _history?.Add(new HistoryEntry(DateTime.UtcNow, what, target.SessionId, target.Root, target.Identity.Values, target.Labels,
            path, source, size, false, 0, reason));

    /// <summary>
    /// Lo que haría una tirada con <see cref="CopyOptions.Mode"/> en cada destino, sin tocar nada: qué
    /// se borraría, qué se movería y qué se copiaría. Para confirmar antes, porque borrar no se deshace.
    /// Recorre el origen y el destino: llamar fuera del hilo de la interfaz.
    /// </summary>
    public IReadOnlyList<SyncPlan> PlanSync(IEnumerable<string> paths, IEnumerable<Target> to, CopyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var list = paths.ToList();
        var mounts = VolumeOf is null ? Volumes.Mounts() : [];
        string VolumeFor(string path) => VolumeOf?.Invoke(path) ?? Volumes.Of(path, mounts);
        var files = Planner.Expand(list, VolumeFor);
        return [.. to.Distinct().Select(target =>
        {
            var work = ComputeSync(target, list, files, options, VolumeFor);
            string Rel(string path) => Path.GetRelativePath(work.Root, path);
            var copy = options.Mode == CopyMode.Copy
                ? files.Select(f => new SyncFile(StructureResolver.Relative(f, StructureFor(options, target), options.OnlyFiles), f.Length))
                : work.Copy.Select(f => new SyncFile(StructureResolver.Relative(f, StructureFor(options, target), options.OnlyFiles), f.Length));
            return new SyncPlan(target.Id, work.Root, [.. work.Scopes.Select(Rel)],
                [.. work.Delete.Select(d => new SyncFile(Rel(d.Path), d.Length))],
                [.. work.Move.Select(m => new SyncMove(Rel(m.From), Rel(m.To), m.Length))],
                work.Refused is null ? [.. copy] : [], work.Refused);
        })];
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
        t.Writing = true;
        t.StartedUtc = DateTime.UtcNow;
        t.Target.LastProgressUtc = DateTime.UtcNow;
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
            // Se cambió de lector mientras se leía: este intento lee lo que ya abrió, pero el fichero
            // queda apuntando al nuevo origen para los siguientes.
            if (!Planner.PathComparer.Equals(t.File.FullPath, fresh.FullPath)) return fresh;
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
        if (t.CountsAsNew) t.Target.AddRunningBytes(bytes);
        t.Target.AddWritten(bytes);
    }

    internal void OnCompleted(Transfer t)
    {
        bool idle;
        lock (Sync)
        {
            LeaveRunning(t);
            t.State = TransferState.Completed;
            var deliveries = t.Target.Deliveries;
            Deliver(t);
            t.Job.Open--;
            deliveries.Sample.Add((RelativeOf(t), t.File.Length));
            deliveries.TrimSample();
            Forget(t);
            _journalDirty = true;
            LogHistory(t, HistoryEvent.Copied);
            _hub.Publish(new FileCompleted(t.Info, t.Repeat));
            idle = !t.Target.HasOpenWork;
            if (!idle) t.Job.TryFinish(_hub);
        }
        if (!idle) return;
        // Era lo último de este dispositivo: se quita su marca ANTES de dar el trabajo por terminado,
        // así nunca queda en la memoria del cliente aunque la retire en cuanto termina.
        CleanLeftovers(t.Target);   // parciales viejos (dañados o sin borrar): se intenta otra vez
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
            // Quitado de la lista de trabajo: el usuario lo sacó del trabajo, no lo dejó a medias. No
            // cuenta en lo que se ve de la tirada (el destino acaba «terminado», no «cancelado»).
            if (!t.RemovedFromWork)
            {
                t.Target.CancelledRecentFiles++;
                t.Target.CancelledRecentBytes += t.File.Length;
            }
            // Quitado de la lista de trabajo: no se recuerda como cancelado (los contadores sí lo cuentan).
            if (!t.RemovedFromWork)
            {
                var log = t.Target.CancelledLog;
                log.Add((t.Id, RelativeOf(t), t.File.Length));
                if (log.Count > CancelledKept) log.RemoveAt(0);
            }
            t.Job.Open--;
            Forget(t);
            _journalDirty = true;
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
    /// ya. Si el dispositivo ya no está, el fichero espera a que vuelva sin gastar reintentos.
    /// Si no, antes de contar el intento se comprueba un momento el dispositivo: al desconectarlo,
    /// el error de escritura llega antes de que la unidad desaparezca. Agotados los reintentos,
    /// falla, pero no se pierde: se vuelve a copiar si ese dispositivo se desconecta o vuelve.
    /// </summary>
    internal void OnAttemptFailed(Transfer t, Exception error)
    {
        var gone = !t.Target.IsConnected || !t.Target.RootExists;
        var permanent = Errors.Permanent(error);
        lock (Sync)
        {
            if (t.IsTerminal) return;
            if (t.IsCancelled) { OnCancelled(t); return; }
            if (t.State == TransferState.Running) LeaveRunning(t);

            if (gone)
            {
                WaitForDevice(t);
            }
            else if (permanent is not null)
            {
                Count(t, -1);
                FailForGood(t, permanent, countAsOpen: true);
            }
            else
            {
                t.State = TransferState.Pending;   // fuera de la cola mientras se comprueba el dispositivo
                Track(ProbeThenRetryAsync(t, error));
                return;
            }
        }
        Kick();
    }

    /// <summary>El dispositivo no está: el fichero espera en su cola, sin gastar reintentos, a que vuelva. Bajo <see cref="Sync"/>.</summary>
    private void WaitForDevice(Transfer t)
    {
        MarkDisconnected(t.Target);
        t.State = TransferState.Pending;
        Enqueue(t);
        _hub.Publish(new FileRequeued(t.Info, "Dispositivo desconectado: se copiará entero al volver."));
    }

    /// <summary>Cuánto se vigila el dispositivo tras un error antes de contarlo como intento.</summary>
    internal TimeSpan DeviceProbeWindow { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Tras un error de escritura: vigila el dispositivo durante <see cref="DeviceProbeWindow"/>.
    /// Si deja de responder, es una desconexión; si sigue bien, cuenta el intento y reintenta
    /// (tras su espera) o falla. Nunca lanza.
    /// </summary>
    private async Task ProbeThenRetryAsync(Transfer t, Exception error)
    {
        try
        {
            var delays = t.Job.Options.RetryDelays;
            var delay = delays.Count == 0 ? TimeSpan.Zero : delays[Math.Min(t.Attempts + 1, delays.Count) - 1];
            var until = DateTime.UtcNow + DeviceProbeWindow;
            while (true)
            {
                if (!await RespondsAsync(t.Target).ConfigureAwait(false))
                {
                    lock (Sync)
                    {
                        if (t.State != TransferState.Pending || t.Queued) return;   // cancelado mientras
                        WaitForDevice(t);
                    }
                    Kick();
                    return;
                }
                if (DateTime.UtcNow >= until) break;
                await Task.Delay(200, _shutdown.Token).ConfigureAwait(false);
            }

            lock (Sync)
            {
                if (t.State != TransferState.Pending || t.Queued) return;
                if (!t.Target.IsConnected) { WaitForDevice(t); }
                else if (++t.Attempts <= t.Job.Options.Retries)
                {
                    _hub.Publish(new FileRetrying(t.Info, t.Attempts, error.Message));
                    // La espera del reintento cuenta desde aquí: la comprobación del dispositivo va antes.
                    if (delay <= TimeSpan.Zero) Enqueue(t);
                    else Track(RequeueAfterAsync(t, delay));
                }
                else
                {
                    Count(t, -1);
                    t.Transient = true;
                    FailForGood(t, error.Message, countAsOpen: true);
                }
            }
            Kick();
        }
        catch (OperationCanceledException)
        {
            OnCancelled(t);   // el engine se cierra
        }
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

    /// <summary>¿Responde el dispositivo? Con tope: un dispositivo medio desconectado puede no contestar.</summary>
    private static async Task<bool> RespondsAsync(Target target)
    {
        var probe = Task.Run(target.Responds);
        try { return await probe.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch (TimeoutException) { return false; }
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
        // Se corta la E/S que aún espera al dispositivo: sus ficheros se cierran y no quedan bloqueados.
        // Fuera del candado (ver la regla en PauseGate).
        var offline = target.Offline;
        Track(Task.Run(offline.Cancel));
        // Lo que falló antes de notar la desconexión seguramente falló por ella: espera a que vuelva.
        RetryFailed(target);
    }

    /// <summary>
    /// Vuelve a poner en cola lo que falló hacia este dispositivo por un error no definitivo. Se
    /// copia entero cuando el dispositivo esté. Bajo <see cref="Sync"/>.
    /// </summary>
    private void RetryFailed(Target target, bool all = false)
    {
        var retry = target.Failed.Where(t => all || t.Transient).ToList();
        foreach (var t in retry)
        {
            target.Failed.Remove(t);
            target.FilesFailed--;
            // Si otra copia ya va a ese mismo fichero, esa manda: este deja de contar como fallido.
            if (_activeDestinations.ContainsKey(t.DestinationPath)) continue;
            t.State = TransferState.Pending;
            t.Attempts = 0;
            t.Transient = false;
            Count(t, +1);
            t.Job.Open++;   // si el trabajo ya había terminado, el fichero se copia igual
            _transfers[t.Id] = t;
            _activeDestinations[t.DestinationPath] = t;
            Enqueue(t);
            _journalDirty = true;
            _hub.Publish(new FileRequeued(t.Info, all ? "Copiar ficheros con errores." : "Falló con el dispositivo: se vuelve a copiar."));
        }
    }

    internal void RetryFailedManually(Target target)
    {
        lock (Sync) RetryFailed(target, all: true);
        Kick();
    }

    /// <summary>Un parcial no se pudo borrar (el dispositivo no estaba): se borra al volver. Bajo <see cref="Sync"/> o fuera.</summary>
    internal void NoteLeftover(Transfer t, FileWriter writer, bool deleted)
    {
        if (!deleted) NoteLeftover(t, writer.PartialPath);
    }

    /// <summary>Un parcial que quedó en el dispositivo (dañado, retenido o sin borrar): se intenta borrar al volver y al terminar.</summary>
    internal void NoteLeftover(Transfer t, string partial)
    {
        lock (Sync) t.Target.Leftovers.Add(Path.GetRelativePath(t.Target.Root, partial));
    }

    /// <summary>Borra los parciales que quedaron en el dispositivo y que ya nadie está escribiendo. Nunca lanza.</summary>
    private void CleanLeftovers(Target target)
    {
        List<string> paths;
        lock (Sync)
        {
            if (!target.IsConnected) return;
            var writing = _transfers.Values.Where(t => t.Target == target && t.State == TransferState.Running)
                .Select(t => t.DestinationPath + FileWriter.PartialExtension).ToHashSet(Planner.PathComparer);
            paths = [.. target.Leftovers.Select(r => Path.Combine(target.Root, r)).Where(p => !writing.Contains(p))];
            target.Leftovers.Clear();
        }
        foreach (var path in paths)
        {
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* se queda: nunca parece completo */ }
        }
    }

    /// <summary>Sigue una tarea de fondo: el cierre del engine la espera y su fallo se registra.</summary>
    private void Track(Task task)
    {
        lock (_markerTasks)
        {
            _markerTasks.RemoveAll(x => x.IsCompleted);
            _markerTasks.Add(task);
        }
        ObserveFault(task, "fondo");
    }

    /// <summary>Observa una tarea sin añadirla al cierre: si falla, queda registrado y no se pierde.</summary>
    private void ObserveFault(Task task, string component)
    {
        _ = task.ContinueWith(
            t =>
            {
                var error = t.Exception?.GetBaseException();
                if (error is not null) ReportFault(component, error);
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    // ───────── salud y supervisión ─────────

    /// <summary>Salud actual. Nunca lanza.</summary>
    internal EngineHealthInfo Health
    {
        get
        {
            lock (_healthSync)
            {
                if (_shutdown.IsCancellationRequested)
                    return new EngineHealthInfo(EngineHealth.Stopped, null, null, _faultCount, _healthSinceUtc);
                if (_faults.Count == 0)
                    return new EngineHealthInfo(EngineHealth.Healthy, null, null, _faultCount, _healthSinceUtc);
                string? component = null, reason = null;
                foreach (var fault in _faults) { component = fault.Key; reason = fault.Value; break; }
                var state = DateTime.UtcNow - _healthSinceUtc < TimeSpan.FromSeconds(5)
                    ? EngineHealth.Recovering
                    : EngineHealth.Degraded;
                return new EngineHealthInfo(state, component, reason, _faultCount, _healthSinceUtc);
            }
        }
    }

    /// <summary>Apunta un fallo de un servicio. No lanza y no toca la E/S.</summary>
    private void ReportFault(string component, Exception error)
    {
        lock (_healthSync)
        {
            if (_faults.Count == 0) _healthSinceUtc = DateTime.UtcNow;
            _faults[component] = error.GetBaseException().Message;
            _faultCount++;
        }
    }

    /// <summary>El servicio volvió a responder: se borra su fallo.</summary>
    private void ReportClear(string component)
    {
        lock (_healthSync)
        {
            if (_faults.Remove(component) && _faults.Count == 0) _healthSinceUtc = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Envuelve un bucle de fondo: captura cualquier fallo, lo registra, espera con backoff y lo
    /// reinicia. Solo termina cuando el engine se cierra. Un bucle no puede morir en silencio.
    /// </summary>
    private async Task SuperviseAsync(string component, Func<CancellationToken, Task> body, CancellationToken ct)
    {
        var backoff = TimeSpan.FromMilliseconds(200);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await body(ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) break;
                ReportFault(component, new InvalidOperationException($"{component} terminó sin que el engine se cerrara."));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                ReportFault(component, e);
            }

            try { await Task.Delay(backoff, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            backoff = TimeSpan.FromMilliseconds(Math.Min(backoff.TotalMilliseconds * 2, 5000));
        }
    }

    // ───────── sondas con plazo ─────────

    private enum ProbeResult { Alive, Dead, Unknown }

    /// <summary>Cuánto puede tardar una sonda de dispositivo antes de darla por colgada.</summary>
    internal TimeSpan ProbeTimeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Cuánto se espera antes de volver a sondear un dispositivo que se colgó.</summary>
    internal TimeSpan ProbeBackoff { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Solo para tests: ticks de reconexión completados (para probar que una sonda no lo para).</summary>
    internal int ReconnectTicks { get; private set; }

    /// <summary>
    /// Comprueba una condición del dispositivo fuera del bucle de fondo y con plazo. Una ruta muerta
    /// no bloquea al engine: se abandona la sonda y se cuarentena.
    /// </summary>
    private async Task<ProbeResult> ProbeAsync(Func<bool> probe, CancellationToken ct)
    {
        var task = Task.Run(probe, CancellationToken.None);
        try
        {
            return await task.WaitAsync(ProbeTimeout, ct).ConfigureAwait(false) ? ProbeResult.Alive : ProbeResult.Dead;
        }
        catch (TimeoutException)
        {
            ObserveFault(task, "sonda de dispositivo");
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
            return (true, await task.WaitAsync(ProbeTimeout, ct).ConfigureAwait(false));
        }
        catch (TimeoutException)
        {
            ObserveFault(task, "sonda de dispositivo");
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
            _journalDirty = true;
        }
        // Reconocido por su marca, la tiene; si no, se reescribirá antes del próximo fichero.
        target.MarkerOnDisk = how == "marca";
        target.Offline = new CancellationTokenSource();   // la vieja no se libera: puede estar cancelándose
        target.SetConnected(true);
        _hub.Publish(new TargetReconnected(target.Id, oldRoot, newRoot, how));
        RetryFailed(target);
    }

    /// <summary>Tras reenganchar: se borran sus parciales viejos y se despierta a quien tenga su trabajo (fuera del candado).</summary>
    private void AfterReattach(Target target)
    {
        CleanLeftovers(target);
        SkipRestoredDone(target);
        Kick();
    }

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
                if (other.Deliveries.FilesTotal + other.FilesSkipped + other.FilesFailed > 0 || other.Running.Count > 0)
                    throw new InvalidOperationException($"En '{full}' ya hay otro destino con trabajo.");
                _targets.Remove(other);
                other.IsolatedBudget?.Pool.Clear();   // ese destino ya no existe: su RAM no se retiene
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
        target.Deliveries.Sample.Any(c =>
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
                // Un fallo (o una ruta muerta) no puede parar la reconexión de los demás.
                try
                {
                    await ReconnectTickAsync(ct).ConfigureAwait(false);
                    ReportClear("reconexión");
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    ReportFault("reconexión", e);
                }
            }
        }
        catch (OperationCanceledException) { /* cierre normal */ }
    }

    /// <summary>
    /// Un tick de reconexión: sondea los dispositivos con plazo (una ruta muerta se abandona, no
    /// bloquea), marca desconectados y reengancha los que volvieron con su marca.
    /// </summary>
    private async Task ReconnectTickAsync(CancellationToken ct)
    {
        List<Target> all;
        var now = DateTime.UtcNow;
        lock (Sync) all = [.. _targets];

        var probes = new List<Task<(Target Target, ProbeResult Result)>>(all.Count);
        foreach (var target in all)
        {
            var blocked = false;
            lock (Sync) blocked = _probeBackoff.TryGetValue(target, out var until) && until > now;
            probes.Add(blocked
                ? Task.FromResult((target, ProbeResult.Unknown))
                : ProbeTargetAsync(target, ct));
        }
        var results = await Task.WhenAll(probes).ConfigureAwait(false);

        var alive = new HashSet<Target>();
        List<Target> reconnected = [];
        foreach (var (target, result) in results)
        {
            lock (Sync)
            {
                if (!_targets.Contains(target)) continue;
                if (result == ProbeResult.Alive)
                {
                    alive.Add(target);
                    if (!target.IsConnected) reconnected.Add(target);
                }
                else if (result == ProbeResult.Dead && target.IsConnected)
                {
                    // La raíz ya no está: se da por desconectado y su E/S se corta. El resto sigue.
                    MarkDisconnected(target);
                }
                // Unknown (la sonda tardó): un dispositivo lento o saturado no es uno desconectado.
                // Se deja como está; si su escritura de verdad se colgó, lo corta la sonda de atasco.
            }
        }

        try { WatchDevices(alive); }
        catch (Exception e) when (e is not OperationCanceledException) { ReportFault("watcher", e); }

        foreach (var target in reconnected)
        {
            var root = target.Root;
            var (markerOk, marker) = await ProbeValueAsync(() => SessionMarker.Read(root), ct).ConfigureAwait(false);
            if (!markerOk) continue;

            var hadMarker = target.Config.SessionMarker && !target.MarkerFailed;
            var same = marker == target.SessionId;
            if (!same)
            {
                if (marker is not null || hadMarker) continue;
                var (evidenceOk, evidence) = await ProbeValueAsync(() => HasEvidence(target, root), ct).ConfigureAwait(false);
                same = evidenceOk && evidence;
            }
            if (!same) continue;

            lock (Sync)
            {
                if (target.IsConnected || !_targets.Contains(target)) continue;
                Reattach(target, root, marker is null ? "ruta" : "marca");
            }
            AfterReattach(target);
        }

        ReconnectTicks++;
    }

    /// <summary>Sondea un destino con plazo y recuerda un tiempo de espera si quedó colgado.</summary>
    private async Task<(Target Target, ProbeResult Result)> ProbeTargetAsync(Target target, CancellationToken ct)
    {
        var result = await ProbeAsync(() => target.RootExists, ct).ConfigureAwait(false);
        lock (Sync)
        {
            if (result == ProbeResult.Unknown) _probeBackoff[target] = DateTime.UtcNow + ProbeBackoff;
            else _probeBackoff.Remove(target);
        }
        return (target, result);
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
        // Al cerrar el engine, lo que queda se cancela, pero sigue pendiente en el diario: la marca se
        // queda para reconocer el dispositivo al continuar.
        if (_shutdown.IsCancellationRequested) return;
        lock (target.MarkerLock)
        {
            bool open;
            lock (Sync) open = target.HasOpenWork;
            // Con ficheros fallidos que se copiarán al volver, la marca se queda: es la que lo reconoce.
            lock (Sync) open |= target.Failed.Any(f => f.Transient);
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

    /// <summary>
    /// Con trabajo en curso: si el pool retiene más de lo que se está usando, se vacía y se
    /// devuelve al sistema. Así la RAM baja cuando un destino termina aunque otro siga copiando.
    /// </summary>
    private void MaintainMemory(long inUse)
    {
        var retained = RetainedRam();
        if (retained <= MaintainMinRetained || retained <= inUse) return;
        ReleaseIdleRam();
        BlockPool.ReleaseToSystem();
    }

    /// <summary>Solo para tests: ejecuta la devolución de RAM que haría la telemetría con trabajo en curso.</summary>
    internal void MaintainMemoryForTest(long inUse) => MaintainMemory(inUse);

    /// <summary>Bytes que los pools guardan libres ahora mismo (no es RAM en uso).</summary>
    internal long RetainedRam()
    {
        lock (Sync)
            return SharedBudget.Pool.RetainedBytes
                + _targets.Sum(t => t.IsolatedBudget?.Pool.RetainedBytes ?? 0);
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
            // El escritor terminó: su RAM guardada se suelta ya, sin esperar a que el engine entero
            // se quede sin trabajo. Así varios dispositivos no acumulan búferes ociosos.
            worker.Budget.Pool.Clear();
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
        t.Writing = false;
        t.Target.Running.Remove(t);
        var written = t.ResetBytes();
        if (t.CountsAsNew) t.Target.AddRunningBytes(-written);
    }

    /// <summary>
    /// Suma (+1) o quita (−1) un fichero abierto de los contadores de su destino. Una recopia va
    /// aparte: no es una entrega nueva. Bajo <see cref="Sync"/>.
    /// </summary>
    private static void Count(Transfer t, int sign)
    {
        if (!t.CountsAsNew)
        {
            t.Target.RepeatsOpen += sign;
            t.Target.RepeatBytesOpen += sign * t.File.Length;
        }
        else
        {
            t.Target.Deliveries.Plan(sign, t.File.Length);
        }
    }

    /// <summary>La estructura de un destino en un trabajo: la que diga el cliente para él, o la general.</summary>
    private static Structure StructureFor(CopyOptions options, Target target) =>
        options.StructureOf?.Invoke(target) ?? options.Structure;

    /// <summary>Ruta del fichero dentro de su destino (la clave del registro de entregados).</summary>
    private static string RelativeOf(Transfer t) => Path.GetRelativePath(t.Target.Root, t.DestinationPath);

    /// <summary>
    /// ¿Esa ruta del destino ya se entregó en la sesión? Una ruta cuenta como una sola entrega: si se
    /// vuelve a copiar (desde otro origen, o con otra fecha u otro tamaño) se reemplaza, pero nunca
    /// se cuenta ni se cobra dos veces. Bajo <see cref="Sync"/>.
    /// </summary>
    private static bool IsDelivered(Target target, string relative) => target.Deliveries.WasDelivered(relative);

    /// <summary>
    /// Anota la entrega y la cuenta en el dispositivo. Una recopia de algo que se borró mientras
    /// tanto (o antes de planificar) vuelve a contar como presente, sin cobrarse otra vez: así los
    /// contadores dicen lo que hay en el disco aunque el borrado y la copia lleguen en cualquier
    /// orden. Bajo <see cref="Sync"/>.
    /// </summary>
    private static void Deliver(Transfer t)
    {
        var deliveries = t.Target.Deliveries;
        if (t.Repeat)
        {
            Count(t, -1);   // una recopia no es una entrega nueva: sale de lo abierto
            t.Target.FilesRecopied++;
            t.Target.RecopiedBytes += t.File.Length;
            // Vuelve a estar en el dispositivo: si ya se contaba como pendiente (Returning), Count lo
            // acaba de quitar y aquí se cuenta como presente; si se borró a mitad, entra ahora.
            if (deliveries.Record(RelativeOf(t), t.File, DateTime.UtcNow)) deliveries.Arrive(t.File.Length);
        }
        else
        {
            deliveries.Complete(t.File.Length);
            deliveries.Record(RelativeOf(t), t.File, DateTime.UtcNow);
        }
        // La memoria del explorador lo ve sin leer el disco.
        t.Target.Index?.FileWritten(t.DestinationPath, t.File.Length);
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
        t.FailReason = reason;
        t.Target.FilesFailed++;
        t.Target.Failed.Add(t);
        if (countAsOpen) t.Job.Open--;
        Forget(t);
        _journalDirty = true;
        LogHistory(t, HistoryEvent.Failed, reason);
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

    /// <summary>Solo para tests: se ejecuta en cada tick; si lanza, el tick se salta sin matar el bucle.</summary>
    internal Action? TestTelemetryTick { get; set; }

    /// <summary>Solo para tests: cada cuánto se devuelve RAM mientras hay trabajo.</summary>
    internal TimeSpan MaintenanceInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Solo para tests: retenido mínimo para vaciar el pool en plena copia.</summary>
    internal long MaintainMinRetained { get; set; } = 64.MB();

    private async Task RunTelemetryAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Options.TelemetryInterval);
        var idleSince = DateTime.UtcNow;
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                // Un tick malo no puede dejar al engine sin velocidad, sin ETA ni sin liberar RAM.
                try
                {
                    TestTelemetryTick?.Invoke();
                    TickTelemetry(ref idleSince);
                    ReportClear("telemetría");
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    ReportFault("telemetría", e);
                }
            }
        }
        catch (OperationCanceledException) { /* cierre normal */ }
    }

    private void TickTelemetry(ref DateTime idleSince)
    {
        var inUse = EngineRamInUse();
        if (inUse > 0)
        {
            idleSince = DateTime.UtcNow;
            // Mientras hay trabajo: si el pool guarda más de lo que se usa (porque un destino ya
            // terminó), se devuelve al sistema aunque otro siga copiando. No se espera a que el
            // engine entero quede ocioso: con un disco aún copiando, eso no llega nunca.
            if (DateTime.UtcNow - _lastMaintenanceUtc >= MaintenanceInterval)
            {
                _lastMaintenanceUtc = DateTime.UtcNow;
                MaintainMemory(inUse);
            }
        }
        else if (DateTime.UtcNow - idleSince > TimeSpan.FromSeconds(2) && ReleaseIdleRam())
        {
            BlockPool.ReleaseToSystem();
        }

        if (_journalDirty && DateTime.UtcNow - _journalWritten >= JournalDelay) SaveJournal();

        List<ReaderStats> readerStats;
        lock (Sync) readerStats = [.. _readerStats.Values];
        foreach (var stats in readerStats) stats.UpdateSpeed(Options.TelemetryInterval, Options.SpeedWindow);
        lock (Sync)
        {
            foreach (var target in _targets)
            {
                target.UpdateSpeed(Options.TelemetryInterval,
                    writing: target.Running.Count > 0,
                    paused: !target.CanWork,
                    idle: target.Running.Count == 0 && target.Deliveries.FilesDone == target.Deliveries.FilesTotal,
                    window: Options.SpeedWindow);
                // Una escritura que no avanza: ¿sigue ahí el dispositivo? Si no, se corta.
                if (target.CanWork && !target.Probing && target.Running.Any(r => r.Writing)
                    && DateTime.UtcNow - target.LastProgressUtc > StallProbeAfter)
                {
                    target.Probing = true;
                    Track(ProbeStalledAsync(target));
                }
            }
        }
    }

    /// <summary>Tiempo sin escribir nada tras el que se comprueba si el dispositivo sigue ahí.</summary>
    internal TimeSpan StallProbeAfter { get; set; } = TimeSpan.FromSeconds(8);

    /// <summary>Un destino lleva rato sin escribir: si su dispositivo no responde, se da por desconectado. Nunca lanza.</summary>
    private async Task ProbeStalledAsync(Target target)
    {
        try
        {
            var responds = await RespondsAsync(target).ConfigureAwait(false);
            lock (Sync)
            {
                target.LastProgressUtc = DateTime.UtcNow;
                if (!responds) MarkDisconnected(target);
            }
        }
        finally
        {
            lock (Sync) target.Probing = false;
        }
    }

    // ───────── diario de la sesión ─────────

    private readonly Lock _journalLock = new();
    private volatile bool _journalDirty;
    private volatile bool _journalClosed;
    private DateTime _journalWritten = DateTime.MinValue;

    /// <summary>Margen entre escrituras del diario: con muchos ficheros pequeños no se escribe en cada uno.</summary>
    internal TimeSpan JournalDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Lo que le queda a cada destino, para el diario. Null si no queda nada.</summary>
    public JournalSession? GetJournal()
    {
        lock (Sync)
        {
            var targets = new List<JournalTarget>();
            foreach (var target in _targets)
            {
                var open = _transfers.Values.Where(t => t.Target == target).Concat(target.Failed.Where(f => f.Transient))
                    .OrderBy(t => t.Id).Select(FileOf).ToList();
                var failed = target.Failed.Where(f => !f.Transient).OrderBy(t => t.Id).Select(FileOf).ToList();
                if (open.Count + failed.Count == 0) continue;
                targets.Add(new JournalTarget(target.SessionId, target.Root, target.Identity.Values, JournalConfig.Of(target.Config),
                    target.MarkerFailed, [.. target.Deliveries.All], open, failed, target.Labels));
            }
            return targets.Count == 0 ? null : new JournalSession(DateTime.UtcNow, targets);
        }

        static JournalFile FileOf(Transfer t) =>
            new(t.File.FullPath, t.File.Length, t.File.LastWriteUtc, Path.GetRelativePath(t.Target.Root, t.DestinationPath));
    }

    /// <summary>Escribe el diario (o lo borra si no queda nada). Nunca lanza: el diario no puede parar la copia.</summary>
    private void SaveJournal(bool closing = false)
    {
        if (Options.JournalPath is not { } path) return;
        lock (_journalLock)
        {
            if (_journalClosed) return;
            if (closing) _journalClosed = true;
            _journalDirty = false;
            _journalWritten = DateTime.UtcNow;
            try
            {
                var journal = GetJournal();
                if (journal is null) File.Delete(path);
                else journal.Write(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _journalDirty = true;   // se intenta de nuevo en el próximo margen
            }
        }
    }

    /// <summary>
    /// Continúa una sesión de un diario (tras un apagón o una sesión guardada). Cada destino vuelve
    /// con su misma sesión, lo entregado y su cola, y espera desconectado: en cuanto su dispositivo
    /// aparece (con su marca), se reengancha solo. Si ese destino ya está en el engine, su cola se le
    /// suma. Lo que ya está completo en el dispositivo no se vuelve a copiar.
    /// Devuelve el trabajo con lo restaurado, o null si no había nada.
    /// </summary>
    public CopyJob? Restore(JournalSession session, CopyOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        options ??= new CopyOptions();
        var mounts = VolumeOf is null ? Volumes.Mounts() : [];
        string VolumeFor(string path) => VolumeOf?.Invoke(path) ?? Volumes.Of(path, mounts);

        // Dónde está ahora cada dispositivo: su marca lo dice. Puede que el cliente ya lo registrara
        // al arrancar como destino nuevo (vacío), en su ruta de antes o en otra.
        List<string> roots;
        lock (Sync) roots = [.. session.Targets.Select(e => NormalizeRoot(e.Root)), .. _targets.Where(IsEmptyConnected).Select(t => t.Root)];
        var markers = roots.Distinct(Planner.PathComparer)
            .Select(r => (Root: r, Marker: Directory.Exists(r) ? SessionMarker.Read(r) : null))
            .Where(m => m.Marker is not null).ToList();
        // Sin marca (terminó justo antes del apagón y la quitó): en su ruta, sin marca de otra sesión
        // y con sus ficheros ya completos.
        foreach (var entry in session.Targets)
        {
            var root = NormalizeRoot(entry.Root);
            if (markers.Any(m => m.Marker == entry.SessionId) || !Directory.Exists(root) || SessionMarker.Read(root) is not null) continue;
            var evidence = entry.Delivered.Any(d => IsComplete(new SourceFile(d.SourcePath, d.Length, d.SourceLastWriteUtc, "", null), Path.Combine(root, d.RelativePath)))
                || entry.Pending.Any(f => IsComplete(new SourceFile(f.Source, f.Length, f.LastWriteUtc, "", null), Path.Combine(root, f.Destination)));
            if (evidence) markers.Add((root, entry.SessionId));
        }

        // Lo que ya está completo en el dispositivo (se terminó justo antes del apagón, sin tiempo de
        // anotarlo) no se vuelve a copiar. Se mira antes de encolar: un lector lo cogería al instante.
        Dictionary<Guid, string> present;
        lock (Sync) present = _targets.Where(t => t.IsConnected).ToDictionary(t => t.SessionId, t => t.Root);
        var complete = new HashSet<(Guid, string)>();
        foreach (var entry in session.Targets)
        {
            var root = present.GetValueOrDefault(entry.SessionId) ?? markers.FirstOrDefault(m => m.Marker == entry.SessionId).Root;
            if (root is null) continue;
            foreach (var f in entry.Pending)
                if (IsComplete(new SourceFile(f.Source, f.Length, f.LastWriteUtc, "", null), Path.Combine(root, f.Destination)))
                    complete.Add((entry.SessionId, f.Destination));
        }

        CopyJob job;
        lock (Sync)
        {
            if (_shutdown.IsCancellationRequested) throw new ObjectDisposedException(nameof(CopyEngine));
            var restored = new List<(JournalTarget Entry, Target Target)>();
            foreach (var entry in session.Targets)
            {
                var root = NormalizeRoot(entry.Root);
                var identity = new DeviceIdentity(entry.Identity);
                var target = _targets.FirstOrDefault(t => t.SessionId == entry.SessionId);
                if (target is null)
                {
                    var config = entry.ToConfig();
                    Validate(config);
                    // Con su marca a la vista, está conectado; el destino vacío que se registró ahí sobra.
                    var found = markers.FirstOrDefault(m => m.Marker == entry.SessionId).Root;
                    if (found is not null)
                    {
                        root = found;
                        var empty = _targets.FirstOrDefault(t => Planner.PathComparer.Equals(t.Root, found) && IsEmptyConnected(t));
                        if (empty is not null)
                        {
                            _targets.Remove(empty);
                            empty.IsolatedBudget?.Pool.Clear();   // ese destino ya no existe: su RAM no se retiene
                        }
                    }
                    target = new Target(this, ++_targetIds, root, config, identity, entry.SessionId)
                    {
                        MarkerFailed = entry.MarkerFailed,
                        MarkerOnDisk = found is not null,   // su marca está ahí: se quita al terminar
                        Labels = entry.Labels ?? new Dictionary<string, string>(),
                    };
                    target.SetConnected(found is not null);
                    _targets.Add(target);
                }
                foreach (var d in entry.Delivered) target.Deliveries.Restore(d);
                target.Deliveries.TrimSample();
                restored.Add((entry, target));
            }

            job = new CopyJob(this, Interlocked.Increment(ref _jobIds), [.. restored.Select(r => r.Target).Distinct()], options);
            foreach (var (entry, target) in restored)
            {
                foreach (var f in entry.Pending)
                {
                    var t = RestoredTransfer(job, target, f, VolumeFor);
                    if (_activeDestinations.ContainsKey(t.DestinationPath)) continue;   // ya va hacia ahí
                    job.Transfers.Add(t);
                    t.Repeat = IsDelivered(target, f.Destination);
                    t.Returning = t.Repeat && !target.Deliveries.Contains(f.Destination);
                    t.Restored = true;
                    Count(t, +1);
                    job.Open++;
                    _transfers[t.Id] = t;
                    _activeDestinations[t.DestinationPath] = t;
                    if (target.IsConnected && complete.Contains((entry.SessionId, f.Destination))) CompleteAlreadyThere(t, finish: false);
                    else Enqueue(t);
                }
                foreach (var f in entry.Failed)
                {
                    var t = RestoredTransfer(job, target, f, VolumeFor);
                    job.Transfers.Add(t);
                    t.State = TransferState.Failed;
                    target.FilesFailed++;
                    target.Failed.Add(t);
                }
            }
            _journalDirty = true;
            job.TryFinish(_hub);
            foreach (var target in job.Targets.Where(t => !t.HasOpenWork)) SyncMarkerLater(target);
        }
        Kick();
        return job;
    }

    /// <summary>Un destino conectado sin nada hecho ni pendiente (recién registrado). Bajo <see cref="Sync"/>.</summary>
    private bool IsEmptyConnected(Target t) =>
        t.IsConnected && t.Deliveries.FilesTotal + t.FilesSkipped + t.FilesFailed + t.RepeatsOpen == 0 && t.Running.Count == 0
        && t.Deliveries.Count == 0 && !_transfers.Values.Any(x => x.Target == t);

    private Transfer RestoredTransfer(CopyJob job, Target target, JournalFile f, Func<string, string> volumeOf)
    {
        var source = Path.GetFullPath(f.Source);
        var volume = volumeOf(source);
        var file = new SourceFile(source, f.Length, f.LastWriteUtc, volume, null);
        var destination = Path.GetFullPath(Path.Combine(target.Root, f.Destination));
        return new Transfer(Interlocked.Increment(ref _transferIds), job, target, volume, file, destination);
    }

    /// <summary>
    /// Lo restaurado de un diario que ya está completo en el dispositivo (se terminó justo antes del
    /// apagón, sin tiempo de anotarlo) se da por copiado. Un fichero con su nombre final, su tamaño y
    /// su fecha está completo. E/S fuera del candado. Nunca lanza.
    /// </summary>
    private void SkipRestoredDone(Target target)
    {
        List<Transfer> restored;
        lock (Sync)
        {
            if (!target.IsConnected) return;
            restored = [.. _transfers.Values.Where(t => t.Target == target && t.Restored)];
            foreach (var t in restored) t.Restored = false;   // se mira una sola vez
        }
        var done = restored.Where(t => IsComplete(t.File, t.DestinationPath)).ToList();
        if (done.Count == 0) return;

        bool idle;
        lock (Sync)
        {
            foreach (var t in done)
            {
                if (t.State != TransferState.Pending || !t.Queued) continue;   // ya se está copiando
                Dequeue(t);
                CompleteAlreadyThere(t);
            }
            idle = !target.HasOpenWork;
        }
        if (idle) SyncMarker(target);
    }

    /// <summary>¿Está ese fichero completo en el destino? Su nombre final, su tamaño y su fecha. Nunca lanza.</summary>
    private static bool IsComplete(SourceFile file, string destination)
    {
        try { return Planner.IsIdentical(file, destination, TimeSpan.FromSeconds(2)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>Un fichero restaurado que ya está completo en el dispositivo: se da por copiado sin copiarlo. Bajo <see cref="Sync"/>.</summary>
    /// <param name="t">El fichero, ya contado como abierto.</param>
    /// <param name="finish">Si el trabajo puede terminar ya (no mientras se restaura: faltan ficheros por añadir).</param>
    private void CompleteAlreadyThere(Transfer t, bool finish = true)
    {
        t.State = TransferState.Completed;
        Deliver(t);
        t.Job.Open--;
        Forget(t);
        _journalDirty = true;
        _hub.Publish(new FileCompleted(t.Info, t.Repeat));
        if (!finish) return;
        t.Job.TryFinish(_hub);
        if (!t.Target.HasOpenWork) SyncMarkerLater(t.Target);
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
                $"hechos={t.Deliveries.FilesDone}/{t.Deliveries.FilesTotal} ram={(t.IsolatedBudget?.InUse ?? 0)} " +
                $"escritor={(t.Isolated is null ? "no" : $"cola {t.Isolated.Pending.Count}")}"));
            lines.AddRange(_readers.Values.Select(r => $"Lector {r.Volume} cola={r.Pending.Count} {r.DebugState}"));
            lines.AddRange(_transfers.Values.Select(t =>
                $"T{t.Id} job={t.Job.Id} destino={t.Target.Id} estado={t.State} enCola={t.Queued} " +
                $"intentos={t.Attempts} cancelado={t.IsCancelled} {Path.GetFileName(t.DestinationPath)}"));
            return string.Join(Environment.NewLine, lines);
        }
    }
}
