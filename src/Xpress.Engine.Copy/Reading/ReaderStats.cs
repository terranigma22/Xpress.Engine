namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Lo que hace un lector, para la interfaz (<see cref="ReaderSnapshot"/>): ficheros que lee ahora, lo
/// leído, velocidad y por qué espera. Uno por lector compartido (volumen) o aislado (destino); el
/// engine lo guarda entre lectores para que los totales y los ajustes (lecturas a la vez, ayudantes)
/// sean de la sesión.
/// </summary>
internal sealed class ReaderStats(string volume, int? targetId, int speedSamples = 3)
{
    private readonly Lock _sync = new();
    private readonly string _volume = volume;
    private readonly SortedDictionary<int, Current> _current = [];
    private long _bytesRead, _lastRead;
    private int _filesRead;
    private ReaderState _state = ReaderState.Idle;
    private double _speed;
    private readonly SpeedSamples _window = new(speedSamples);
    private int _parallel = 1;
    private bool _paused;
    private List<ReaderHelper> _helpers = [];

    private sealed class Current(string path, long length, int[] targets, ReaderHelper? helper)
    {
        public string Path { get; } = path;
        public long Length { get; } = length;
        public long Read { get; set; }
        public int[] Targets { get; } = targets;
        public ReaderHelper? Helper { get; } = helper;
    }

    public int? TargetId { get; } = targetId;

    /// <summary>
    /// Identidad del lector: no cambia aunque cambie el disco del que lee. Al cambiar de lector, el
    /// nuevo hereda la identidad, los totales y los ajustes del viejo (<see cref="TakeOver"/>).
    /// </summary>
    public Guid Id { get; private set; } = Guid.NewGuid();

    /// <summary>El volumen del que leía antes de cambiar de lector, si cambió.</summary>
    public string? Previous { get; private set; }

    /// <summary>Cuántos ficheros lee a la vez (de su disco y de cada ayudante).</summary>
    public int Parallel
    {
        get { lock (_sync) return _parallel; }
        set { lock (_sync) _parallel = Math.Clamp(value, 1, MaxParallel); }
    }

    public const int MaxParallel = 5;

    /// <summary>
    /// Lo pausaron: no empieza a leer ningún fichero nuevo. Lo que ya lee termina y los destinos
    /// escriben lo que tienen. Es un ajuste de la sesión: sobrevive al lector y al cambiar de lector.
    /// </summary>
    public bool Paused
    {
        get { lock (_sync) return _paused; }
        set { lock (_sync) _paused = value; }
    }

    /// <summary>Discos que ayudan a este lector: leen parte de lo pendiente.</summary>
    public IReadOnlyList<ReaderHelper> Helpers { get { lock (_sync) return _helpers; } }

    public void AddHelper(ReaderHelper helper) { lock (_sync) _helpers = [.. _helpers, helper]; }

    public bool RemoveHelper(ReaderHelper helper)
    {
        lock (_sync)
        {
            if (!_helpers.Contains(helper)) return false;
            _helpers = [.. _helpers.Where(h => h != helper)];
            return true;
        }
    }

    /// <summary>Este lector sigue el trabajo de <paramref name="old"/>: hereda identidad, lo leído, cuántos lee a la vez y la pausa.</summary>
    public void TakeOver(ReaderStats old)
    {
        if (ReferenceEquals(old, this)) return;
        Guid id; long bytes; int files, parallel; string volume; bool paused;
        lock (old._sync)
        {
            id = old.Id; bytes = old._bytesRead; files = old._filesRead; volume = old._volume; parallel = old._parallel;
            paused = old._paused;
            // La pausa pasa al nuevo: el viejo (ya otro lector) no queda pausado.
            old._paused = false;
            // El viejo sigue con lo que tuviera a medias, pero ya es otro lector. Sus ayudantes
            // ayudaban a leer de ese disco: no valen para el nuevo.
            old.Id = Guid.NewGuid();
            old._bytesRead = old._lastRead = 0;
            old._filesRead = 0;
            old._helpers = [];
        }
        lock (_sync)
        {
            Id = id;
            Previous = volume;
            _bytesRead += bytes;
            _lastRead += bytes;
            _filesRead += files;
            _parallel = parallel;
            _paused = paused;
            _helpers = [];
        }
    }

    /// <summary>Empieza a leer un fichero.</summary>
    /// <param name="path">El fichero que se lee (en el ayudante, si lo lee él).</param>
    /// <param name="length">Su tamaño.</param>
    /// <param name="targets">Destinos a los que va.</param>
    /// <param name="slot">Qué lectura del lector es (lee varias a la vez).</param>
    /// <param name="helper">El ayudante que lo lee, o null si lo lee el disco del lector.</param>
    public void StartFile(string path, long length, IEnumerable<int> targets, int slot = 0, ReaderHelper? helper = null)
    {
        lock (_sync)
        {
            _current[slot] = new Current(path, length, [.. targets], helper);
            _state = ReaderState.Reading;
        }
    }

