using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// Un destino registrado en el engine: un dispositivo con su sesión. Se puede pausar y priorizar
/// en caliente. Si se desconecta, sigue aquí con su sesión hasta que vuelva o se cancele.
/// </summary>
public sealed class Target
{
    private readonly CopyEngine _engine;
    private int _priority;
    private long _written;
    private long _lastWritten;
    private volatile string _root;
    private volatile bool _connected = true;

    internal Target(CopyEngine engine, int id, string root, TargetConfig config, DeviceIdentity identity, Guid? sessionId = null)
    {
        SessionId = sessionId ?? Guid.NewGuid();
        _engine = engine;
        Id = id;
        _root = root;
        Config = config;
        IndexDepth = config.IndexDepth;
        Identity = identity;
        IsolatedBudget = config.Read is IsolatedRead read ? new RamBudget(read.MaxRam, read.Chunk) : null;
        LastProgressUtc = engine.Clock.UtcNow;
        // Llega con el engine en pausa general: espera como los demás.
        if (engine.IsPaused) Gate.Pause();
    }

    public int Id { get; }

    /// <summary>Dónde se escribe. Puede cambiar si el dispositivo vuelve con otra ruta.</summary>
    public string Root => _root;

    public TargetConfig Config { get; }

    private volatile IndexDepth _indexDepth;

    /// <summary>
    /// Profundidad de indexado efectiva. Se puede cambiar en caliente
    /// (<see cref="SetIndexDepth"/>); el índice se rehace con la nueva.
    /// </summary>
    public IndexDepth IndexDepth
    {
        get => _indexDepth;
        internal set => _indexDepth = value;
    }

    /// <summary>
    /// Cómo va el indexado de este dispositivo, o null si no indexa o aún no se ha creado.
    /// No lee el disco.
    /// </summary>
    public IndexInfo? IndexState
    {
        get
        {
            DeviceIndex? index;
            lock (_engine.Sync) index = Index;
            return index?.State;
        }
    }

    /// <summary>Cambia la profundidad de indexado y rehace el índice, sin tocar la copia en curso.</summary>
    public void SetIndexDepth(IndexDepth depth) => _engine.SetIndexDepth(this, depth);

    /// <summary>Datos opcionales del dispositivo que dio el cliente (para reconocerlo y para estadísticas).</summary>
    public DeviceIdentity Identity { get; }

    /// <summary>
    /// Datos libres del cliente (nombre, tipo, cliente…) que se anotan con cada fichero en el
    /// historial del día. No cuentan para reconocer el dispositivo. Se pueden cambiar en marcha.
    /// </summary>
    public IReadOnlyDictionary<string, string> Labels { get; set; } = new Dictionary<string, string>();

    /// <summary>Id único de la sesión de este destino. Es el que se escribe en la marca del dispositivo.</summary>
    public Guid SessionId { get; }

    /// <summary>False mientras el dispositivo está desconectado: su trabajo espera, sin gastar reintentos.</summary>
    public bool IsConnected => _connected;

    /// <summary>Solo para tests: simula que el dispositivo no está (Windows no deja mover una carpeta con ficheros abiertos).</summary>
    internal Func<bool>? TestUnplugged { get; set; }

    /// <summary>¿Está la raíz del destino? Si no, el dispositivo se desconectó.</summary>
    internal bool RootExists => TestUnplugged?.Invoke() != true && Directory.Exists(Root);

    /// <summary>
    /// Reengancha a mano un destino desconectado, opcionalmente en otra ruta (para los casos que el
    /// engine no puede decidir solo).
    /// </summary>
    public void Reconnect(string? newRoot = null) => _engine.ReconnectManually(this, newRoot);

    /// <summary>Cancela todo lo pendiente de este destino (también si está desconectado). El destino sigue registrado.</summary>
    public void Cancel() => _engine.CancelTarget(this);


    /// <summary>Mayor número = se atiende antes en el lector compartido.</summary>
    public int Priority
    {
        get => Volatile.Read(ref _priority);
        set { Volatile.Write(ref _priority, value); _engine.Kick(); }
    }

