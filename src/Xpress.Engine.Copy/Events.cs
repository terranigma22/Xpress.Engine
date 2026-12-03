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
public sealed record FileSkipped(TransferInfo Transfer, string Reason) : CopyEvent;

/// <summary>Falló un intento y se volverá a copiar el fichero entero.</summary>
public sealed record FileRetrying(TransferInfo Transfer, int Attempt, string Reason) : CopyEvent;

public sealed record FileFailed(TransferInfo Transfer, string Reason) : CopyEvent;
public sealed record FileCancelled(TransferInfo Transfer) : CopyEvent;

/// <summary>Un destino compartido pausado se soltó del fichero en curso; lo copiará entero al continuar.</summary>
public sealed record FileRequeued(TransferInfo Transfer, string Reason) : CopyEvent;

/// <summary>Un destino se desconectó. Su sesión sigue viva y espera a que vuelva o se cancele.</summary>
public sealed record TargetDisconnected(int TargetId, string Root) : CopyEvent;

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
public sealed record ItemFailed(long JobId, string Path, string Reason) : CopyEvent;

public sealed record JobFinished(long JobId, JobResult Result) : CopyEvent;

/// <summary>Resumen de un trabajo terminado. <c>Failed</c> incluye las rutas que no se pudieron recorrer.</summary>
public sealed record JobResult(int Completed, int Skipped, int Failed, int Cancelled);
