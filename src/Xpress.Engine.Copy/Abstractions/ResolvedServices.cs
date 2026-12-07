namespace Xpress.Engine.Copy.Internal;

/// <summary>Las piezas que usa un engine, ya sin nulos (ver <see cref="EngineServices"/>).</summary>
internal sealed record ResolvedServices(
    IClock Clock,
    IVolumeResolver VolumeResolver,
    IDeviceProbe DeviceProbe,
    IFileFilter FileFilter,
    IPriorityStrategy PriorityStrategy,
    IHistorySink? HistorySink,
    IJournalStore? JournalStore,
    EngineTimings Timings,
    IEngineIo Io,
    IRecycleBin? RecycleBin);
