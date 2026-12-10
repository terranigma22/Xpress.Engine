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
    private volatile ITargetDriver _driver;
    private volatile bool _connected = true;

    internal Target(CopyEngine engine, int id, ITargetDriver driver, TargetConfig config, DeviceIdentity identity, Guid? sessionId = null)
    {
        SessionId = sessionId ?? Guid.NewGuid();
        _engine = engine;
        Id = id;
        _driver = driver;
        Config = config;
        _writeMode = config.WriteMode;
        IndexDepth = config.IndexDepth;
        Identity = identity;
        IsolatedBudget = config.Read is IsolatedRead read ? new RamBudget(read.MaxRam, read.Chunk) : null;
        Speed = new TargetSpeed(engine.Clock, engine.Options.SpeedSamples);
        // Llega con el engine en pausa general: espera como los demás.
        if (engine.IsPaused) Gate.Pause();
    }

    public int Id { get; }

    /// <summary>Dónde se escribe. Puede cambiar si el dispositivo vuelve con otra ruta.</summary>
    public string Root => _driver.Root;

    /// <summary>
    /// Cómo se habla con el dispositivo: <see cref="FileSystemTargetDriver"/> para una carpeta, o el que
    /// dio el cliente. Cambia si el dispositivo vuelve con otra ruta o con otro driver.
    /// </summary>
    public ITargetDriver Driver => _driver;

    public TargetConfig Config { get; }

    private volatile IndexDepth _indexDepth;
    private volatile WriteMode _writeMode;

    /// <summary>
    /// Modo de escritura efectivo. Empieza en el de <see cref="Config"/> y se puede cambiar en
    /// caliente con <see cref="SetWriteMode"/>; vale para los ficheros que se abran desde entonces.
    /// </summary>
    public WriteMode WriteMode => _writeMode;

    /// <summary>
    /// Cambia el modo de escritura para los próximos ficheros. Lo decide el cliente, por ejemplo
    /// al recibir <see cref="ReasonCode.UnbufferedNotSupported"/> de una carpeta de red. Sin caché
    /// exige un trozo alineado: si no lo está, lanza como <see cref="CopyEngine.AddTarget(string, TargetConfig?, DeviceIdentity?)"/>.
    /// </summary>
    public void SetWriteMode(WriteMode mode)
    {
        if (mode == _writeMode) return;
        _engine.ValidateWriteMode(Config with { WriteMode = mode }, Driver.Capabilities);
        _writeMode = mode;
    }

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
            return _engine.Explorer.IndexOf(this)?.State;
        }
    }

    /// <summary>Cambia la profundidad de indexado y rehace el índice, sin tocar la copia en curso.</summary>
    public void SetIndexDepth(IndexDepth depth) => _engine.Explorer.SetIndexDepth(this, depth);

    /// <summary>Datos opcionales del dispositivo que dio el cliente (para reconocerlo y para estadísticas).</summary>
    public DeviceIdentity Identity { get; }

    /// <summary>
    /// Datos libres del cliente (nombre, tipo, cliente…) que se anotan con cada fichero en el
    /// historial del día. No cuentan para reconocer el dispositivo. Se pueden cambiar en marcha.
    /// </summary>
    public IReadOnlyDictionary<string, string> Labels { get; set; } = new Dictionary<string, string>();

    /// <summary>
    /// Alias opcional del destino (Pepe, Ana…) que el cliente enseña en lugar del nombre del dispositivo.
    /// Se guarda en mayúsculas («ana» es ANA). Null o vacío: sin alias. Se puede cambiar en marcha, va en la foto y en el diario, y no cuenta
    /// para reconocer el dispositivo.
    /// </summary>
    public string? Alias
    {
        get => _alias;
        set => _alias = NormalizeAlias(value);
    }

    private volatile string? _alias;

    /// <summary>Cómo queda un alias: sin espacios a los lados y en mayúsculas; vacío es null.</summary>
    public static string? NormalizeAlias(string? alias) =>
        string.IsNullOrWhiteSpace(alias) ? null : alias.Trim().ToUpperInvariant();

    /// <summary>Id único de la sesión de este destino. Es el que se escribe en la marca del dispositivo.</summary>
    public Guid SessionId { get; }

    /// <summary>False mientras el dispositivo está desconectado: su trabajo espera, sin gastar reintentos.</summary>
    public bool IsConnected => _connected;

    /// <summary>¿Está la raíz del destino? Si no, el dispositivo se desconectó.</summary>
    internal bool RootExists => _engine.DeviceProbe.RootExists(this);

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
    internal bool Responds() => _engine.DeviceProbe.Responds(this);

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
    public FolderListing Browse(string folder = "") => _engine.Explorer.Browse(this, folder);

    /// <summary>
    /// Busca por nombre en <paramref name="folder"/> y todo lo que cuelga de ella: cada palabra de
    /// <paramref name="query"/> tiene que estar en el nombre, sin importar mayúsculas ni tildes.
    /// Incluye carpetas, y lo que está en cola aunque aún no exista. Para en <paramref name="limit"/>
    /// resultados. Recorre el dispositivo: fuera del hilo de la interfaz y cancelable.
    /// </summary>
    public SearchResult Search(string query, string folder = "", int limit = 500, CancellationToken cancellationToken = default) =>
        _engine.Explorer.Search(this, query, folder, limit, cancellationToken);

    /// <summary>
    /// Empieza a vigilar una carpeta del dispositivo (sin sus subcarpetas): su <see cref="FolderWatch.Version"/>
    /// sube con cada cambio, también los hechos fuera de la app. Hay que liberarla al dejar de mirarla.
    /// </summary>
    public FolderWatch Watch(string folder = "") => _engine.Explorer.Watch(this, folder);

    /// <summary>Crea la carpeta <paramref name="name"/> dentro de <paramref name="folder"/>. Devuelve su ruta dentro del destino.</summary>
    public string CreateFolder(string folder, string name) => _engine.Explorer.CreateFolder(this, folder, name);

    /// <summary>
    /// Renombra un fichero o carpeta del destino (no la raíz). Lo entregado dentro sigue contando
    /// como entregado con la ruta nueva. Se niega si algo de ahí se está copiando o espera turno.
    /// </summary>
    public string Rename(string path, string newName) => _engine.Explorer.Rename(this, path, newName);

    /// <summary>
    /// Borra ficheros o carpetas enteras del destino (no la raíz). Se niega, sin borrar nada, si
    /// algo de ahí se está copiando o espera turno. Lo borrado deja de contar como entregado (una
    /// tirada nueva lo vuelve a copiar) y va al historial del día como <see cref="HistoryEvent.Deleted"/>.
    /// <para><paramref name="progress"/> recibe cómo va tras cada fichero (en un dispositivo lento,
    /// borrar mucho tarda): primero cuenta lo que hay y luego borra.</para>
    /// </summary>
    public DeleteResult Delete(IEnumerable<string> paths, IProgress<DeleteProgress>? progress = null) => _engine.Explorer.Delete(this, paths, progress);

    /// <summary>
    /// Quita lo que dice <paramref name="plan"/> (de <see cref="CopyEngine.PlanRemoval"/>), con las
    /// mismas reglas que <see cref="Delete"/>: se niega sin borrar nada si algo de ahí se está copiando,
    /// lo quitado deja de contar como entregado y va al historial. Después quita las carpetas de la
    /// tirada que se quedaron vacías.
    /// </summary>
    public DeleteResult RemoveDropped(RemovalPlan plan, IProgress<DeleteProgress>? progress = null) => _engine.Explorer.RemoveDropped(this, plan, progress);

    /// <summary>Su velocidad: la actualiza el bucle de telemetría.</summary>
    internal TargetSpeed Speed { get; }
    internal void SetDriver(ITargetDriver driver) => _driver = driver;


    /// <summary>Su trabajo tal como lo lleva el núcleo (bajo <see cref="CopyEngine.Sync"/>).</summary>
    internal TargetWork Work { get; } = new();

    /// <summary>Su marca de sesión.</summary>
    internal TargetMarker Marker { get; } = new();
    /// <summary>
    /// Lo entregado a este destino en la sesión: cada fichero una sola vez, con cuántas veces se
    /// copió. Es la base para estadísticas y cobros.
    /// </summary>
    public IReadOnlyList<DeliveredFile> GetDelivered()
    {
        lock (_engine.Sync) return [.. Work.Deliveries.All];
    }

    /// <summary>
    /// La lista de trabajo de este destino: lo que copia, lo que espera (en el orden en que se copiará),
    /// lo fallido, lo que no cabe («No caben», <see cref="GetNoRoom"/>) y lo entregado en la sesión.
    /// </summary>
    public IReadOnlyList<WorkItem> GetWork() => _engine.GetWork(this);

    /// <summary>Cuántos ficheros tiene su lista de trabajo (<see cref="GetWork"/>), sin armarla.</summary>
    public int WorkCount => _engine.WorkCount(this);

    /// <summary>Cancela un fichero de la lista de trabajo. Devuelve si estaba vivo.</summary>
    public bool CancelFile(long transferId) => _engine.CancelFile(this, transferId);

    /// <summary>
    /// Quita ficheros de la lista de trabajo. Lo que espera o se copia se cancela y no queda como
    /// cancelado; lo fallido ya no se reintenta (ni al reconectar ni con <see cref="RetryFailed"/>);
    /// lo cancelado se olvida; lo que no cabe sale de «No caben». Lo entregado no se quita así: se borra
    /// del dispositivo con <see cref="Delete"/>. Los contadores de la sesión no cambian. Devuelve cuántos quitó.
    /// </summary>
    public int RemoveFromWork(IEnumerable<long> transferIds) => _engine.RemoveFromWork(this, transferIds);

    /// <summary>
    /// «No caben»: lo que no cupo en el espacio libre de este destino al encolarlo, en el orden en que
    /// llegó. No son fallos ni cuentan en sus contadores. Cada tirada corta en orden: desde el primer
    /// fichero que no cabe, ese y lo que lo sigue va aquí (una serie no se salta capítulos).
    /// </summary>
    public IReadOnlyList<NoRoomItem> GetNoRoom() => _engine.GetNoRoom(this);

    /// <summary>
    /// «Encolar otra vez»: saca de «No caben» esos ficheros (todos si <paramref name="ids"/> es null) y
    /// los vuelve a planificar hacia este destino, con sus mismas rutas y en orden. Lo que siga sin caber
    /// vuelve a la lista. Se copia siempre (si venían de mover, su origen ya se quedó donde estaba). No
    /// bloquea. Devuelve el trabajo con lo re-encolado, o null si no había nada.
    /// </summary>
    public CopyJob? RequeueNoRoom(IEnumerable<long>? ids = null) => _engine.RequeueNoRoom(this, ids);

    /// <summary>Vacía «No caben». Devuelve cuántos había.</summary>
    public int ClearNoRoom() => _engine.ClearNoRoom(this);

    /// <summary>
    /// Copia primero un fichero que espera. Aislado: pasa al principio de su cola. Compartido: su lector
    /// lo lee antes que lo demás en cuanto este destino tenga sitio. Devuelve si se pudo (no si ya se copia).
    /// </summary>
    public bool CopyFirst(long transferId) => _engine.CopyFirst(this, transferId);

    /// <summary>RAM de lectura aislada de este destino (su tope dura más que cada escritor).</summary>
    internal RamBudget? IsolatedBudget { get; }

}
