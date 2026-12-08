namespace Xpress.Engine.Copy;

/// <summary>Un fichero del origen, ya expandido.</summary>
/// <summary>Un fichero de origen y de dónde viene, para calcular su ruta en cada destino.</summary>
/// <param name="FullPath">Ruta completa del fichero de origen.</param>
/// <param name="Length">Tamaño en bytes.</param>
/// <param name="LastWriteUtc">Fecha de modificación.</param>
/// <param name="VolumeRoot">Raíz del volumen de origen (<c>E:\</c>, <c>\\srv\recurso\</c> o el punto de montaje).</param>
/// <param name="DropFolder">La carpeta que se tiró, o null si se tiró el fichero suelto.</param>
public sealed record SourceFile(string FullPath, long Length, DateTime LastWriteUtc, string VolumeRoot, string? DropFolder)
{
    /// <summary>Nombre del fichero.</summary>
    public string Name => Path.GetFileName(FullPath);
}

/// <summary>Un fichero hacia un destino, visto desde fuera del engine.</summary>
public sealed record TransferInfo(
    long Id,
    long JobId,
    int TargetId,
    string SourcePath,
    string DestinationPath,
    long Length);

/// <summary>Base de todos los eventos del engine.</summary>
public abstract record CopyEvent
{
    public DateTime At { get; } = DateTime.UtcNow;
}

public sealed record FileStarted(TransferInfo Transfer) : CopyEvent;
/// <param name="Transfer">El fichero y su destino.</param>
/// <param name="Repeat">
/// Ya se había entregado a este destino en la sesión (lo borraron en el dispositivo y se volvió a
/// tirar): se copió otra vez, pero no es una entrega nueva y no debe contarse ni cobrarse.
/// </param>
public sealed record FileCompleted(TransferInfo Transfer, bool Repeat = false) : CopyEvent;

/// <summary>Un fichero entregado a un destino en la sesión (una entrada por fichero, nunca repetida).</summary>
/// <param name="RelativePath">Ruta dentro del destino (la clave: una entrada por ruta).</param>
/// <param name="SourcePath">Ruta del origen en la última copia.</param>
/// <param name="Length">Tamaño en bytes.</param>
/// <param name="SourceLastWriteUtc">Fecha del origen en la última copia.</param>
/// <param name="FirstCopiedUtc">Primera vez que se entregó.</param>
/// <param name="LastCopiedUtc">Última vez que se copió.</param>
/// <param name="Copies">Veces que se copió: más de 1 si se volvió a copiar (borrado en el dispositivo, o reemplazado desde otro origen o con otra fecha o tamaño). Cuenta una sola entrega.</param>
public sealed record DeliveredFile(
    string RelativePath,
    string SourcePath,
    long Length,
    DateTime SourceLastWriteUtc,
    DateTime FirstCopiedUtc,
    DateTime LastCopiedUtc,
    int Copies);
public sealed record FileSkipped(TransferInfo Transfer, string Reason) : CopyEvent
{
    /// <summary>Código estable de <c>Reason</c> (el texto va en el idioma de <see cref="EngineOptions.Culture"/>).</summary>
    public ReasonCode Code { get; init; }
}

/// <summary>Falló un intento y se volverá a copiar el fichero entero.</summary>
public sealed record FileRetrying(TransferInfo Transfer, int Attempt, string Reason) : CopyEvent
{
    /// <summary>Código estable de <c>Reason</c> (el texto va en el idioma de <see cref="EngineOptions.Culture"/>).</summary>
    public ReasonCode Code { get; init; }
}

public sealed record FileFailed(TransferInfo Transfer, string Reason) : CopyEvent
{
    /// <summary>Código estable de <c>Reason</c> (el texto va en el idioma de <see cref="EngineOptions.Culture"/>).</summary>
    public ReasonCode Code { get; init; }
}
public sealed record FileCancelled(TransferInfo Transfer) : CopyEvent;

