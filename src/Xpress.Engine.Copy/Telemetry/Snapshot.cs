namespace Xpress.Engine.Copy;

/// <summary>Foto del engine en un instante, para pintar una interfaz.</summary>
public sealed record EngineSnapshot(
    IReadOnlyList<TargetSnapshot> Targets,
    long SharedRamInUse,
    long SharedRamCapacity,
    IReadOnlyList<ReaderSnapshot> Readers,   // lectores con trabajo ahora
    bool IsPaused = false,                    // pausa general (CopyEngine.Pause)
    EngineHealthInfo? Health = null,          // salud de los servicios de fondo
    long SharedRamRetained = 0);              // búferes libres guardados en el pool

/// <summary>Salud del engine: si algún servicio de fondo falló y se está recuperando.</summary>
public enum EngineHealth
{
    /// <summary>Todo funciona.</summary>
    Healthy,
    /// <summary>Algo falló; el engine sigue vivo y lo está reintentando.</summary>
    Degraded,
    /// <summary>Se está recuperando de un fallo.</summary>
    Recovering,
    /// <summary>El engine se está cerrando.</summary>
    Stopped,
}

/// <summary>
/// Estado de salud para la interfaz y el registro. Un fallo nunca deja el engine mudo: se publica
/// aquí con el componente y el motivo, y desaparece en cuanto ese componente vuelve a responder.
/// </summary>
/// <param name="State">Salud actual.</param>
/// <param name="Component">Servicio que falló (telemetría, reconexión, planificador…), o null.</param>
/// <param name="Reason">Último error, o null.</param>
/// <param name="Faults">Fallos acumulados desde que arrancó el engine.</param>
/// <param name="SinceUtc">Desde cuándo está en este estado.</param>
public sealed record EngineHealthInfo(EngineHealth State, string? Component, string? Reason, int Faults, DateTime SinceUtc)
{
    /// <summary>Todo bien.</summary>
    public static EngineHealthInfo Healthy { get; } = new(EngineHealth.Healthy, null, null, 0, DateTime.UtcNow);
}

/// <summary>Estado del indexado de un dispositivo, para la interfaz y el registro.</summary>
/// <param name="Depth">Profundidad configurada.</param>
/// <param name="Folders">Carpetas recordadas ahora.</param>
/// <param name="Pending">Carpetas que faltan por leer en la cola de fondo.</param>
/// <param name="Complete">No queda nada por leer.</param>
/// <param name="DiskReads">Lecturas de carpeta hechas en el disco desde que arrancó el índice.</param>
public sealed record IndexInfo(IndexDepth Depth, int Folders, int Pending, bool Complete, long DiskReads);

/// <summary>Qué hace un lector ahora.</summary>
public enum ReaderState
{
    /// <summary>Leyendo.</summary>
    Reading,
    /// <summary>La RAM libre del sistema está por debajo de la reserva: espera a que suba.</summary>
    WaitingFreeRam,
    /// <summary>Sus destinos tienen ocupada su RAM: espera a que escriban.</summary>
    WaitingWriters,
    /// <summary>Sus destinos están pausados.</summary>
    WaitingPaused,
    /// <summary>Ya leyó todo lo que tenía; sus destinos terminan de escribir.</summary>
    Finished,
    /// <summary>Sin trabajo.</summary>
    Idle,
    /// <summary>Lo pausaron: no empieza a leer ningún fichero nuevo hasta que lo continúen.</summary>
    Paused,
}

/// <summary>
/// Un lector: el compartido de un volumen de origen o el propio de un destino aislado.
/// </summary>
/// <param name="Volume">Volumen de origen que lee.</param>
/// <param name="IsIsolated">Es el lector propio de un destino aislado.</param>
/// <param name="TargetId">El destino aislado dueño de este lector, o null si es compartido.</param>
/// <param name="State">Qué hace ahora: leer o por qué espera.</param>
/// <param name="File">Fichero que lee ahora, o null.</param>
/// <param name="FileLength">Tamaño de ese fichero.</param>
/// <param name="FileRead">Lo leído de ese fichero.</param>
/// <param name="BytesRead">Lo leído en la sesión.</param>
/// <param name="FilesRead">Ficheros leídos enteros en la sesión.</param>
/// <param name="BytesPerSecond">Velocidad de lectura.</param>
/// <param name="TargetIds">Destinos a los que va el fichero actual.</param>
/// <param name="BytesTotal">Lo leído en la sesión más lo que le queda (el fichero actual y su cola).</param>
/// <param name="FilesTotal">Ficheros leídos más los que le quedan, contando el actual.</param>
/// <param name="Id">Identidad del lector: la misma aunque cambie el disco del que lee.</param>
/// <param name="Previous">Volumen del que leía antes de cambiar de lector, o null.</param>
/// <param name="Reading">Ficheros que lee ahora (puede leer varios a la vez).</param>
/// <param name="Parallel">Cuántos ficheros lee a la vez, como mucho (de su disco y de cada ayudante).</param>
/// <param name="Helpers">Discos que le ayudan.</param>
/// <param name="Paused">Lo pausaron (<see cref="CopyEngine.PauseReader"/>): no empieza ficheros nuevos.</param>
public sealed record ReaderSnapshot(
    string Volume,
    bool IsIsolated,
    int? TargetId,
    string? File,
    long FileLength,
    long FileRead,
    long BytesRead,
    int FilesRead,
    double BytesPerSecond,
    ReaderState State,
    IReadOnlyList<int> TargetIds,
    long BytesTotal = 0,
    int FilesTotal = 0,
    Guid Id = default,
    string? Previous = null,
    int Reading = 0,
    int Parallel = 1,
    IReadOnlyList<ReaderHelperInfo>? Helpers = null,
    bool Paused = false);

