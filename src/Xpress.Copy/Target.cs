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

    /// <summary>Velocidad de escritura (bytes/s), media móvil exponencial.</summary>
    internal double Speed { get; private set; }

    internal void UpdateSpeed(TimeSpan interval, bool active)
    {
        var written = Interlocked.Read(ref _written);
        var instant = (written - _lastWritten) / interval.TotalSeconds;
        _lastWritten = written;
        Speed = !active ? 0 : Speed == 0 ? instant : 0.3 * instant + 0.7 * Speed;
    }
}
