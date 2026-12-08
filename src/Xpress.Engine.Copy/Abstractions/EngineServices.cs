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
public sealed record EngineServices
{
    /// <summary>La hora del engine. Por defecto, <see cref="SystemClock"/>.</summary>
    public IClock? Clock { get; init; }

    /// <summary>A qué volumen pertenece cada ruta de origen. Por defecto, <see cref="MountVolumeResolver"/>.</summary>
    public IVolumeResolver? VolumeResolver { get; init; }

    /// <summary>Si el dispositivo de un destino está. Por defecto, <see cref="FileSystemDeviceProbe"/>.</summary>
    public IDeviceProbe? DeviceProbe { get; init; }

    /// <summary>Tiempos internos (sondas, mantenimiento, diario). Solo para pruebas.</summary>
    internal EngineTimings? Timings { get; init; }

    /// <summary>Qué fichero lee ahora cada lector compartido. Por defecto, <see cref="XpressPriority"/>.</summary>
    public IPriorityStrategy? PriorityStrategy { get; init; }

    /// <summary>Qué se recorre al expandir una carpeta tirada. Por defecto, <see cref="HiddenAndSystemFilter"/>.</summary>
    public IFileFilter? FileFilter { get; init; }

    /// <summary>
    /// Dónde va el historial del día. Por defecto, <see cref="FileHistorySink"/> en
    /// <see cref="EngineOptions.HistoryDir"/> (sin carpeta, no hay historial). Uno del cliente lo
    /// cierra el cliente; el de serie, el engine.
    /// </summary>
    public IHistorySink? HistorySink { get; init; }

    /// <summary>
    /// Dónde se guarda el diario. Por defecto, <see cref="FileJournalStore"/> en
    /// <see cref="EngineOptions.JournalPath"/> (sin ruta, no hay diario).
    /// </summary>
    public IJournalStore? JournalStore { get; init; }

    /// <summary>
    /// La papelera del sistema, para mover con <see cref="SourceRemoval.Recycle"/>. Por defecto,
    /// ninguna: el núcleo solo borra del todo.
    /// </summary>
    public IRecycleBin? RecycleBin { get; init; }

    /// <summary>Puntos de observación de la E/S. Solo para pruebas.</summary>
    internal IEngineIo? Io { get; init; }

    /// <summary>Las piezas efectivas: las del cliente y, para lo que falte, las de serie.</summary>
    internal ResolvedServices Resolve(EngineOptions options) => new(
        Clock ?? SystemClock.Instance,
        VolumeResolver ?? MountVolumeResolver.Instance,
        DeviceProbe ?? FileSystemDeviceProbe.Instance,
        FileFilter ?? HiddenAndSystemFilter.Instance,
        PriorityStrategy ?? XpressPriority.Instance,
        HistorySink,
        JournalStore ?? (options.JournalPath is { } path ? new FileJournalStore(path) : null),
        Timings ?? new EngineTimings(),
        Io ?? NoEngineIo.Instance,
        RecycleBin);
}
