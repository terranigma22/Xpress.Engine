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
    internal IsolatedWorker? Isolated { get; set; }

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
    /// Velocidad media real (bytes/s): bytes escritos entre el tiempo que el destino lleva con
    /// trabajo pendiente y sin pausar. Es la que se muestra y la que da la ETA: las ráfagas de la
    /// caché del sistema y los parones al volcarla se compensan.
    /// </summary>
    internal double AverageSpeed { get; private set; }

    /// <summary>Velocidad instantánea (media móvil exponencial de cada intervalo). Salta mucho.</summary>
    internal double CurrentSpeed { get; private set; }

    /// <param name="interval">Tiempo desde la última llamada.</param>
    /// <param name="writing">Hay al menos un fichero en curso hacia este destino.</param>
    /// <param name="paused">El destino está pausado: ese tiempo no cuenta para la media.</param>
    /// <param name="idle">No le queda nada por copiar: la media se reinicia para el próximo trabajo.</param>
    internal void UpdateSpeed(TimeSpan interval, bool writing, bool paused, bool idle)
    {
        var written = Interlocked.Read(ref _written);
        var delta = written - _lastWritten;
        _lastWritten = written;

        var instant = delta / interval.TotalSeconds;
        CurrentSpeed = !writing ? 0 : CurrentSpeed == 0 ? instant : 0.3 * instant + 0.7 * CurrentSpeed;

        if (idle)
        {
            _workingTime = TimeSpan.Zero;
            _workingBytes = 0;
            AverageSpeed = 0;
            return;
        }

        // El tiempo esperando al lector compartido también cuenta: así la ETA es realista.
        // El tiempo en pausa no cuenta: pausar no debe bajar la media.
        if (!paused) _workingTime += interval;
        _workingBytes += delta;
        AverageSpeed = _workingTime >= MinimumAverageWindow ? _workingBytes / _workingTime.TotalSeconds : 0;
    }
}
