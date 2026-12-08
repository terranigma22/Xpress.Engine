namespace Xpress.Engine.Copy;

/// <summary>En qué está un fichero de la lista de trabajo de un destino.</summary>
public enum WorkState
{
    /// <summary>Espera su turno (en cola o esperando un reintento).</summary>
    Queued,
    /// <summary>Leído o escribiéndose.</summary>
    Copying,
    /// <summary>Entregado en la sesión.</summary>
    Done,
    /// <summary>No se pudo copiar.</summary>
    Failed,
    /// <summary>
    /// Se canceló. La lista de trabajo ya no lo muestra: cancelar saca el fichero de la lista. Se
    /// conserva por compatibilidad.
    /// </summary>
    Cancelled,
    /// <summary>No cupo en el espacio libre del destino: está en «No caben» (<see cref="Target.GetNoRoom"/>).</summary>
    NoRoom,
}

/// <summary>Un fichero de «No caben» (<see cref="Target.GetNoRoom"/>).</summary>
/// <param name="Id">Su id, para re-encolarlo (<see cref="Target.RequeueNoRoom"/>) o quitarlo (<see cref="Target.RemoveFromWork"/>).</param>
/// <param name="Path">Ruta dentro del destino.</param>
/// <param name="Source">Ruta completa del origen.</param>
/// <param name="Length">Tamaño.</param>
public sealed record NoRoomItem(long Id, string Path, string Source, long Length);

/// <summary>Un fichero de la lista de trabajo de un destino (<see cref="Target.GetWork"/>).</summary>
/// <param name="Id">La transferencia (para cancelarla, adelantarla o quitarla de la lista); 0 si ya se entregó.</param>
/// <param name="Path">Ruta dentro del destino.</param>
/// <param name="Length">Tamaño.</param>
/// <param name="State">En qué está.</param>
/// <param name="Written">Lo escrito, si se está copiando.</param>
/// <param name="First">Se pidió copiarlo primero (<see cref="Target.CopyFirst"/>).</param>
/// <param name="Reason">Por qué falló, si falló.</param>
public sealed record WorkItem(long Id, string Path, long Length, WorkState State, long Written = 0, bool First = false, string? Reason = null);