    /// <summary>No trabaja: pausado él, o el engine entero (<see cref="CopyEngine.Pause"/>).</summary>
    public bool IsPaused => Gate.IsPaused;

    /// <summary>Pausado él (no por la pausa general): sigue pausado al continuar el engine.</summary>
    public bool IsPausedByItself => Volatile.Read(ref _pausedByItself);

    private bool _pausedByItself;

    /// <summary>
    /// Pausa este destino. Si lee aislado, se queda en el mismo byte. Si lee compartido y su cola se
    /// llena mientras está pausado, se suelta del fichero en curso para no frenar a los demás y lo
    /// copiará entero al continuar.
    /// </summary>
    public void Pause()
    {
        Volatile.Write(ref _pausedByItself, true);
        Gate.Pause();
    }

    /// <summary>Continúa este destino. Con el engine en pausa general, espera a que continúe.</summary>
    public void Resume()
    {
        Volatile.Write(ref _pausedByItself, false);
        if (!_engine.IsPaused && Gate.Resume()) _engine.Kick();
    }

    internal PauseGate Gate { get; } = new();
    internal bool IsIsolated => Config.Read is IsolatedRead;

    /// <summary>Puede recibir trabajo ahora: ni pausado ni desconectado.</summary>
    internal bool CanWork => _connected && !Gate.IsPaused;

    internal void SetConnected(bool connected) => _connected = connected;

    /// <summary>
    /// Se cancela cuando el dispositivo se da por desconectado: corta la E/S en curso hacia él, así
    /// ningún fichero se queda abierto (y bloqueado) esperando a un dispositivo que ya no está.
    /// Se renueva al reconectar. Bajo Sync.
    /// </summary>
    internal CancellationTokenSource Offline { get; set; } = new();

