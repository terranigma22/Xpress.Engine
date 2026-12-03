using Xpress.Engine.Copy;

namespace Xpress.Engine.Devices;

/// <summary>Qué es un dispositivo para un copiador. Decide estructura, lectura y escritura; nunca se adivina por tamaño.</summary>
public enum DeviceKind
{
    /// <summary>El disco del sistema.</summary>
    Boot,
    /// <summary>Disco interno (SATA, NVMe, SAS, RAID…), aunque sea otra partición del disco del sistema.</summary>
    Internal,
    /// <summary>Disco externo (USB o Thunderbolt) de disco fijo.</summary>
    External,
    /// <summary>Memoria USB, tarjeta SD o similar.</summary>
    Memory,
    /// <summary>Celular o tableta.</summary>
    Phone,
    /// <summary>Unidad de red.</summary>
    Network,
}

/// <summary>Por dónde está conectado el disco físico. Es informativo: el tipo ya está en <see cref="DeviceKind"/>.</summary>
public enum DeviceBus
{
    Unknown, Usb, Sata, Nvme, Sas, Raid, Scsi, Ata, SdCard, Thunderbolt, FireWire, AppleFabric, Spaces, Virtual, Network,
}

/// <summary>
/// Un volumen montado. El engine no formatea nada: tamaños en bytes; el nombre para mostrar lo
/// construye la interfaz con <see cref="Label"/> y <see cref="Root"/>.
/// </summary>
/// <param name="Id">Identificador estable del volumen (GUID o UUID); si el sistema no da ninguno, la raíz.</param>
/// <param name="Root">Raíz montada («D:\», «/Volumes/DATOS»).</param>
/// <param name="Label">Etiqueta del volumen, o null si no tiene.</param>
/// <param name="Kind">Tipo detectado por el bus del disco físico.</param>
/// <param name="Bus">Bus del disco físico.</param>
/// <param name="IsRemovable">El sistema dice que el medio es extraíble.</param>
/// <param name="IsSystem">Es el volumen del sistema.</param>
/// <param name="FileSystem">Sistema de ficheros (NTFS, exFAT, APFS…).</param>
/// <param name="TotalBytes">Tamaño total, en bytes.</param>
/// <param name="FreeBytes">Espacio libre disponible, en bytes.</param>
/// <param name="Model">Fabricante y modelo del disco, si se conocen.</param>
/// <param name="Identity">Datos para que el engine reconozca el dispositivo si vuelve con otra ruta.</param>
public sealed record DeviceInfo(
    string Id,
    string Root,
    string? Label,
    DeviceKind Kind,
    DeviceBus Bus,
    bool IsRemovable,
    bool IsSystem,
    string FileSystem,
    long TotalBytes,
    long FreeBytes,
    string? Model,
    DeviceIdentity Identity);

/// <summary>Lista los dispositivos montados. Cada copiador puede tener el suyo; <see cref="DeviceProvider.Default"/> trae uno por sistema.</summary>
public interface IDeviceProvider
{
    /// <summary>Los volúmenes montados ahora, con su espacio libre actual.</summary>
    IReadOnlyList<DeviceInfo> List();
}