/// <summary>
/// Al encolar una tirada en un destino no cupo todo: desde el primer fichero que no cabía, ese y lo que
/// lo seguía en la tirada fue a su lista «No caben» (<see cref="Target.GetNoRoom"/>). Uno por destino y tirada.
/// </summary>
/// <param name="JobId">El trabajo de la tirada.</param>
/// <param name="TargetId">El destino.</param>
/// <param name="Files">Ficheros que no cupieron.</param>
/// <param name="Bytes">Lo que suman.</param>
/// <param name="Free">El espacio libre que dijo el destino al planificar.</param>
public sealed record FilesNoRoom(long JobId, int TargetId, int Files, long Bytes, long Free) : CopyEvent;

/// <summary>
/// Ficheros de «No caben» que se volvieron a encolar: a mano (<see cref="Target.RequeueNoRoom"/>) o
/// solos al haber sitio (<see cref="TargetConfig.AutoRequeueNoRoom"/>). Lo que siga sin caber vuelve a la lista.
/// </summary>
/// <param name="JobId">El trabajo con lo re-encolado.</param>
/// <param name="TargetId">El destino.</param>
/// <param name="Files">Ficheros que salen de la lista para planificarse otra vez.</param>
/// <param name="Bytes">Lo que suman.</param>
/// <param name="Auto">Lo hizo el engine solo.</param>
public sealed record NoRoomRequeued(long JobId, int TargetId, int Files, long Bytes, bool Auto) : CopyEvent;

/// <summary>Un destino compartido pausado se soltó del fichero en curso; lo copiará entero al continuar.</summary>
public sealed record FileRequeued(TransferInfo Transfer, string Reason) : CopyEvent
{
    /// <summary>Código estable de <c>Reason</c> (el texto va en el idioma de <see cref="EngineOptions.Culture"/>).</summary>
    public ReasonCode Code { get; init; }
}

/// <summary>Un destino se desconectó. Su sesión sigue viva y espera a que vuelva o se cancele.</summary>
public sealed record TargetDisconnected(int TargetId, string Root) : CopyEvent;

/// <summary>
/// Se cambió de lector: lo pendiente que se leía de <c>FromFolder</c> (en <c>FromVolume</c>) se lee
/// ahora de <c>ToFolder</c>. <c>ReaderId</c> es el mismo lector antes y después.
/// </summary>
public sealed record SourceSwitched(Guid ReaderId, string FromVolume, string ToVolume, string FromFolder, string ToFolder, int Files, long Bytes) : CopyEvent;

/// <summary>Un destino desconectado volvió y continúa. <c>How</c>: marca, identidad, ruta o manual.</summary>
public sealed record TargetReconnected(int TargetId, string OldRoot, string NewRoot, string How) : CopyEvent;

/// <summary>
/// Llegó un dispositivo que podría ser el de varias sesiones desconectadas: el engine no adivina.
/// Entró como destino nuevo; el cliente decide con <c>Target.Reconnect</c> o cancelando.
/// </summary>
public sealed record ReconnectAmbiguous(int NewTargetId, IReadOnlyList<int> CandidateTargetIds) : CopyEvent;

/// <summary>Llegó un dispositivo con los mismos datos de identidad que otro conectado. Aviso informativo.</summary>
public sealed record DuplicateIdentity(int NewTargetId, int ExistingTargetId) : CopyEvent;

/// <summary>Una ruta que se tiró al engine no se pudo recorrer (no existe, sin permisos...).</summary>
public sealed record ItemFailed(long JobId, string Path, string Reason) : CopyEvent
{
    /// <summary>Código estable de <c>Reason</c> (el texto va en el idioma de <see cref="EngineOptions.Culture"/>).</summary>
    public ReasonCode Code { get; init; }
}

/// <summary>Se borró del destino un fichero que no estaba en lo tirado (Diferencias, Espejo, Sincronización).</summary>
/// <param name="JobId">El trabajo.</param>
/// <param name="TargetId">El destino.</param>
/// <param name="Path">Ruta dentro del destino.</param>
/// <param name="Length">Tamaño en bytes.</param>
public sealed record FileDeleted(long JobId, int TargetId, string Path, long Length) : CopyEvent;

