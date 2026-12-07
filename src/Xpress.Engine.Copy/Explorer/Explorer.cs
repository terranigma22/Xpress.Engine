namespace Xpress.Engine.Copy;

/// <summary>Cómo está un fichero del destino para el engine en esta sesión.</summary>
public enum EntryState
{
    /// <summary>Ya estaba o lo puso otro: el engine no lo tocó en la sesión.</summary>
    None,
    /// <summary>Entregado en esta sesión.</summary>
    Delivered,
    /// <summary>Escribiéndose ahora (ver <see cref="BrowseEntry.Progress"/>).</summary>
    Copying,
    /// <summary>Tirado y esperando turno (aún puede no existir en el disco).</summary>
    Queued,
    /// <summary>Falló en esta sesión.</summary>
    Failed,
    /// <summary>Un <c>.xpart</c> que quedó de una copia que ya no sigue.</summary>
    Partial,
}

/// <summary>Una entrada de una carpeta del destino.</summary>
/// <param name="Name">Nombre.</param>
/// <param name="Path">Ruta dentro del destino.</param>
/// <param name="IsFolder">Es una carpeta.</param>
/// <param name="Length">Tamaño en bytes (0 en carpetas).</param>
/// <param name="LastWriteUtc">Fecha de modificación (default si aún no existe).</param>
/// <param name="State">Estado del fichero (en carpetas, <see cref="EntryState.None"/>).</param>
/// <param name="Progress">De 0 a 1 mientras se copia.</param>
/// <param name="Pending">En carpetas: ficheros copiándose o en cola dentro.</param>
/// <param name="Failed">En carpetas: ficheros que fallaron dentro.</param>
/// <param name="Items">En carpetas: cuántos elementos tiene, si ya se leyó (memoria del explorador).</param>
/// <param name="Size">En carpetas: lo que ocupa todo lo de dentro, si ya se leyó entero.</param>
public sealed record BrowseEntry(string Name, string Path, bool IsFolder, long Length, DateTime LastWriteUtc,
    EntryState State, double Progress, int Pending, int Failed, int? Items = null, long? Size = null);

/// <summary>El contenido de una carpeta del destino.</summary>
/// <param name="Folder">Ruta de la carpeta dentro del destino ("" es la raíz).</param>
/// <param name="Entries">Carpetas primero, luego ficheros, por nombre en orden natural.</param>
/// <param name="Free">Bytes libres del dispositivo (-1 si no se sabe).</param>
/// <param name="Total">Capacidad del dispositivo (-1 si no se sabe).</param>
public sealed record FolderListing(string Folder, IReadOnlyList<BrowseEntry> Entries, long Free, long Total)
{
    /// <summary>Salió de la memoria del explorador, sin leer el disco (se relee detrás).</summary>
    public bool FromCache { get; init; }
}

/// <summary>Lo encontrado al buscar en un destino.</summary>
/// <param name="Entries">Lo encontrado, por ruta en orden natural.</param>
/// <param name="Truncated">Había más: se paró en el límite.</param>
public sealed record SearchResult(IReadOnlyList<BrowseEntry> Entries, bool Truncated);

/// <summary>Cómo va un borrado: ficheros borrados (o que no se pudieron borrar) de los que hay, y bytes liberados.</summary>
public sealed record DeleteProgress(int Files, int Total, long Bytes);

/// <summary>Lo que hizo un borrado.</summary>
/// <param name="Files">Ficheros borrados.</param>
/// <param name="Bytes">Bytes liberados.</param>
/// <param name="Failed">Lo que no se pudo borrar (ruta dentro del destino y motivo).</param>
public sealed record DeleteResult(int Files, long Bytes, IReadOnlyList<(string Path, string Reason)> Failed);