    /// <summary>
    /// ¿Responde el dispositivo? La raíz existe y se puede leer. Un dispositivo que se acaba de
    /// desconectar puede seguir «existiendo» un momento, pero ya no deja leerla.
    /// </summary>
    internal bool Responds()
    {
        if (!RootExists) return false;
        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(Root).GetEnumerator();
            entries.MoveNext();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e is UnauthorizedAccessException;   // sin permiso para listar, pero está
        }
    }

    /// <summary>
    /// Ficheros que fallaron hacia este dispositivo: no se pierden. Los de un error no definitivo
    /// se copian otra vez solos si el dispositivo se desconecta o vuelve; todos, con
    /// <see cref="RetryFailed"/>. Bajo Sync.
    /// </summary>
    internal List<Transfer> Failed { get; } = [];

    /// <summary>
    /// «Copiar ficheros con errores» (como el Copier): vuelve a poner en cola todo lo que falló
    /// hacia este destino en la sesión, también por un error definitivo (por ejemplo, si ya hay
    /// espacio).
    /// </summary>
    public void RetryFailed() => _engine.RetryFailedManually(this);

    /// <summary>
    /// Lo que hay en una carpeta del dispositivo (<paramref name="folder"/> dentro de él; "" es la
    /// raíz), con el estado de cada fichero para el engine: entregado, copiándose, en cola, fallido o
    /// a medias. Incluye lo que está en cola y aún no existe. Hace E/S: fuera del hilo de la interfaz.
    /// </summary>
    /// <exception cref="InvalidOperationException">El dispositivo no está conectado.</exception>
    /// <exception cref="ArgumentException">La ruta sale del dispositivo.</exception>
    public FolderListing Browse(string folder = "") => _engine.Browse(this, folder);

    /// <summary>
    /// Busca por nombre en <paramref name="folder"/> y todo lo que cuelga de ella: cada palabra de
    /// <paramref name="query"/> tiene que estar en el nombre, sin importar mayúsculas ni tildes.
    /// Incluye carpetas, y lo que está en cola aunque aún no exista. Para en <paramref name="limit"/>
    /// resultados. Recorre el dispositivo: fuera del hilo de la interfaz y cancelable.
    /// </summary>
    public SearchResult Search(string query, string folder = "", int limit = 500, CancellationToken cancellationToken = default) =>
        _engine.Search(this, query, folder, limit, cancellationToken);

    /// <summary>
    /// Empieza a vigilar una carpeta del dispositivo (sin sus subcarpetas): su <see cref="FolderWatch.Version"/>
    /// sube con cada cambio, también los hechos fuera de la app. Hay que liberarla al dejar de mirarla.
    /// </summary>
    public FolderWatch Watch(string folder = "") => _engine.Watch(this, folder);

    /// <summary>Crea la carpeta <paramref name="name"/> dentro de <paramref name="folder"/>. Devuelve su ruta dentro del destino.</summary>
    public string CreateFolder(string folder, string name) => _engine.CreateFolder(this, folder, name);

    /// <summary>
    /// Renombra un fichero o carpeta del destino (no la raíz). Lo entregado dentro sigue contando
    /// como entregado con la ruta nueva. Se niega si algo de ahí se está copiando o espera turno.
    /// </summary>
    public string Rename(string path, string newName) => _engine.Rename(this, path, newName);

    /// <summary>
    /// Borra ficheros o carpetas enteras del destino (no la raíz). Se niega, sin borrar nada, si
    /// algo de ahí se está copiando o espera turno. Lo borrado deja de contar como entregado (una
    /// tirada nueva lo vuelve a copiar) y va al historial del día como <see cref="HistoryEvent.Deleted"/>.
    /// <para><paramref name="progress"/> recibe cómo va tras cada fichero (en un dispositivo lento,
    /// borrar mucho tarda): primero cuenta lo que hay y luego borra.</para>
    /// </summary>
    public DeleteResult Delete(IEnumerable<string> paths, IProgress<DeleteProgress>? progress = null) => _engine.Delete(this, paths, progress);

    /// <summary>
    /// Quita lo que dice <paramref name="plan"/> (de <see cref="CopyEngine.PlanRemoval"/>), con las
    /// mismas reglas que <see cref="Delete"/>: se niega sin borrar nada si algo de ahí se está copiando,
    /// lo quitado deja de contar como entregado y va al historial. Después quita las carpetas de la
    /// tirada que se quedaron vacías.
    /// </summary>
    public DeleteResult RemoveDropped(RemovalPlan plan, IProgress<DeleteProgress>? progress = null) => _engine.RemoveDropped(this, plan, progress);

    /// <summary>Parciales (.xpart) que no se pudieron borrar porque el dispositivo no estaba. Bajo Sync.</summary>
    internal HashSet<string> Leftovers { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Última vez que se escribió algo en él, para notar una escritura colgada. Bajo Sync.</summary>
    internal DateTime LastProgressUtc { get; set; }

    /// <summary>Hay una comprobación del dispositivo en marcha (para no lanzar otra). Bajo Sync.</summary>
    internal bool Probing { get; set; }
    internal void SetRoot(string root) => _root = root;

    // Marca de sesión: un candado propio para escribirla o borrarla (E/S fuera del candado del engine).
    internal Lock MarkerLock { get; } = new();

    /// <summary>Memoria del explorador (null hasta que se explora, o si está desactivada). Bajo <see cref="CopyEngine.Sync"/>.</summary>
    internal DeviceIndex? Index { get; set; }

    /// <summary>Carpetas que se están vigilando. Bajo su propio candado.</summary>
    internal List<FolderWatch> Watches { get; } = [];
    internal bool MarkerOnDisk { get; set; }
    internal bool MarkerFailed { get; set; }

    /// <summary>
    /// Las entregas de este destino y los contadores que salen de ellas. Es el único sitio que sabe
    /// cuántos ficheros y bytes hay en el dispositivo. Bajo <see cref="CopyEngine.Sync"/>.
    /// </summary>
    internal TargetDeliveries Deliveries { get; } = new();

    /// <summary>Le queda trabajo pendiente o en curso. Bajo Sync.</summary>
    internal bool HasOpenWork => Deliveries.FilesDone < Deliveries.FilesTotal || RepeatsOpen > 0 || Running.Count > 0;

    /// <summary>Borrados desde el explorador en curso en este destino. Bajo Sync.</summary>
    internal int DeletesRunning { get; set; }

    /// <summary>Se completa cuando no queda ningún borrado en curso: el planificador lo espera. Bajo Sync.</summary>
    internal TaskCompletionSource? DeletesDone { get; set; }

    /// <summary>Recopias (ficheros ya entregados que se vuelven a copiar) pendientes o en curso. Bajo Sync.</summary>
    internal int RepeatsOpen { get; set; }
    /// <summary>Bytes de las recopias pendientes o en curso (solo para la ETA). Bajo Sync.</summary>
    internal long RepeatBytesOpen { get; set; }
    /// <summary>Recopias terminadas en la sesión. Bajo Sync.</summary>
    internal int FilesRecopied { get; set; }
    /// <summary>Bytes de las recopias terminadas: solo para el progreso que se ve, nunca para lo que se cuenta. Bajo Sync.</summary>
    internal long RecopiedBytes { get; set; }

    /// <summary>Ficheros cancelados en la sesión. Bajo Sync.</summary>
    internal int FilesCancelled { get; set; }
    /// <summary>
    /// Lo cancelado desde la última tirada a este destino: sigue en el progreso que se ve (para que
    /// cancelar no parezca «completado al 100 %») hasta que se le tire algo nuevo. Bajo Sync.
    /// </summary>
    internal int CancelledRecentFiles { get; set; }

    /// <summary>Lo cancelado en la sesión (ruta y tamaño), lo último, para la lista de trabajo. Bajo Sync.</summary>
    internal List<(long Id, string Path, long Length)> CancelledLog { get; } = [];
    internal long CancelledRecentBytes { get; set; }

    /// <summary>
    /// Lo entregado a este destino en la sesión: cada fichero una sola vez, con cuántas veces se
    /// copió. Es la base para estadísticas y cobros.
    /// </summary>
    public IReadOnlyList<DeliveredFile> GetDelivered()
    {
        lock (_engine.Sync) return [.. Deliveries.All];
    }

    /// <summary>
    /// La lista de trabajo de este destino: lo que copia, lo que espera (en el orden en que se copiará),
    /// lo fallido, lo cancelado (lo último) y lo entregado en la sesión.
    /// </summary>
    public IReadOnlyList<WorkItem> GetWork() => _engine.GetWork(this);

    /// <summary>Cuántos ficheros tiene su lista de trabajo (<see cref="GetWork"/>), sin armarla.</summary>
    public int WorkCount => _engine.WorkCount(this);

    /// <summary>Cancela un fichero de la lista de trabajo. Devuelve si estaba vivo.</summary>
    public bool CancelFile(long transferId) => _engine.CancelFile(this, transferId);

    /// <summary>
    /// Quita ficheros de la lista de trabajo. Lo que espera o se copia se cancela y no queda como
    /// cancelado; lo fallido ya no se reintenta (ni al reconectar ni con <see cref="RetryFailed"/>);
    /// lo cancelado se olvida. Lo entregado no se quita así: se borra del dispositivo con <see cref="Delete"/>.
    /// Los contadores de la sesión no cambian. Devuelve cuántos quitó.
    /// </summary>
    public int RemoveFromWork(IEnumerable<long> transferIds) => _engine.RemoveFromWork(this, transferIds);

    /// <summary>
    /// Copia primero un fichero que espera. Aislado: pasa al principio de su cola. Compartido: su lector
    /// lo lee antes que lo demás en cuanto este destino tenga sitio. Devuelve si se pudo (no si ya se copia).
    /// </summary>
    public bool CopyFirst(long transferId) => _engine.CopyFirst(this, transferId);

    /// <summary>
    /// Bytes compartidos que este destino tiene esperando a ser escritos. Con su tope
    /// (<see cref="CopyEngine.SharedRamOf"/>) decide si el lector le da el siguiente fichero ya o
    /// después. En <see cref="MemoryMode.Throughput"/> un destino lento no frena a los rápidos; en
    /// <see cref="MemoryMode.Bounded"/> el lector espera al más lento solo cuando el fichero no cabe
    /// entero en la RAM libre o se limita la RAM, como el Copier. Con Interlocked.
    /// </summary>
    private long _sharedQueued;
    internal long SharedQueued => Interlocked.Read(ref _sharedQueued);
    internal void AddSharedQueued(long bytes) => Interlocked.Add(ref _sharedQueued, bytes);

    /// <summary>
    /// El último fichero compartido en cola de este destino: cada uno espera al anterior, así un
    /// destino escribe sus ficheros de uno en uno y en orden (un disco mecánico no salta entre dos).
    /// Bajo Sync.
    /// </summary>
    internal Task SharedTail { get; set; } = Task.CompletedTask;

    /// <summary>Escritor aislado temporal: existe solo mientras este destino tiene trabajo. Bajo Sync.</summary>
    internal IsolatedWorker? Isolated { get; set; }

    /// <summary>RAM de lectura aislada de este destino (su tope dura más que cada escritor).</summary>
    internal RamBudget? IsolatedBudget { get; }

    // Estado bajo CopyEngine.Sync.
    internal HashSet<Transfer> Running { get; } = [];
    internal int FilesFailed { get; set; }
    internal int FilesSkipped { get; set; }
    internal int FilesDeleted { get; set; }
    internal int FilesMoved { get; set; }

    // Contadores con Interlocked.
    private long _runningBytes;
    internal long RunningBytes => Interlocked.Read(ref _runningBytes);
    internal void AddRunningBytes(long bytes) => Interlocked.Add(ref _runningBytes, bytes);
    internal void AddWritten(long bytes) => Interlocked.Add(ref _written, bytes);

    // Acumuladores de la media. Solo los toca el bucle de telemetría.
    private TimeSpan _workingTime;

    /// <summary>Tiempo trabajando en la sesión (sin pausas ni ratos ociosos). Nunca se reinicia.</summary>
    internal TimeSpan WorkingTime => _workingTime;
    private long _workingBytes;

    /// <summary>Tiempo de trabajo mínimo antes de publicar una media, para no mostrar números absurdos al empezar.</summary>
    internal static readonly TimeSpan MinimumAverageWindow = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Velocidad media real de la sesión (bytes/s): todo lo escrito en este destino entre el
    /// tiempo que ha tenido trabajo, sin pausas. Es la que se muestra y la que da la ETA. Nunca se
    /// reinicia mientras el destino exista: es parte del histórico de la sesión.
    /// </summary>
    internal double AverageSpeed { get; private set; }

    /// <summary>Velocidad del momento: lo escrito en la ventana (<see cref="EngineOptions.SpeedWindow"/>).</summary>
    internal double CurrentSpeed { get; private set; }
    private readonly Internal.SpeedWindow _currentWindow = new();

    /// <param name="interval">Tiempo desde la última llamada.</param>
    /// <param name="writing">Hay al menos un fichero en curso hacia este destino.</param>
    /// <param name="paused">El destino está pausado: ese tiempo no cuenta para la media.</param>
    /// <param name="idle">No le queda nada por copiar: ese tiempo tampoco cuenta (no baja la media).</param>
    /// <param name="window">Ventana de la velocidad del momento.</param>
    internal void UpdateSpeed(TimeSpan interval, bool writing, bool paused, bool idle, TimeSpan window)
    {
        var written = Interlocked.Read(ref _written);
        var delta = written - _lastWritten;
        _lastWritten = written;

        if (delta > 0) LastProgressUtc = _engine.Clock.UtcNow;
        // Sin nada escribiéndose es 0 al momento, y al volver no arrastra lo de antes.
        if (!writing) { _currentWindow.Reset(); CurrentSpeed = 0; }
        else CurrentSpeed = _currentWindow.Add(interval, delta, window);

        // Solo cuenta el tiempo con trabajo y sin pausa: ni pausar ni estar ocioso bajan la media.
        // El tiempo esperando al lector compartido sí cuenta: así la ETA es realista.
        if (!paused && !idle) _workingTime += interval;
        _workingBytes += delta;
        AverageSpeed = _workingTime >= MinimumAverageWindow ? _workingBytes / _workingTime.TotalSeconds : 0;
    }
}
