namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// El trabajo de un destino tal como lo lleva el núcleo: lo que corre, lo que falló, sus entregas,
/// sus contadores y quién lo atiende. Lo toca solo el engine, bajo <see cref="CopyEngine.Sync"/>
/// (salvo los contadores con <c>Interlocked</c>, que lo dicen).
/// </summary>
internal sealed class TargetWork
{
    /// <summary>
    /// Ficheros que fallaron hacia este dispositivo: no se pierden. Los de un error no definitivo
    /// se copian otra vez solos si el dispositivo se desconecta o vuelve; todos, con
    /// <see cref="Target.RetryFailed"/>. Bajo Sync.
    /// </summary>
    internal List<Transfer> Failed { get; } = [];

    /// <summary>
    /// «No caben»: lo que no cupo en el espacio libre al encolarlo. No son fallos ni cuentan en los
    /// contadores del dispositivo (no están ni van a estar en él hasta que se re-encolen). Bajo Sync.
    /// </summary>
    internal NoRoomList NoRoom { get; } = new();

    /// <summary>El sitio de cada fichero en la lista de trabajo: el de encolado, o el que le dio el usuario. Bajo Sync.</summary>
    internal WorkOrder Order { get; } = new();

    /// <summary>Hay una comprobación automática de «No caben» en marcha. Bajo Sync.</summary>
    internal bool NoRoomChecking { get; set; }

    /// <summary>Llegó otro aviso de sitio nuevo mientras se comprobaba: se mira otra vez al acabar. Bajo Sync.</summary>
    internal bool NoRoomRecheck { get; set; }

    /// <summary>
    /// El último espacio libre que dijo el dispositivo (null si no se sabe) y lo escrito en él
    /// (<see cref="TargetSpeed.Written"/>) en ese momento. Con eso se sabe el libre de ahora sin
    /// preguntarle a cada momento: lo de la muestra menos lo escrito desde entonces. Bajo Sync.
    /// </summary>
    internal long? FreeSample { get; set; }
    internal long FreeSampleWritten { get; set; }

    /// <summary>Apunta lo que dijo el dispositivo de su espacio libre y lo escrito en ese momento. Bajo Sync.</summary>
    internal void NoteFree(long? free, long written)
    {
        FreeSample = free;
        FreeSampleWritten = written;
    }

    /// <summary>
    /// Apunta una medida tomada con el destino escribiendo: solo vale si dice más libre del que sale
    /// de la cuenta. Con un parcial abierto el sistema puede quedarse corto (reservó el fichero entero
    /// o aún no soltó lo borrado), y eso no debe bajar el número; una subida sí es un borrado real.
    /// Bajo Sync.
    /// </summary>
    internal void NoteFreeIfGrew(long? free, long written)
    {
        if (free is not long measured) return;
        if (FreeNow(written) is long counted && measured <= counted) return;
        FreeSample = measured;
        FreeSampleWritten = written;
    }

    /// <summary>El libre de ahora: el de la última muestra menos lo escrito desde entonces. Null si no se sabe. Bajo Sync.</summary>
    internal long? FreeNow(long written) => FreeSample is long free ? Math.Max(0, free - (written - FreeSampleWritten)) : null;

    /// <summary>Hay una pregunta del espacio libre en marcha. Bajo Sync.</summary>
    internal bool FreeSampling { get; set; }

    /// <summary>
    /// La última muestra del libre ya no vale (se borró, se canceló a medias, terminó el trabajo,
    /// volvió el dispositivo): se pregunta otra vez en cuanto esté quieto, sin esperar al intervalo.
    /// Bajo Sync.
    /// </summary>
    internal bool FreeStale { get; set; }

    /// <summary>Cuándo se le preguntó el libre por última vez. Bajo Sync.</summary>
    internal DateTime LastFreeUtc { get; set; } = DateTime.MinValue;

    /// <summary>
    /// Quieto: ningún fichero abierto escribiéndose en él. Solo así el libre que da el sistema es
    /// fiable: con un parcial abierto, el disco ya reservó el fichero entero o aún no soltó la caché.
    /// Bajo Sync.
    /// </summary>
    internal bool IsQuiet => Running.Count == 0;

