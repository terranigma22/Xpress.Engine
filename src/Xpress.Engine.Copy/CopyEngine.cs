using System.Threading.Channels;
using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// Motor de copia multi-destino. Se le tiran ficheros sin detenerse: todo se encola y el engine
/// reparte el trabajo. Crea un lector temporal por cada volumen de origen mientras haya algo que
/// leer de él, y escritores temporales para los destinos. No sabe nada de dispositivos.
/// </summary>
public sealed partial class CopyEngine : ICopyEngine, IReconnectHost, ITelemetryHost
{
    // El estado transaccional (destinos, transferencias, rutas ocupadas) y su candado.
    private readonly EngineState _state = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly EventHub _hub = new();
    private readonly HistoryLog _history;
    private readonly SessionJournal _journal;
    // Peticiones de copia: se planifican en segundo plano, en orden de llegada.
    private readonly Channel<PlanRequest> _plans = Channel.CreateUnbounded<PlanRequest>(new() { SingleReader = true });
    private readonly Task _telemetry;
    private readonly Task _planner;
    private readonly Task _watch;

    // Salud de los servicios de fondo y tareas sueltas que el cierre espera.
    private readonly HealthMonitor _health;
    private readonly BackgroundWork _background;
    // Marca de sesión en los dispositivos y vigilancia de desconexiones.
    private readonly SessionMarkerService _markers;
    private readonly ReconnectMonitor _reconnect;
    private readonly ExplorerService _explorer;
    // Lectores compartidos vivos y sus estadísticas (parte del núcleo, bajo Sync).
    private readonly ReaderRegistry _readers;
    private readonly TelemetryService _telemetryService;
    private readonly MoveLedger _moves;
    private readonly IRecycleBin? _recycleBin;

    private CopyEngine(EngineOptions options, ResolvedServices services)
    {
        Clock = services.Clock;
        Timings = services.Timings;
        FileFilter = services.FileFilter;
        PriorityStrategy = services.PriorityStrategy;
        Io = services.Io;
        VolumeResolver = services.VolumeResolver;
        DeviceProbe = services.DeviceProbe;
        _recycleBin = services.RecycleBin;
        _moves = new MoveLedger(_state);
        Texts = Texts.For(options.Culture);
        // Un preset manda: se resuelve para la RAM del equipo y sustituye a los valores sueltos.
        Memory = MemoryManager.Create(options, Timings, IsolatedBudgets, Texts);
        if (options.TelemetryInterval <= TimeSpan.Zero) throw Texts.Error(m => new ArgumentException(m, nameof(options)), MessageCode.TelemetryIntervalPositive);
        if (options.SpeedSamples < 1) throw Texts.Error(m => new ArgumentOutOfRangeException(nameof(options), m), MessageCode.SpeedSamplesPositive);

        Options = options;
        _health = new HealthMonitor(Clock, Texts, _shutdown.Token);
        _background = new BackgroundWork(_health);
        _markers = new SessionMarkerService(Sync, _background, _shutdown.Token);
        _reconnect = new ReconnectMonitor(this, _health, Clock, Timings);
        _readers = new ReaderRegistry(Sync, volume => new SharedReader(this, volume), options.SpeedSamples);
        _explorer = new ExplorerService(this, options, Clock, Io, Texts, _shutdown.Token);
        _journal = new SessionJournal(services.JournalStore, Clock, Timings, GetJournal);
        // El historial de serie se crea aquí, tras validar: si las opciones no valen, no queda un hilo abierto.
        _history = services.HistorySink is { } sink
            ? new HistoryLog(sink, ownsSink: false, Clock)
            : new HistoryLog(options.HistoryDir is { Length: > 0 } dir ? new FileHistorySink(dir) : null, ownsSink: true, Clock);

        _telemetryService = new TelemetryService(this, Memory, _journal, _health, _background, Io, Clock, options, Timings);

        // Los servicios de fondo arrancan los últimos, con todo lo demás ya listo. Se supervisan: si
        // uno falla, se registra y se reinicia. Un bucle nunca puede quedarse muerto en silencio.
        _telemetry = _health.SuperviseAsync("telemetría", _telemetryService.RunAsync, _shutdown.Token);
        _planner = _health.SuperviseAsync("planificador", RunPlannerAsync, _shutdown.Token);
        _watch = _health.SuperviseAsync("reconexión", _reconnect.RunAsync, _shutdown.Token);
    }