    public void Read(int bytes, int slot = 0)
    {
        lock (_sync)
        {
            if (_current.TryGetValue(slot, out var c))
            {
                c.Read += bytes;
                c.Helper?.AddRead(bytes);
            }
            _bytesRead += bytes;
        }
    }

    public void EndFile(bool read, int slot = 0)
    {
        lock (_sync)
        {
            if (read)
            {
                _filesRead++;
                if (_current.TryGetValue(slot, out var c)) c.Helper?.AddFile();
            }
            _current.Remove(slot);
        }
    }

    public bool IsReading { get { lock (_sync) return _current.Count > 0; } }

    public ReaderState State
    {
        get { lock (_sync) return _state; }
        set { lock (_sync) _state = value; }
    }

    /// <summary>Espera algo y, mientras tanto, muestra <paramref name="waiting"/> (solo si de verdad hay que esperar).</summary>
    public async ValueTask WaitAsync(ValueTask pending, ReaderState waiting)
    {
        if (pending.IsCompleted)
        {
            await pending.ConfigureAwait(false);
            return;
        }
        State = waiting;
        try { await pending.ConfigureAwait(false); }
        finally { State = ReaderState.Reading; }
    }

    /// <summary>Velocidad de lectura del momento (la media de las muestras cerradas de la ventana), desde la telemetría del engine.</summary>
    public void UpdateSpeed(TimeSpan interval, TimeSpan window)
    {
        lock (_sync)
        {
            var delta = _bytesRead - _lastRead;
            _lastRead = _bytesRead;
            // Si no está leyendo, su velocidad es 0 al momento (no se queda bajando poco a poco).
            if (delta == 0 && _state != ReaderState.Reading) { _window.Reset(); _speed = 0; }
            else _speed = _window.Add(interval, delta, window);
            if (_speed < 1) _speed = 0;
            foreach (var h in _helpers) h.UpdateSpeed(interval, window);
        }
    }

    /// <param name="pendingBytes">Lo que le queda en cola (sin los ficheros que lee ahora).</param>
    /// <param name="pendingFiles">Ficheros que le quedan en cola.</param>
    public ReaderSnapshot Snapshot(long pendingBytes = 0, int pendingFiles = 0)
    {
        lock (_sync)
        {
            // El círculo muestra el primero que lee; el resto cuenta en los totales.
            var first = _current.Values.FirstOrDefault();
            return new ReaderSnapshot(_volume, TargetId is not null, TargetId, first?.Path, first?.Length ?? 0, first?.Read ?? 0,
                _bytesRead, _filesRead, _speed, _state, [.. _current.Values.SelectMany(c => c.Targets).Distinct()],
                BytesTotal: _bytesRead + _current.Values.Sum(c => c.Length - c.Read) + pendingBytes,
                FilesTotal: _filesRead + _current.Count + pendingFiles,
                Id: Id, Previous: Previous,
                Reading: _current.Count,
                Parallel: _parallel,
                Helpers: [.. _helpers.Select(h => h.Info(_current.Values.Count(c => c.Helper == h)))],
                Paused: _paused);
        }
    }
}

/// <summary>
/// Un disco que ayuda a un lector: tiene la misma información en otra carpeta y lee parte de lo
/// pendiente. Solo lee lo que de verdad tiene (mismo tamaño); lo demás sigue leyéndolo el lector.
/// </summary>
internal sealed class ReaderHelper(string fromFolder, string toFolder, string volume, int speedSamples = 3)
{
    private long _bytesRead, _lastRead;
    private int _filesRead;
    private double _speed;
    private readonly SpeedSamples _window = new(speedSamples);

    /// <summary>Carpeta del lector que corresponde a <see cref="ToFolder"/>.</summary>
    public string FromFolder { get; } = fromFolder;
    public string ToFolder { get; } = toFolder;
    public string Volume { get; } = volume;

    /// <summary>
    /// Si tiene cada fichero (ruta del lector → su FileInfo en el ayudante, o null si no lo tiene).
    /// Bajo <see cref="CopyEngine.Sync"/>.
    /// </summary>
    public Dictionary<string, FileInfo?> Has { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? Map(string path)
    {
        var from = Path.TrimEndingDirectorySeparator(FromFolder);
        if (!path.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        return Path.Combine(ToFolder, Path.GetRelativePath(from, path));
    }

    public void AddRead(long bytes) => Interlocked.Add(ref _bytesRead, bytes);
    public void AddFile() => Interlocked.Increment(ref _filesRead);

    public void UpdateSpeed(TimeSpan interval, TimeSpan window)
    {
        var now = Interlocked.Read(ref _bytesRead);
        var delta = now - _lastRead;
        _lastRead = now;
        if (delta == 0) { _window.Reset(); _speed = 0; }
        else _speed = _window.Add(interval, delta, window);
        if (_speed < 1) _speed = 0;
    }

    public ReaderHelperInfo Info(int reading) =>
        new(ToFolder, Volume, Volatile.Read(ref _filesRead), Interlocked.Read(ref _bytesRead), _speed, reading);
}
