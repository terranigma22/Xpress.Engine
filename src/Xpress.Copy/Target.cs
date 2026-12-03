using Xpress.Copy.Internal;

namespace Xpress.Copy;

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

    internal Target(CopyEngine engine, int id, string root, TargetConfig config, DeviceIdentity identity)
    {
        _engine = engine;
        Id = id;
        _root = root;
        Config = config;
        Identity = identity;
        IsolatedBudget = config.Read is IsolatedRead read ? new RamBudget(read.MaxRam) : null;
    }

    public int Id { get; }

    /// <summary>Dónde se escribe. Puede cambiar si el dispositivo vuelve con otra ruta.</summary>
    public string Root => _root;

    public TargetConfig Config { get; }

    /// <summary>Datos opcionales del dispositivo que dio el cliente (para reconocerlo y para estadísticas).</summary>
    public DeviceIdentity Identity { get; }

    /// <summary>Id único de la sesión de este destino. Es el que se escribe en la marca del dispositivo.</summary>
    public Guid SessionId { get; } = Guid.NewGuid();

    /// <summary>False mientras el dispositivo está desconectado: su trabajo espera, sin gastar reintentos.</summary>
    public bool IsConnected => _connected;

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

    public bool IsPaused => Gate.IsPaused;

    /// <summary>
    /// Pausa este destino. Si lee aislado, se queda en el mismo byte. Si lee compartido y su cola se
    /// llena mientras está pausado, se suelta del fichero en curso para no frenar a los demás y lo
    /// copiará entero al continuar.
    /// </summary>
    public void Pause() => Gate.Pause();

    public void Resume()
    {
        if (Gate.Resume()) _engine.Kick();
    }

    internal PauseGate Gate { get; } = new();
    internal bool IsIsolated => Config.Read is IsolatedRead;

    /// <summary>Puede recibir trabajo ahora: ni pausado ni desconectado.</summary>
    internal bool CanWork => _connected && !Gate.IsPaused;

    internal void SetConnected(bool connected) => _connected = connected;
    internal void SetRoot(string root) => _root = root;

    // Marca de sesión: un candado propio para escribirla o borrarla (E/S fuera del candado del engine).
    internal Lock MarkerLock { get; } = new();
    internal bool MarkerOnDisk { get; set; }
    internal bool MarkerFailed { get; set; }

    /// <summary>Algunos ficheros ya completados (ruta relativa y tamaño), como prueba al reconocer el dispositivo. Bajo Sync.</summary>
    internal List<(string Relative, long Length)> CompletedSample { get; } = [];

    /// <summary>Le queda trabajo pendiente o en curso. Bajo Sync.</summary>
    internal bool HasOpenWork => FilesDone < FilesTotal || Running.Count > 0;

    /// <summary>Escritor aislado temporal: existe solo mientras este destino tiene trabajo. Bajo Sync.</summary>
    internal IsolatedWorker? Isolated { get; set; }

    /// <summary>RAM de lectura aislada de este destino (su tope dura más que cada escritor).</summary>
    internal RamBudget? IsolatedBudget { get; }

    // Estado bajo CopyEngine.Sync.
    internal HashSet<Transfer> Running { get; } = [];
    internal long TotalBytes { get; set; }
    internal long CompletedBytes { get; set; }
    internal int FilesTotal { get; set; }
    internal int FilesDone { get; set; }
    internal int FilesFailed { get; set; }
    internal int FilesSkipped { get; set; }

    // Contadores con Interlocked.
    private long _runningBytes;
    internal long RunningBytes => Interlocked.Read(ref _runningBytes);
    internal void AddRunningBytes(long bytes) => Interlocked.Add(ref _runningBytes, bytes);
    internal void AddWritten(long bytes) => Interlocked.Add(ref _written, bytes);

    // Acumuladores de la media. Solo los toca el bucle de telemetría.
    private TimeSpan _workingTime;
    private long _workingBytes;

    /// <summary>Tiempo de trabajo mínimo antes de publicar una media, para no mostrar números absurdos al empezar.</summary>
    internal static readonly TimeSpan MinimumAverageWindow = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Velocidad media real de la sesión (bytes/s): todo lo escrito en este destino entre el
    /// tiempo que ha tenido trabajo, sin pausas. Es la que se muestra y la que da la ETA. Nunca se
    /// reinicia mientras el destino exista: es parte del histórico de la sesión.
    /// </summary>
    internal double AverageSpeed { get; private set; }

    /// <summary>Velocidad instantánea (media móvil exponencial de cada intervalo). Salta mucho.</summary>
    internal double CurrentSpeed { get; private set; }

    /// <param name="interval">Tiempo desde la última llamada.</param>
    /// <param name="writing">Hay al menos un fichero en curso hacia este destino.</param>
    /// <param name="paused">El destino está pausado: ese tiempo no cuenta para la media.</param>
    /// <param name="idle">No le queda nada por copiar: ese tiempo tampoco cuenta (no baja la media).</param>
    internal void UpdateSpeed(TimeSpan interval, bool writing, bool paused, bool idle)
    {
        var written = Interlocked.Read(ref _written);
        var delta = written - _lastWritten;
        _lastWritten = written;

        var instant = delta / interval.TotalSeconds;
        CurrentSpeed = !writing ? 0 : CurrentSpeed == 0 ? instant : 0.3 * instant + 0.7 * CurrentSpeed;

        // Solo cuenta el tiempo con trabajo y sin pausa: ni pausar ni estar ocioso bajan la media.
        // El tiempo esperando al lector compartido sí cuenta: así la ETA es realista.
        if (!paused && !idle) _workingTime += interval;
        _workingBytes += delta;
        AverageSpeed = _workingTime >= MinimumAverageWindow ? _workingBytes / _workingTime.TotalSeconds : 0;
    }
}
