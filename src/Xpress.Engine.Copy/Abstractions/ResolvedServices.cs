namespace Xpress.Engine.Copy.Internal;

/// <summary>Las piezas que usa un engine, ya sin nulos (ver <see cref="EngineServices"/>).</summary>
internal sealed record ResolvedServices(
    IClock Clock,
    IVolumeResolver VolumeResolver,
    IDeviceProbe DeviceProbe,
    EngineTimings Timings,
    IEngineIo Io);
