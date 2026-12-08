using Xpress.Engine.Devices;

namespace Xpress.Engine.Host.Models;

/// <summary>Un dispositivo montado que se puede usar como destino.</summary>
/// <param name="Id">Identificador estable del volumen (para recordar el tipo elegido a mano).</param>
/// <param name="IsSystem">El disco del propio equipo: se lista, pero nunca se activa solo (suele ser el origen).</param>
/// <param name="Kind">Tipo efectivo, como en el Copier: boot, hdd, external, memory, cell, network.</param>
/// <param name="DetectedKind">El tipo que detectó el sistema; distinto de <paramref name="Kind"/> si se cambió a mano.</param>
/// <param name="Bus">Conexión del disco: USB, SATA, NVMe, SAS, RAID...</param>
/// <param name="Visible">Sale en Destinos y recibe copias. Oculto: ni se activa solo ni se le tira nada.</param>
/// <param name="CanDelete">Desde el explorador se puede borrar en él.</param>
/// <param name="IndexDepth">Cuánto indexa: off, root, two o full (lo elegido para este dispositivo o su categoría).</param>
/// <param name="IndexCategory">Profundidad de su categoría: lo que se aplica al encender la casilla sin override.</param>
/// <param name="Index">Cómo va el indexado (null si no indexa o aún no se ha creado).</param>
/// <param name="Alias">Alias que le puso el usuario; si lo tiene, se enseña en lugar de <paramref name="Name"/>.</param>
public sealed record Device(
    string Id, string Name, string Root, long TotalBytes, long FreeBytes, string Format, bool IsSystem, int? TargetId,
    string Kind, string DetectedKind, string Bus, string? Model, bool Visible, bool CanDelete,
    string IndexDepth, string IndexCategory, DeviceIndexState? Index,
    [property: System.Text.Json.Serialization.JsonIgnore] DeviceIdentity Identity,
    string? Alias = null);

/// <summary>Progreso del indexado de un dispositivo.</summary>
public sealed record DeviceIndexState(string Depth, int Folders, int Pending, bool Complete, long Reads);
