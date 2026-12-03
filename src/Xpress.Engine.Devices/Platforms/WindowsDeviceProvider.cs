using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Xpress.Engine.Copy;

namespace Xpress.Engine.Devices.Platforms;

/// <summary>
/// Windows: el tipo sale del bus del disco físico (IOCTL_STORAGE_QUERY_PROPERTY → BusType), sin WMI.
/// Así todas las particiones de un disco interno son internas, tengan el tamaño que tengan.
/// </summary>
internal sealed partial class WindowsDeviceProvider : CachingProvider
{
    protected override IEnumerable<(DriveInfo, string)> Mounted() =>
        ReadyDrives()
            .Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network)
            .Select(d => (d, d.RootDirectory.FullName));

    protected override DeviceInfo? Describe(DriveInfo drive, string root, string format, long total)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var isSystem = string.Equals(root, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase);
        var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? null : drive.VolumeLabel;
        var guid = VolumeGuid(root);
        var serial = VolumeSerial(root);

        if (drive.DriveType == DriveType.Network)
            return new DeviceInfo(guid ?? root, root, label, DeviceKind.Network, DeviceBus.Network, false, false, format, total, 0, null,
                DeviceIdentity.Of(("VolumeSerial", serial)));

        var storage = Query(root);
        var bus = storage?.Bus ?? DeviceBus.Unknown;
        var removable = drive.DriveType == DriveType.Removable || storage?.Removable == true;
        var kind = isSystem ? DeviceKind.Boot
            : drive.DriveType == DriveType.Removable ? DeviceKind.Memory
            : bus switch
            {
                DeviceBus.SdCard => DeviceKind.Memory,
                DeviceBus.Usb or DeviceBus.FireWire => DeviceProvider.PortableKind(removable, total),
                DeviceBus.Virtual => DeviceKind.External,
                _ => DeviceKind.Internal,   // SATA, NVMe, SAS, RAID, SCSI, ATA, Storage Spaces
            };
        return new DeviceInfo(guid ?? serial ?? root, root, label, kind, bus, removable, isSystem, format, total, 0, storage?.Model,
            DeviceIdentity.Of(("VolumeGuid", guid), ("VolumeSerial", serial), ("DiskSerial", storage?.Serial)));
    }

    private sealed record Storage(DeviceBus Bus, bool Removable, string? Model, string? Serial);

    // STORAGE_BUS_TYPE
    private static DeviceBus BusOf(int value) => value switch
    {
        1 => DeviceBus.Scsi,
        2 or 3 => DeviceBus.Ata,
        4 => DeviceBus.FireWire,
        7 => DeviceBus.Usb,
        8 => DeviceBus.Raid,
        10 => DeviceBus.Sas,
        11 => DeviceBus.Sata,
        12 or 13 => DeviceBus.SdCard,
        14 or 15 => DeviceBus.Virtual,
        16 => DeviceBus.Spaces,
        17 => DeviceBus.Nvme,
        _ => DeviceBus.Unknown,
    };

    [SupportedOSPlatform("windows")]
    private static Storage? Query(string root)
    {
        // Abrir el volumen sin pedir acceso de lectura: basta para preguntar y no exige administrador.
        using var handle = CreateFileW(@"\\.\" + root.TrimEnd('\\'), 0, FileShareReadWrite, 0, OpenExisting, 0, 0);
        if (handle.IsInvalid) return null;

        var query = new byte[12];   // STORAGE_PROPERTY_QUERY { StorageDeviceProperty, PropertyStandardQuery }
        var buffer = new byte[1024];
        if (DeviceIoControl(handle, IoctlStorageQueryProperty, query, query.Length, buffer, buffer.Length, out var returned, 0) == 0 || returned < 36)
            return null;

        // STORAGE_DEVICE_DESCRIPTOR: RemovableMedia en 10; offsets de vendedor, producto y serie en 12, 16 y 24; BusType en 28.
        string? Text(int at)
        {
            var offset = BitConverter.ToInt32(buffer, at);
            if (offset <= 0 || offset >= returned) return null;
            var end = Array.IndexOf(buffer, (byte)0, offset);
            var text = Encoding.ASCII.GetString(buffer, offset, (end < 0 ? returned : end) - offset).Trim();
            return text.Length == 0 ? null : text;
        }
        var model = string.Join(' ', new[] { Text(12), Text(16) }.Where(s => s is not null));
        return new Storage(BusOf(BitConverter.ToInt32(buffer, 28)), buffer[10] != 0, model.Length == 0 ? null : model, Text(24));
    }

    [SupportedOSPlatform("windows")]
    private static unsafe string? VolumeGuid(string root)
    {
        var buffer = stackalloc char[64];
        return GetVolumeNameForVolumeMountPointW(root, buffer, 64) != 0 ? new string(buffer) : null;
    }

    [SupportedOSPlatform("windows")]
    private static string? VolumeSerial(string root) =>
        GetVolumeInformationW(root, 0, 0, out var serial, out _, out _, 0, 0) != 0 ? serial.ToString("X8") : null;

    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const uint FileShareReadWrite = 0x1 | 0x2;
    private const uint OpenExisting = 3;

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int returned, nint overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int GetVolumeNameForVolumeMountPointW(string mountPoint, char* name, int size);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetVolumeInformationW(string root, nint name, int nameSize, out uint serial, out uint maxComponent, out uint flags, nint fsName, int fsNameSize);
}
