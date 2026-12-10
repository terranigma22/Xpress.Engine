namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// La velocidad de un destino: lo escrito (lo suman los escritores con <c>Interlocked</c>), la
/// media de la sesión, la del momento y cuándo avanzó por última vez. Solo el bucle de telemetría
/// llama a <see cref="Update"/>; el resto lo leen la foto y la sonda de atasco.
/// </summary>
internal sealed class TargetSpeed(IClock clock, int samples = 3)
{
    /// <summary>Tiempo de trabajo mínimo antes de publicar una media, para no mostrar números absurdos al empezar.</summary>
    public static readonly TimeSpan MinimumAverageWindow = TimeSpan.FromSeconds(1);

    private long _written;
    private long _lastWritten;
    private TimeSpan _workingTime;
    private long _workingBytes;
    private readonly SpeedSamples _currentSamples = new(samples);

    /// <summary>Lo escribe un escritor: suma bytes escritos en el dispositivo.</summary>
    public void AddWritten(long bytes) => Interlocked.Add(ref _written, bytes);

    /// <summary>Todo lo escrito en el dispositivo en la sesión. Solo crece.</summary>
    public long Written => Interlocked.Read(ref _written);

    /// <summary>Tiempo trabajando en la sesión (sin pausas ni ratos ociosos). Nunca se reinicia.</summary>
    public TimeSpan WorkingTime => _workingTime;

    /// <summary>
    /// Velocidad media real de la sesión (bytes/s): todo lo escrito en este destino entre el
    /// tiempo que ha tenido trabajo, sin pausas. Es la que se muestra y la que da la ETA. Nunca se
    /// reinicia mientras el destino exista: es parte del histórico de la sesión.
    /// </summary>
    public double Average { get; private set; }

    /// <summary>
    /// Velocidad del momento: lo escrito en la ventana (<see cref="EngineOptions.SpeedWindow"/>),
    /// partida en <see cref="EngineOptions.SpeedSamples"/> muestras.
    /// </summary>
    public double Current { get; private set; }

    /// <summary>Última vez que se escribió algo en él, para notar una escritura colgada. Bajo el candado del núcleo.</summary>
    public DateTime LastProgressUtc { get; set; } = clock.UtcNow;

    /// <summary>Hay una comprobación del dispositivo en marcha (para no lanzar otra). Bajo el candado del núcleo.</summary>
    public bool Probing { get; set; }

    /// <param name="interval">Tiempo desde la última llamada.</param>
    /// <param name="writing">Hay al menos un fichero en curso hacia este destino.</param>
    /// <param name="paused">El destino está pausado: ese tiempo no cuenta para la media.</param>
    /// <param name="idle">No le queda nada por copiar: ese tiempo tampoco cuenta (no baja la media).</param>
    /// <param name="window">Ventana de la velocidad del momento; se parte en muestras.</param>
    public void Update(TimeSpan interval, bool writing, bool paused, bool idle, TimeSpan window)
    {
        var written = Interlocked.Read(ref _written);
        var delta = written - _lastWritten;
        _lastWritten = written;

        if (delta > 0) LastProgressUtc = clock.UtcNow;
        // Sin nada escribiéndose es 0 al momento, y al volver no arrastra lo de antes.
        if (!writing) { _currentSamples.Reset(); Current = 0; }
        else Current = _currentSamples.Add(interval, delta, window);

        // Solo cuenta el tiempo con trabajo y sin pausa: ni pausar ni estar ocioso bajan la media.
        // El tiempo esperando al lector compartido sí cuenta: así la ETA es realista.
        if (!paused && !idle) _workingTime += interval;
        _workingBytes += delta;
        Average = _workingTime >= MinimumAverageWindow ? _workingBytes / _workingTime.TotalSeconds : 0;
    }
}
