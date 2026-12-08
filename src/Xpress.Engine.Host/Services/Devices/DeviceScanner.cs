using Xpress.Engine.Devices;

namespace Xpress.Engine.Host.Services;

/// <summary>
/// Dispositivos para la app, a partir del proveedor de <c>Xpress.Engine.Devices</c> (tipo por bus,
/// nunca por tamaño). Aquí solo se decide lo que es de esta app: nombres, tipo cambiado a mano y el
/// disco del equipo, que se ofrece por la carpeta del usuario.
/// </summary>
public sealed class DeviceScanner(IDeviceProvider provider)
{
    public IReadOnlyList<Device> List(IReadOnlyList<Target> targets, Settings settings)
    {
        var all = provider.List();
        var devices = new List<Device>();
        if (SystemDevice(targets, settings, all.FirstOrDefault(d => d.IsSystem)) is { } system) devices.Add(system);
        foreach (var info in all.Where(d => !d.IsSystem))
            devices.Add(ToDevice(info, info.Root, NameOf(info), false, targets, settings));
        return devices;
    }

    private static Device ToDevice(DeviceInfo info, string root, string name, bool isSystem, IReadOnlyList<Target> targets, Settings settings)
    {
        var detected = KindText(info.Kind);
        var kind = settings.KindFor(info.Id) ?? detected;
        var target = DevicePaths.TargetsIn(targets, root).FirstOrDefault();
        return new Device(info.Id, name, root, info.TotalBytes, info.FreeBytes, info.FileSystem, isSystem, target?.Id,
            kind, detected, BusText(info.Bus), info.Model, settings.VisibleFor(info.Id, isSystem),
            settings.CanDeleteFor(info.Id, isSystem),
            IndexDepthText(target?.IndexDepth ?? settings.IndexDepthFor(info.Id, kind)),
            IndexDepthText(settings.CategoryDepthFor(kind)),
            target?.IndexState is { } state
                ? new DeviceIndexState(IndexDepthText(state.Depth), state.Folders, state.Pending, state.Complete, state.DiskReads)
                : null,
            info.Identity, settings.AliasFor(info.Id));
    }

    /// <summary>Modo de indexado como texto para la interfaz y los ajustes.</summary>
    public static string IndexDepthText(IndexDepth depth) => depth switch
    {
        IndexDepth.Off => "off",
        IndexDepth.Two => "two",
        IndexDepth.Full => "full",
        _ => "root",
    };

    /// <summary>
    /// «DATOS (D:)» en una unidad de Windows, «Disco local (D:)» sin etiqueta. Una carpeta (una de red
    /// registrada a mano, la de un proveedor propio) o un volumen de Mac o Linux: su etiqueta o su
    /// nombre, sin la ruta.
    /// </summary>
    private static string NameOf(DeviceInfo info)
    {
        if (OperatingSystem.IsWindows() && IsDriveRoot(info.Root))
            return $"{info.Label ?? (info.Kind == DeviceKind.Network ? "Unidad de red" : "Disco local")} ({info.Root.TrimEnd('\\')})";
        return info.Label ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(info.Root));
    }

    /// <summary>¿Es la raíz de una letra de unidad («D:\» o «D:»)?</summary>
    private static bool IsDriveRoot(string root) =>
        root.Length is 2 or 3 && char.IsAsciiLetter(root[0]) && root[1] == ':' && (root.Length == 2 || root[2] is '\\' or '/');

    public static string KindText(DeviceKind kind) => kind switch
    {
        DeviceKind.Boot => "boot",
        DeviceKind.Internal => "hdd",
        DeviceKind.External => "external",
        DeviceKind.Memory => "memory",
        DeviceKind.Phone => "cell",
        _ => "network",
    };

    public static readonly string[] Kinds = ["boot", "hdd", "external", "memory", "cell", "network"];

    private static string BusText(DeviceBus bus) => bus switch
    {
        DeviceBus.Usb => "USB",
        DeviceBus.Sata => "SATA",
        DeviceBus.Nvme => "NVMe",
        DeviceBus.Sas => "SAS",
        DeviceBus.Raid => "RAID",
        DeviceBus.Scsi => "SCSI",
        DeviceBus.Ata => "ATA",
        DeviceBus.SdCard => "SD",
        DeviceBus.Thunderbolt => "Thunderbolt",
        DeviceBus.FireWire => "FireWire",
        DeviceBus.AppleFabric => "Apple",
        DeviceBus.Spaces => "Espacios",
        DeviceBus.Virtual => "Virtual",
        DeviceBus.Network => "Red",
        _ => "",
    };

    /// <summary>Memorias y celulares leen aislados; los discos comparten lector. Por tipo, nunca por tamaño.</summary>
    public static bool ReadsIsolated(Device device) => device.Kind is "memory" or "cell";

    // El disco del equipo se ofrece por la carpeta del usuario (la raíz del sistema no es escribible).
    private static Device? SystemDevice(IReadOnlyList<Target> targets, Settings settings, DeviceInfo? system)
    {
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(home) || !Directory.Exists(home)) return null;
            var name = OperatingSystem.IsMacOS() ? "Este Mac" : "Este equipo";
            if (system is not null) return ToDevice(system, home, name, true, targets, settings);
            var drive = new DriveInfo(Path.GetPathRoot(home)!);
            var target = DevicePaths.TargetsIn(targets, home).FirstOrDefault();
            return new Device(home, name, home, drive.TotalSize, drive.AvailableFreeSpace, drive.DriveFormat, true, target?.Id,
                "boot", "boot", "", null, settings.VisibleFor(home, true), settings.CanDeleteFor(home, true),
                IndexDepthText(target?.IndexDepth ?? settings.IndexDepthFor(home, "boot")),
                IndexDepthText(settings.CategoryDepthFor("boot")),
                target?.IndexState is { } state
                    ? new DeviceIndexState(IndexDepthText(state.Depth), state.Folders, state.Pending, state.Complete, state.DiskReads)
                    : null,
                DeviceIdentity.Empty, settings.AliasFor(home));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

}