    /// <summary>Crea un engine. Sin argumentos, usa los valores por defecto.</summary>
    public static CopyEngine Create(EngineOptions? options = null) => Create(options, services: null);

    /// <summary>
    /// Crea un engine con piezas propias (<see cref="EngineServices"/>). Lo que no se indique usa
    /// la pieza de serie.
    /// </summary>
    public static CopyEngine Create(EngineOptions? options, EngineServices? services) =>
        Build(options ?? new EngineOptions(), services ?? new EngineServices());

    private static CopyEngine Build(EngineOptions options, EngineServices services) => new(options, services.Resolve(options));

    /// <summary>Los textos en el idioma de <see cref="Culture"/>.</summary>
    internal Texts Texts { get; }

    /// <summary>
    /// Idioma de los textos del engine (razones, resultados, excepciones). Empieza en
    /// <see cref="EngineOptions.Culture"/> (null: inglés) y se puede cambiar en caliente, desde
    /// cualquier hilo: lo que se publique después sale en el nuevo idioma; lo ya publicado no cambia.
    /// Null vuelve al inglés. No toca la cultura del proceso ni la de ningún hilo.
    /// </summary>
    public System.Globalization.CultureInfo? Culture
    {
        get => Texts.Culture.Equals(System.Globalization.CultureInfo.InvariantCulture) ? null : Texts.Culture;
        set => Texts.Culture = value ?? System.Globalization.CultureInfo.InvariantCulture;
    }

    /// <summary>
    /// El mensaje de una excepción del engine en el idioma actual (<see cref="Culture"/>), por su
    /// código (<see cref="EngineErrors"/>). Para cualquier otra excepción, su propio mensaje.
    /// </summary>
    public string Describe(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return Texts.Describe(error);
    }

    /// <summary>La hora del engine.</summary>
    internal IClock Clock { get; }

    /// <summary>Tiempos internos (sondas, mantenimiento, diario).</summary>
    internal EngineTimings Timings { get; }

    /// <summary>Puntos de observación de la E/S (solo las pruebas ponen uno propio).</summary>
    internal IEngineIo Io { get; }

    /// <summary>Qué fichero lee ahora cada lector compartido.</summary>
    internal IPriorityStrategy PriorityStrategy { get; }

    /// <summary>Qué se recorre al expandir una carpeta tirada.</summary>
    internal IFileFilter FileFilter { get; }

    /// <summary>A qué volumen pertenece cada ruta de origen.</summary>
    internal IVolumeResolver VolumeResolver { get; }

    /// <summary>Si el dispositivo de un destino está.</summary>
    internal IDeviceProbe DeviceProbe { get; }

    public EngineOptions Options { get; }

    /// <summary>
    /// Eventos del engine. Cada enumeración es un suscriptor nuevo que recibe los eventos desde
    /// que empieza a enumerar: suscríbete antes de copiar.
    /// </summary>
    public IAsyncEnumerable<CopyEvent> Events => _hub.Subscribe(_shutdown.Token);

    public IAsyncEnumerable<CopyEvent> SubscribeEvents(CancellationToken ct = default) => _hub.Subscribe(ct);

    public IReadOnlyList<Target> Targets
    {
        get { lock (Sync) return [.. _state.Targets]; }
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
        if (targets.Count == 0) throw Texts.Error(m => new ArgumentException(m, nameof(to)), MessageCode.NeedTarget);
        lock (Sync)
        {
            if (targets.Any(t => !_state.Targets.Contains(t)))
                throw Texts.Error(m => new ArgumentException(m, nameof(to)), MessageCode.TargetsNotRegistered);
        }
        options ??= new CopyOptions();
        if (options.Retries < 0) throw Texts.Error(m => new ArgumentException(m, nameof(options)), MessageCode.RetriesNegative);
        if (options.RetryDelays is null || options.RetryDelays.Any(d => d < TimeSpan.Zero))
            throw Texts.Error(m => new ArgumentException(m, nameof(options)), MessageCode.RetryDelaysNegative);
        ValidateMove(options);
        // Mover y los modos que borran miran y tocan el destino como carpeta: solo con un driver de carpetas.
        if ((options.Move is not null || options.Mode != CopyMode.Copy)
            && targets.FirstOrDefault(t => !t.Driver.Capabilities.FileSystem) is { } other)
            throw Texts.Error(m => new NotSupportedException(m), MessageCode.DriverNoFileSystem, other.Root);

        var job = new CopyJob(this, _state.NextJobId(), targets, options);
        Enqueue(job, paths, fixedItems);
        return job;
    }

