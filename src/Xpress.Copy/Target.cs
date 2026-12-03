using Xpress.Copy.Internal;

namespace Xpress.Copy;

/// <summary>Un destino registrado en el engine. Se puede pausar y priorizar en caliente.</summary>
public sealed class Target
{
    private readonly CopyEngine _engine;
    private int _priority;
    private long _written;
    private long _lastWritten;

    internal Target(CopyEngine engine, int id, string root, TargetConfig config)
    {
        _engine = engine;
        Id = id;
        Root = root;
        Config = config;
        IsolatedBudget = config.Read is IsolatedRead read ? new RamBudget(read.MaxRam) : null;
    }

    public int Id { get; }
    public string Root { get; }
    public TargetConfig Config { get; }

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
