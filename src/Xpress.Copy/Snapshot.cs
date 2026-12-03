namespace Xpress.Copy;

/// <summary>Foto del engine en un instante, para pintar una interfaz.</summary>
public sealed record EngineSnapshot(
    IReadOnlyList<TargetSnapshot> Targets,
    long SharedRamInUse,
    long SharedRamCapacity,
    IReadOnlyList<string> ActiveReaders);   // volúmenes de origen que se están leyendo ahora

public sealed record TargetSnapshot(
    int Id,
    string Root,
    bool IsIsolated,
    bool IsPaused,
    bool IsConnected,
    int Priority,
    long BytesDone,
    long BytesTotal,
    int FilesDone,
    int FilesTotal,
    int FilesFailed,
    int FilesSkipped,
    double BytesPerSecond,
    double CurrentBytesPerSecond,
    TimeSpan? Eta,
    IReadOnlyList<RunningFile> Running,
    int FilesRecopied = 0)
{
    // BytesPerSecond: velocidad media real (la que conviene mostrar; la ETA sale de ella).
    // FilesRecopied: ficheros ya entregados que se volvieron a copiar; no suman en Files*/Bytes*.
    // CurrentBytesPerSecond: velocidad instantánea; salta mucho con la caché del sistema.
    public double Percent => BytesTotal == 0 ? (FilesTotal == FilesDone ? 100 : 0) : 100.0 * BytesDone / BytesTotal;
}

public sealed record RunningFile(long TransferId, string Name, long BytesWritten, long Length);
