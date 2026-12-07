using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// Piezas que el cliente puede sustituir por las suyas. Todo es opcional: lo que se deja en
/// <c>null</c> usa la pieza de serie, que es la que el engine usa sin configurar nada.
/// </summary>
/// <example>
/// <code>
/// var engine = CopyEngine.Create(services: new EngineServices { Clock = miReloj });
/// </code>
/// </example>
public sealed class EngineServices
{
    /// <summary>La hora del engine. Por defecto, <see cref="SystemClock"/>.</summary>
    public IClock? Clock { get; init; }

    /// <summary>Tiempos internos (sondas, mantenimiento, diario). Solo para pruebas.</summary>
    internal EngineTimings? Timings { get; init; }

    /// <summary>Las piezas efectivas: las del cliente y, para lo que falte, las de serie.</summary>
    internal ResolvedServices Resolve() => new(
        Clock ?? SystemClock.Instance,
        Timings ?? new EngineTimings());
}