/// <summary>Sincronización: un fichero del destino se movió a su sitio en vez de copiarse.</summary>
/// <param name="JobId">El trabajo.</param>
/// <param name="TargetId">El destino.</param>
/// <param name="From">Dónde estaba, dentro del destino.</param>
/// <param name="To">Dónde quedó, dentro del destino.</param>
/// <param name="Length">Tamaño en bytes.</param>
public sealed record FileMoved(long JobId, int TargetId, string From, string To, long Length) : CopyEvent;

/// <summary>Un fichero de una vista previa de sincronización (ruta dentro del destino).</summary>
public sealed record SyncFile(string Path, long Length);

/// <summary>
/// Lo que quitaría de un destino <see cref="CopyEngine.PlanRemoval"/>: lo contrario de una tirada.
/// </summary>
/// <param name="TargetId">El destino.</param>
/// <param name="Root">Su raíz.</param>
/// <param name="Remove">Ficheros que se quitan: los que la tirada dejaría ahí y son el mismo fichero.</param>
/// <param name="Different">Están en esa ruta pero son otro fichero (otro tamaño o fecha): se dejan.</param>
/// <param name="Missing">Cuántos de lo tirado no están en el destino.</param>
/// <param name="Folders">Carpetas de la tirada que se quitan si se quedan vacías, de la más honda hacia arriba.</param>
/// <param name="Refused">Por qué no se puede (dispositivo desconectado), o null.</param>
public sealed record RemovalPlan(int TargetId, string Root, IReadOnlyList<SyncFile> Remove, IReadOnlyList<SyncFile> Different,
    int Missing, IReadOnlyList<string> Folders, string? Refused)
{
    /// <summary>Código estable de <c>Refused</c> (null si se puede).</summary>
    public MessageCode? RefusedCode { get; init; }

    public long RemoveBytes => Remove.Sum(f => f.Length);
}

/// <summary>Un fichero que se movería dentro del destino.</summary>
public sealed record SyncMove(string From, string To, long Length);

/// <summary>
/// Lo que haría una tirada en un destino (<see cref="CopyEngine.PlanSync"/>): borrar, mover y copiar.
/// Si <c>Refused</c> no es null, ese destino no se toca, y dice por qué.
/// </summary>
public sealed record SyncPlan(int TargetId, string Root, IReadOnlyList<string> Scopes,
    IReadOnlyList<SyncFile> Delete, IReadOnlyList<SyncMove> Move, IReadOnlyList<SyncFile> Copy, string? Refused)
{
    /// <summary>Código estable de <c>Refused</c> (null si se puede).</summary>
    public ReasonCode? RefusedCode { get; init; }

    public long DeleteBytes => Delete.Sum(f => f.Length);
    public long CopyBytes => Copy.Sum(f => f.Length);
}

public sealed record JobFinished(long JobId, JobResult Result) : CopyEvent;

/// <summary>
/// Resumen de un trabajo terminado. <c>Failed</c> incluye las rutas que no se pudieron recorrer.
/// Al mover: <c>SourcesRemoved</c>, los orígenes ya quitados; <c>SourcesKept</c>, los que se quedan
/// (o esperan a un destino: si luego se completa, se quitan y llega <see cref="SourceRemoved"/>).
/// <c>NoRoom</c>: los que no cupieron y fueron a «No caben» (no cuentan en <c>Skipped</c> ni en <c>Failed</c>).
/// </summary>
public sealed record JobResult(int Completed, int Skipped, int Failed, int Cancelled, int SourcesRemoved = 0, int SourcesKept = 0, int NoRoom = 0);

/// <summary>Mover: el origen ya estaba en todos sus destinos y se quitó.</summary>
/// <param name="JobId">El trabajo que lo movió.</param>
/// <param name="Path">La ruta del origen.</param>
/// <param name="Recycled">Fue a la papelera (si no, se borró del todo).</param>
public sealed record SourceRemoved(long JobId, string Path, bool Recycled) : CopyEvent;

/// <summary>Mover: el origen se queda (algún destino no lo tiene, se canceló, cambió o no se pudo quitar).</summary>
public sealed record SourceKept(long JobId, string Path, string Reason) : CopyEvent
{
    /// <summary>Código estable de <c>Reason</c>.</summary>
    public ReasonCode Code { get; init; }
}
