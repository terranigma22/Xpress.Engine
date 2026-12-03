namespace Xpress.Engine.Copy;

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
    int FilesRecopied = 0,
    TimeSpan Elapsed = default,
    long ProgressDone = 0,
    long ProgressTotal = 0,
    int FilesRecopying = 0,
    int FilesCancelled = 0,
    int FilesCancelledRecent = 0)
{
    // BytesPerSecond: velocidad media real (la que conviene mostrar; la ETA sale de ella).
    // Elapsed: tiempo trabajando en la sesión, sin pausas ni ratos ociosos (como el Copier).
    // FilesRecopied: ficheros ya entregados que se volvieron a copiar; no suman en Files*/Bytes*.
    // FilesRecopying: recopias pendientes o en curso.
    // FilesCancelled: cancelados en la sesión. FilesCancelledRecent: cancelados desde la última tirada
    // (mientras haya, el destino está «cancelado» y su % no llega a 100).
    // BytesDone/BytesTotal: lo entregado (estadísticas y cobros). ProgressDone/ProgressTotal: lo que
    // se ve avanzar, que además incluye las recopias. El % sale del progreso.
    // CurrentBytesPerSecond: velocidad instantánea; salta mucho con la caché del sistema.
    public double Percent =>
        ProgressTotal > 0 ? 100.0 * ProgressDone / ProgressTotal
        : BytesTotal > 0 ? 100.0 * BytesDone / BytesTotal
        : FilesTotal == FilesDone && FilesRecopying == 0 && FilesCancelledRecent == 0 ? 100 : 0;
}

public sealed record RunningFile(long TransferId, string Name, long BytesWritten, long Length);
