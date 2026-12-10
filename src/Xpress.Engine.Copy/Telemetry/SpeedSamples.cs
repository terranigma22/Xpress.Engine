namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Velocidad del momento por muestras, como el Copier: la ventana (<see cref="EngineOptions.SpeedWindow"/>)
/// se parte en <see cref="EngineOptions.SpeedSamples"/> muestras de la misma duración y la velocidad
/// es la media de las ya cerradas. El número no cambia con cada pulso de telemetría, solo al cerrar
/// una muestra, así que no baila con cada intervalo. Antes de cerrar la primera se usa la muestra
/// abierta: la velocidad es real desde el primer pulso, sin la rampa de tres segundos que se comía
/// el Copier. Se guardan los segundos reales de cada muestra, no se da por hecho que duró lo que
/// debía: un pulso lento no infla la cifra. No es seguro entre hilos: lo usa el bucle de telemetría
/// (o bajo el candado de quien lo contiene).
/// </summary>
internal sealed class SpeedSamples
{
    private readonly double[] _seconds;
    private readonly long[] _bytes;
    private int _next;
    private int _closed;
    private double _openSeconds;
    private long _openBytes;

    public SpeedSamples(int count = 3)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        _seconds = new double[count];
        _bytes = new long[count];
    }

    /// <summary>Bytes por segundo de las muestras cerradas; si aún no hay ninguna, los de la abierta.</summary>
    public double Value
    {
        get
        {
            if (_closed == 0) return _openSeconds > 0 ? _openBytes / _openSeconds : 0;
            double seconds = 0;
            long bytes = 0;
            for (var i = 0; i < _closed; i++)
            {
                seconds += _seconds[i];
                bytes += _bytes[i];
            }
            return seconds > 0 ? bytes / seconds : 0;
        }
    }

    /// <summary>
    /// Añade un intervalo y lo que se movió en él a la muestra abierta; la cierra al completar una
    /// muestra (<paramref name="window"/> partida entre las muestras) y la mete en el anillo.
    /// Devuelve la velocidad resultante.
    /// </summary>
    public double Add(TimeSpan interval, long bytes, TimeSpan window)
    {
        _openSeconds += interval.TotalSeconds;
        _openBytes += bytes;
        var sample = window.TotalSeconds / _seconds.Length;
        if (sample > 0 && _openSeconds >= sample)
        {
            _seconds[_next] = _openSeconds;
            _bytes[_next] = _openBytes;
            _next = (_next + 1) % _seconds.Length;
            if (_closed < _seconds.Length) _closed++;
            _openSeconds = 0;
            _openBytes = 0;
        }
        return Value;
    }

    /// <summary>Sin actividad: se vacía para que al volver no arrastre lo de antes.</summary>
    public void Reset()
    {
        Array.Clear(_seconds);
        Array.Clear(_bytes);
        _next = 0;
        _closed = 0;
        _openSeconds = 0;
        _openBytes = 0;
    }
}
