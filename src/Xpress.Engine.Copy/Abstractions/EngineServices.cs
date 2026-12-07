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

    /// <summary>A qué volumen pertenece cada ruta de origen. Por defecto, <see cref="MountVolumeResolver"/>.</summary>
    public IVolumeResolver? VolumeResolver { get; init; }

    /// <summary>Si el dispositivo de un destino está. Por defecto, <see cref="FileSystemDeviceProbe"/>.</summary>
    public IDeviceProbe? DeviceProbe { get; init; }

    /// <summary>Tiempos internos (sondas, mantenimiento, diario). Solo para pruebas.</summary>
    internal EngineTimings? Timings { get; init; }

    /// <summary>Puntos de observación de la E/S. Solo para pruebas.</summary>
    internal IEngineIo? Io { get; init; }

    /// <summary>Las piezas efectivas: las del cliente y, para lo que falte, las de serie.</summary>
    internal ResolvedServices Resolve() => new(
        Clock ?? SystemClock.Instance,
        VolumeResolver ?? MountVolumeResolver.Instance,
        DeviceProbe ?? FileSystemDeviceProbe.Instance,
        Timings ?? new EngineTimings(),
        Io ?? NoEngineIo.Instance);
}
