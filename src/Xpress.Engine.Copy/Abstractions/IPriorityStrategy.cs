namespace Xpress.Engine.Copy;

/// <summary>
/// Decide qué fichero lee ahora el lector compartido de un volumen, entre los que pueden leerse ya
/// (destinos sin pausa, con sitio en su RAM). Se puede sustituir con
/// <see cref="EngineServices.PriorityStrategy"/>. Se llama con el candado del engine cogido: debe
/// ser rápida, no bloquear y no llamar al engine.
/// </summary>
public interface IPriorityStrategy
{
    /// <summary>El candidato que se lee ahora. La lista nunca está vacía.</summary>
    ReadCandidate Pick(IReadOnlyList<ReadCandidate> candidates);
}

/// <summary>Un fichero que el lector compartido puede leer ahora, con los destinos a los que iría.</summary>
/// <param name="SourcePath">Ruta completa del origen.</param>
/// <param name="Length">Tamaño.</param>
/// <param name="Targets">Los destinos que lo recibirían en esta lectura, uno por transferencia (un destino sale dos veces si espera el fichero en dos carpetas).</param>
/// <param name="AllTargetsReady">Entran todos los destinos que esperan ese fichero (ninguno se quedaría para otra lectura).</param>
/// <param name="CopyFirst">Algún destino pidió copiarlo primero (<see cref="Target.CopyFirst"/>).</param>
/// <param name="FirstOrder">Orden en que se pidió primero (menor, antes); <see cref="long.MaxValue"/> si no se pidió.</param>
/// <param name="Arrival">Orden de llegada (menor, antes).</param>
public sealed record ReadCandidate(
    string SourcePath,
    long Length,
    IReadOnlyList<Target> Targets,
    bool AllTargetsReady,
    bool CopyFirst,
    long FirstOrder,
    long Arrival);

/// <summary>
/// La pieza de serie, el orden de Xpress: lo pedido primero (en el orden en que se pidió), el destino
/// con más prioridad, el fichero al que entran todos sus destinos, el que va a más destinos y el que
/// llegó antes.
/// </summary>
public sealed class XpressPriority : IPriorityStrategy
{
    /// <summary>La instancia única: no tiene estado.</summary>
    public static XpressPriority Instance { get; } = new();

    private XpressPriority()
    {
    }

    public ReadCandidate Pick(IReadOnlyList<ReadCandidate> candidates) => candidates
        .OrderByDescending(c => c.CopyFirst)
        .ThenBy(c => c.FirstOrder)
        .ThenByDescending(c => c.Targets.Max(t => t.Priority))
        .ThenByDescending(c => c.AllTargetsReady)
        .ThenByDescending(c => c.Targets.Count)
        .ThenBy(c => c.Arrival)
        .First();
}
