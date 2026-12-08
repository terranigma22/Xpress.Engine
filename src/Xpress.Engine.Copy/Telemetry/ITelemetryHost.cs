namespace Xpress.Engine.Copy.Internal;

/// <summary>Lo que <see cref="TelemetryService"/> necesita del núcleo.</summary>
internal interface ITelemetryHost
{
    /// <summary>El candado del núcleo.</summary>
    Lock Sync { get; }

    /// <summary>Los destinos registrados ahora. Bajo el candado.</summary>
    IReadOnlyCollection<Target> RegisteredTargets { get; }

    /// <summary>Las estadísticas de los lectores vivos. Bajo el candado.</summary>
    IReadOnlyCollection<ReaderStats> ReaderStats { get; }

    /// <summary>El dispositivo no responde: se da por desconectado. Bajo el candado.</summary>
    void MarkDisconnected(Target target);

    /// <summary>Se acaba de medir el libre de un destino (de fondo, fuera del candado).</summary>
    void FreeSampled(Target target, long free);
}
