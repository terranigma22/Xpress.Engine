namespace Xpress.Engine.Index;

/// <summary>Cómo está lo que se sabe de un sitio.</summary>
internal enum PlaceState
{
    /// <summary>Aún no se ha leído nunca, o se está leyendo por primera vez.</summary>
    Reading,

    /// <summary>Al día.</summary>
    Ready,

    /// <summary>Se busca en lo que se sabía mientras se pone al día.</summary>
    Updating,

    /// <summary>No está conectado: se busca en lo último que se supo.</summary>
    Away,
}

/// <summary>Qué espera un sitio de quien entrega las tablas (<see cref="IndexOptions.HasTable"/>).</summary>
internal enum PlaceNeed
{
    Nothing,

    /// <summary>La tabla de nombres entera.</summary>
    Table,

    /// <summary>Lo que cambió desde <see cref="PlaceInfo.Stamp"/>; o la tabla, si ya no se puede saber.</summary>
    Changes,
}

/// <summary>Un disco o una carpeta del índice, en un instante.</summary>
/// <param name="Path">Dónde está ahora; si no está conectado, dónde estuvo.</param>
/// <param name="Volume">El nombre de su disco, si se sabe: dice cuál hay que enchufar.</param>
/// <param name="ReadAt">Cuándo se leyó entero por última vez.</param>
/// <param name="Stamp">Hasta dónde está al día, en palabras de quien entrega: el motor solo lo guarda. Null si nunca le entregaron nada.</param>
internal sealed record PlaceInfo(Guid Id, string Path, string? Volume, PlaceState State, int Files, int Folders, long Bytes, DateTimeOffset? ReadAt,
    PlaceNeed Needs = PlaceNeed.Nothing, string? Stamp = null);