    /// <summary>
    /// «Clonar lista»: da a otros destinos lo mismo que tiene <paramref name="from"/> en la sesión (lo
    /// entregado y lo que tiene en cola), en la misma ruta dentro de cada destino, sin mirar su
    /// estructura. Se lee siempre del origen original; si ya no existe, ese fichero falla
    /// (<see cref="ItemFailed"/>; <see cref="ReasonCode.SourceMoved"/> si se movió): nunca se lee del
    /// dispositivo <paramref name="from"/>. Clonar solo copia: no admite <see cref="CopyOptions.Move"/>.
    /// Lo cancelado y lo fallido no se clona.
    /// </summary>
    public CopyJob Clone(Target from, IEnumerable<Target> to, CopyOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(from);
        var targets = to.Distinct().ToList();
        if (targets.Contains(from)) throw Texts.Error(m => new ArgumentException(m, nameof(to)), MessageCode.CloneSourceIsTarget);
        if (options is { Mode: not CopyMode.Copy }) throw Texts.Error(m => new ArgumentException(m, nameof(options)), MessageCode.CloneOnlyCopy);
        if (options is { Move: not null }) throw Texts.Error(m => new ArgumentException(m, nameof(options)), MessageCode.CloneNoMove);
        List<(string Source, string Relative)> items;
        lock (Sync)
        {
            if (!_state.Targets.Contains(from)) throw Texts.Error(m => new ArgumentException(m, nameof(from)), MessageCode.CloneSourceNotRegistered);
            var list = new Dictionary<string, string>(Planner.PathComparer);
            foreach (var d in from.Work.Deliveries.All) list[d.RelativePath] = d.SourcePath;
            // Lo que tiene en cola o copiándose (lo cancelado y lo fallido ya no está aquí).
            foreach (var t in _state.Transfers.Values.Where(t => t.Target == from)) list[RelativeOf(t)] = t.File.FullPath;
            items = [.. list.Select(e => (e.Value, e.Key))];
        }
        if (items.Count == 0) throw Texts.Error(m => new InvalidOperationException(m), MessageCode.CloneSourceEmpty);
        return Copy([], targets, options, items);
    }

    public async ValueTask DisposeAsync()
    {
        if (_shutdown.IsCancellationRequested) return;
        // Lo pendiente queda en el diario tal cual antes de cerrar: al cerrar, todo se cancela.
        _journal.Save(closing: true);
        await _shutdown.CancelAsync().ConfigureAwait(false);
        _plans.Writer.TryComplete();
        // El lector de fondo de cada índice se para con el engine; no queda nada abierto.
        _explorer.DisposeAll();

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
                loops = [.. _readers.Live.Select(r => r.Loop),
                    .. _state.Targets.Where(t => t.Work.Isolated is not null).Select(t => t.Work.Isolated!.Loop),
                    .. _state.FinishedLoops];
                _state.FinishedLoops.Clear();
            }
            if (loops.Count == 0) break;
            try { await Task.WhenAll(loops).ConfigureAwait(false); }
            catch (OperationCanceledException) { /* cierre normal */ }
        }

        try { await Task.WhenAll(_telemetry, _watch).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* cierre normal */ }

        // Las marcas de sesión pendientes (se ponen o quitan en otro hilo) terminan antes de cerrar.
        // Igual con las tareas de fondo (comprobar un dispositivo, cortar su E/S), que pueden lanzar otras.
        await _background.DrainAsync().ConfigureAwait(false);

        // Lo que quedó en cola o esperando un reintento se cierra como cancelado.
        lock (Sync)
        {
            foreach (var t in _state.Transfers.Values.ToList()) OnCancelled(t);
        }
        await _history.DisposeAsync().ConfigureAwait(false);
        _hub.Complete();
        _shutdown.Dispose();
    }

    // ───────────────────────── interno ─────────────────────────

    /// <summary>El candado del núcleo: colas, estados de transferencia y estadísticas de destinos.</summary>
    internal Lock Sync => _state.Sync;

    /// <summary>Salud actual. Nunca lanza.</summary>
    internal EngineHealthInfo Health => _health.Current;

}
