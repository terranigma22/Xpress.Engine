namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Velocidad del momento: lo movido en los últimos segundos (<see cref="EngineOptions.SpeedWindow"/>)
/// entre ese tiempo. No arrastra el pasado como una media de sesión ni salta con cada intervalo como
/// una muestra suelta. No es seguro entre hilos: lo usa solo el bucle de telemetría (o bajo el
/// candado de quien lo contiene).
/// </summary>
internal sealed class SpeedWindow
{
    private readonly Queue<(double Seconds, long Bytes)> _samples = new();
    private double _seconds;
    private long _bytes;

    /// <summary>Bytes por segundo en la ventana; 0 si no hay muestras.</summary>
    public double Value => _seconds > 0 ? _bytes / _seconds : 0;

    /// <summary>Añade un intervalo y lo que se movió en él; olvida lo que queda fuera de la ventana.</summary>
    public double Add(TimeSpan interval, long bytes, TimeSpan window)
    {
        _samples.Enqueue((interval.TotalSeconds, bytes));
        _seconds += interval.TotalSeconds;
        _bytes += bytes;
        // Se quitan las más viejas mientras lo que queda siga cubriendo la ventana.
        while (_samples.Count > 1 && _seconds - _samples.Peek().Seconds >= window.TotalSeconds)
        {
            var (s, b) = _samples.Dequeue();
            _seconds -= s;
            _bytes -= b;
        }
        return Value;
    }

    /// <summary>Sin actividad: se vacía para que al volver no arrastre lo de antes.</summary>
    public void Reset()
    {
        _samples.Clear();
        _seconds = 0;
        _bytes = 0;
    }
}
