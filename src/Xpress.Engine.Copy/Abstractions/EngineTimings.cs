namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Tiempos internos del engine. No son ajustes del cliente: sus valores son los de producción, y
/// las pruebas los acortan para no esperar segundos. Se leen cada vez que se usan, así que un
/// cambio vale desde ese momento.
/// </summary>
internal sealed class EngineTimings
{
    /// <summary>Cuánto se vigila el dispositivo tras un error antes de contarlo como intento.</summary>
    public TimeSpan DeviceProbeWindow { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Tras un error de red, cuánto se vigila el dispositivo antes de contarlo como intento.</summary>
    public TimeSpan NetworkProbeWindow { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Cuánto espera un fichero a que su origen de red vuelva antes de contar el intento.</summary>
    public TimeSpan SourceWaitLimit { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Plazo de una sonda del sistema de ficheros: pasado, se da por colgada.</summary>
    public TimeSpan ProbeTimeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Tras una sonda colgada, cuánto se espera antes de volver a sondear ese destino.</summary>
    public TimeSpan ProbeBackoff { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Sin progreso durante este tiempo, se sondea el destino por si se desconectó.</summary>
    public TimeSpan StallProbeAfter { get; set; } = TimeSpan.FromSeconds(8);

    /// <summary>
    /// Espera mínima entre dos preguntas del espacio libre a un mismo destino. Se pregunta al planificar,
    /// en el hueco entre dos ficheros (sin parcial abierto: valor exacto) y de fondo mientras se escribe,
    /// pero ahí solo vale si dice más libre (un borrado). Un suceso (borrado, cancelación, fin del
    /// trabajo, reenganche) adelanta la siguiente sin esperar a este plazo.
    /// </summary>
    public TimeSpan FreeSpaceInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Espera mínima entre dos escrituras del diario.</summary>
    public TimeSpan JournalDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Cada cuánto se devuelve RAM ociosa mientras hay trabajo.</summary>
    public TimeSpan MaintenanceInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>RAM retenida por debajo de la cual el mantenimiento no devuelve nada.</summary>
    public long MaintainMinRetained { get; set; } = 64L * 1024 * 1024;
}
