namespace Xpress.Copy;

/// <summary>Un fichero del origen, ya expandido.</summary>
public sealed record SourceFile(string FullPath, string RelativePath, long Length, DateTime LastWriteUtc);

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
public sealed record FileCompleted(TransferInfo Transfer) : CopyEvent;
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