/// <summary>Un disco que ayuda a un lector.</summary>
/// <param name="Folder">Carpeta del ayudante que corresponde a lo que lee el lector.</param>
/// <param name="Volume">Volumen del ayudante.</param>
/// <param name="FilesRead">Ficheros que leyó él en la sesión.</param>
/// <param name="BytesRead">Lo que leyó él en la sesión.</param>
/// <param name="BytesPerSecond">Su velocidad de lectura.</param>
/// <param name="Reading">Ficheros que lee ahora.</param>
public sealed record ReaderHelperInfo(string Folder, string Volume, int FilesRead, long BytesRead, double BytesPerSecond, int Reading);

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
    int FilesCancelledRecent = 0,
    int FilesDeleted = 0,
    int FilesMoved = 0,
    long RamInUse = 0,
    long RamLimit = 0,
    IndexInfo? Index = null,
    int FilesNoRoom = 0,
    long BytesNoRoom = 0,
    long BytesRemaining = 0,
    long? FreeBytes = null,
    long? FreeAfter = null,
    string? Alias = null)
{
    // Alias: el que le puso el cliente (Target.Alias); null sin alias.
    // BytesRemaining: lo que aún falta por escribir en el dispositivo (lo pendiente y las recopias, menos
    // lo ya escrito de lo que está en curso). FreeBytes: su espacio libre ahora (la última vez que se le
    // preguntó menos lo escrito desde entonces); null si no lo dice. FreeAfter: el libre que le quedará al
    // terminar su trabajo (FreeBytes − BytesRemaining); null si no se sabe el libre.
    // FilesNoRoom/BytesNoRoom: la lista «No caben» (Target.GetNoRoom). No cuentan en Files*/Bytes*:
    // no están ni van a estar en el dispositivo hasta que se re-encolen.
    // RamInUse/RamLimit: lo leído que espera en RAM a escribirse en este destino, y su tope.
    // FilesDeleted/FilesMoved: borrados y movidos en la sesión por Diferencias, Espejo o Sincronización.
    // BytesPerSecond: velocidad media de la sesión (estadísticas; la ETA sale de ella).
    // Elapsed: tiempo trabajando en la sesión, sin pausas ni ratos ociosos (como el Copier).
    // FilesRecopied: ficheros ya entregados que se volvieron a copiar; no suman en Files*/Bytes*.
    // FilesRecopying: recopias pendientes o en curso.
    // FilesCancelled: cancelados en la sesión. FilesCancelledRecent: cancelados desde la última tirada
    // (mientras haya, el destino está «cancelado» y su % no llega a 100).
    // BytesDone/BytesTotal: lo entregado (estadísticas y cobros). ProgressDone/ProgressTotal: lo que
    // se ve avanzar: una recopia pendiente vuelve a contar como por copiar. El % sale del progreso.
    // CurrentBytesPerSecond: la del momento, la media de las muestras cerradas de la ventana (EngineOptions.SpeedWindow partida en EngineOptions.SpeedSamples).
    // Con algo aún por terminar nunca llega a 100: el último fichero puede estar escrito entero y
    // aún volcándose al disco y renombrándose.
    public double Percent
    {
        get
        {
            var percent = ProgressTotal > 0 ? 100.0 * ProgressDone / ProgressTotal
                : BytesTotal > 0 ? 100.0 * BytesDone / BytesTotal
                : FilesTotal == FilesDone && FilesRecopying == 0 && FilesCancelledRecent == 0 ? 100 : 0;
            var open = FilesDone < FilesTotal || FilesRecopying > 0 || Running.Count > 0;
            return open ? Math.Min(percent, 99.9) : percent;
        }
    }
}

/// <summary>Un fichero en curso hacia un destino.</summary>
/// <param name="TransferId">Id de la transferencia.</param>
/// <param name="Name">Ruta dentro del destino.</param>
/// <param name="BytesWritten">Lo escrito.</param>
/// <param name="Length">Tamaño.</param>
/// <param name="IsWriting">Se está escribiendo; si no, ya está leído y espera su turno en el destino.</param>
public sealed record RunningFile(long TransferId, string Name, long BytesWritten, long Length, bool IsWriting = true);