    /// <summary>Parciales (.xpart) que no se pudieron borrar porque el dispositivo no estaba. Bajo Sync.</summary>
    internal HashSet<string> Leftovers { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Las entregas de este destino y los contadores que salen de ellas. Es el único sitio que sabe
    /// cuántos ficheros y bytes hay en el dispositivo. Bajo <see cref="CopyEngine.Sync"/>.
    /// </summary>
    internal TargetDeliveries Deliveries { get; } = new();

    /// <summary>Le queda trabajo pendiente o en curso. Bajo Sync.</summary>
    internal bool HasOpenWork => Deliveries.FilesDone < Deliveries.FilesTotal || RepeatsOpen > 0 || Running.Count > 0;

    /// <summary>Borrados desde el explorador en curso en este destino. Bajo Sync.</summary>
    internal int DeletesRunning { get; set; }

    /// <summary>Se completa cuando no queda ningún borrado en curso: el planificador lo espera. Bajo Sync.</summary>
    internal TaskCompletionSource? DeletesDone { get; set; }

    /// <summary>Recopias (ficheros ya entregados que se vuelven a copiar) pendientes o en curso. Bajo Sync.</summary>
    internal int RepeatsOpen { get; set; }
    /// <summary>Bytes de las recopias pendientes o en curso (solo para la ETA). Bajo Sync.</summary>
    internal long RepeatBytesOpen { get; set; }
    /// <summary>Recopias terminadas en la sesión. Bajo Sync.</summary>
    internal int FilesRecopied { get; set; }
    /// <summary>Bytes de las recopias terminadas: solo para el progreso que se ve, nunca para lo que se cuenta. Bajo Sync.</summary>
    internal long RecopiedBytes { get; set; }

    /// <summary>Ficheros cancelados en la sesión. Bajo Sync.</summary>
    internal int FilesCancelled { get; set; }
    /// <summary>
    /// Lo cancelado desde la última tirada a este destino: sigue en el progreso que se ve (para que
    /// cancelar no parezca «completado al 100 %») hasta que se le tire algo nuevo. Bajo Sync.
    /// </summary>
    internal int CancelledRecentFiles { get; set; }

    internal long CancelledRecentBytes { get; set; }

    /// <summary>
    /// Bytes compartidos que este destino tiene esperando a ser escritos. Con su tope
    /// (<see cref="MemoryManager.SharedRamOf"/>) decide si el lector le da el siguiente fichero ya o
    /// después. En <see cref="MemoryMode.Throughput"/> un destino lento no frena a los rápidos; en
    /// <see cref="MemoryMode.Bounded"/> el lector espera al más lento solo cuando el fichero no cabe
    /// entero en la RAM libre o se limita la RAM, como el Copier. Con Interlocked.
    /// </summary>
    private long _sharedQueued;
    internal long SharedQueued => Interlocked.Read(ref _sharedQueued);
    internal void AddSharedQueued(long bytes) => Interlocked.Add(ref _sharedQueued, bytes);

    /// <summary>
    /// El último fichero compartido en cola de este destino: cada uno espera al anterior, así un
    /// destino escribe sus ficheros de uno en uno y en orden (un disco mecánico no salta entre dos).
    /// Bajo Sync.
    /// </summary>
    internal Task SharedTail { get; set; } = Task.CompletedTask;

    /// <summary>
    /// Pone en la cola de escritura de este destino un fichero que termina con <paramref name="done"/>.
    /// Devuelve el anterior: este empieza a escribir cuando aquel termina (un destino escribe sus
    /// ficheros de uno en uno y en orden). Bajo Sync.
    /// </summary>
    internal Task EnqueueWrite(Task done)
    {
        var previous = SharedTail;
        SharedTail = done;
        return previous;
    }

    /// <summary>Escritor aislado temporal: existe solo mientras este destino tiene trabajo. Bajo Sync.</summary>
    internal IsolatedWorker? Isolated { get; set; }

    // Estado bajo CopyEngine.Sync.
    internal HashSet<Transfer> Running { get; } = [];
    internal int FilesFailed { get; set; }
    internal int FilesSkipped { get; set; }
    internal int FilesDeleted { get; set; }
    internal int FilesMoved { get; set; }

    // Contadores con Interlocked.
    private long _runningBytes;
    internal long RunningBytes => Interlocked.Read(ref _runningBytes);
    internal void AddRunningBytes(long bytes) => Interlocked.Add(ref _runningBytes, bytes);
}
