namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Lo que hace un lector, para la interfaz (<see cref="ReaderSnapshot"/>): fichero actual, lo leído,
/// velocidad y por qué espera. Uno por lector compartido (volumen) o aislado (destino); el engine lo
/// guarda entre lectores para que los totales sean de la sesión.
/// </summary>
internal sealed class ReaderStats(string volume, int? targetId)
{
    private readonly Lock _sync = new();
    private string _volume = volume;
    private string? _file;
    private long _fileLength, _fileRead, _bytesRead, _lastRead;
    private int _filesRead;
    private int[] _targets = [];
    private ReaderState _state = ReaderState.Idle;
    private double _speed;

    public int? TargetId { get; } = targetId;

    public void StartFile(string volume, string path, long length, IEnumerable<int> targets)
    {
        lock (_sync)
        {
            _volume = volume;
            _file = path;
            _fileLength = length;
            _fileRead = 0;
            _targets = [.. targets];
            _state = ReaderState.Reading;
        }
    }

    public void Read(int bytes)
    {
        lock (_sync)
        {
            _fileRead += bytes;
            _bytesRead += bytes;
        }
    }

    public void EndFile(bool read)
    {
        lock (_sync)
        {
            if (read) _filesRead++;
            _file = null;
            _fileLength = _fileRead = 0;
            _targets = [];
        }
    }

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

    /// <summary>Velocidad de lectura (media móvil), desde la telemetría del engine.</summary>
    public void UpdateSpeed(TimeSpan interval)
    {
        lock (_sync)
        {
            var delta = _bytesRead - _lastRead;
            _lastRead = _bytesRead;
            var instant = delta / interval.TotalSeconds;
            // Si no está leyendo, su velocidad es 0 (no se queda bajando poco a poco).
            _speed = delta == 0 && _state != ReaderState.Reading ? 0 : _speed == 0 ? instant : 0.3 * instant + 0.7 * _speed;
            if (_speed < 1) _speed = 0;
        }
    }

    /// <param name="pendingBytes">Lo que le queda en cola (sin el fichero actual).</param>
    /// <param name="pendingFiles">Ficheros que le quedan en cola.</param>
    public ReaderSnapshot Snapshot(long pendingBytes = 0, int pendingFiles = 0)
    {
        lock (_sync)
        {
            var current = _file is null ? 0 : 1;
            return new ReaderSnapshot(_volume, TargetId is not null, TargetId, _file, _fileLength, _fileRead,
                _bytesRead, _filesRead, _speed, _state, _targets,
                BytesTotal: _bytesRead + (_fileLength - _fileRead) + pendingBytes,
                FilesTotal: _filesRead + current + pendingFiles);
        }
    }
}
