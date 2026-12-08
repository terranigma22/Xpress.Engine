namespace Xpress.Engine.Devices.Platforms.Mtp;

/// <summary>
/// Lo que el proveedor de teléfonos necesita de WPD (Windows Portable Devices). En Windows es
/// <see cref="WindowsWpd"/>; en los tests, uno falso. Las llamadas pueden tardar: un teléfono
/// responde despacio y nunca se le pregunta desde quien pide la lista.
/// </summary>
internal interface IWpd
{
    /// <summary>Los identificadores PnP de los dispositivos portátiles conectados ahora.</summary>
    IReadOnlyList<string> Devices();

    /// <summary>Datos del dispositivo y de sus almacenamientos. Lanza si no se puede abrir.</summary>
    WpdDevice Read(string pnpId);
}

/// <summary>Un dispositivo portátil tal como lo cuenta WPD.</summary>
/// <param name="Protocol">«MTP: 1.00», «PTP: 1.00»…; solo los MTP son teléfonos para copiar.</param>
/// <param name="Serial">Número de serie del teléfono, si lo da.</param>
/// <param name="Manufacturer">Fabricante.</param>
/// <param name="Model">Modelo.</param>
/// <param name="FriendlyName">Nombre que le puso el usuario o el fabricante.</param>
/// <param name="Storages">Vacía si el teléfono está bloqueado o en «Solo cargar».</param>
internal sealed record WpdDevice(
    string? Protocol,
    string? Serial,
    string? Manufacturer,
    string? Model,
    string? FriendlyName,
    IReadOnlyList<WpdStorage> Storages);

/// <summary>Un almacenamiento del dispositivo (interno, tarjeta SD).</summary>
/// <param name="ObjectId">Id del objeto en esta conexión («s10001»).</param>
/// <param name="PersistentId">Id que se mantiene entre conexiones, si el teléfono lo da.</param>
/// <param name="Description">«Almacenamiento interno compartido», «Tarjeta SD»…</param>
/// <param name="Serial">Número de serie del almacenamiento, si lo da.</param>
/// <param name="Capacity">Tamaño total, en bytes.</param>
/// <param name="Free">Espacio libre, en bytes.</param>
internal sealed record WpdStorage(
    string ObjectId,
    string? PersistentId,
    string? Description,
    string? Serial,
    long Capacity,
    long Free);
