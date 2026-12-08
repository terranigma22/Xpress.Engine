using Xpress.Engine.Copy;

namespace Xpress.Engine.Devices.Platforms;

/// <summary>Linux: el tipo sale de <c>/sys/block</c> (removable y la ruta del bus) y la etiqueta de <c>/dev/disk/by-label</c>.</summary>
internal sealed class LinuxDeviceProvider : CachingProvider
{
    protected override IEnumerable<(DriveInfo, string)> Mounted() =>
        ReadyDrives()
            .Select(d => (d, d.RootDirectory.FullName))
            .Where(x => x.Item2 == "/"
                || x.Item2.StartsWith("/media/", StringComparison.Ordinal)
                || x.Item2.StartsWith("/run/media/", StringComparison.Ordinal)
                || x.Item2.StartsWith("/mnt/", StringComparison.Ordinal));

    protected override DeviceInfo? Describe(DriveInfo drive, string root, string format, long total)
    {
        var isSystem = root == "/";
        if (DeviceProvider.NetworkFormats.Contains(format) || drive.DriveType == DriveType.Network)
            return new DeviceInfo(root, root, Path.GetFileName(root), DeviceKind.Network, DeviceBus.Network, false, false, format, total, 0, null, DeviceProvider.NetworkIdentity(root));

        var device = DeviceOf(root);   // /dev/sdb1
        var name = device is null ? null : Path.GetFileName(Resolve(device));
        var disk = name is null ? null : WholeDisk(name);   // sdb
        var sysPath = disk is null ? "" : Resolve($"/sys/block/{disk}");
        var removable = disk is not null && Read($"/sys/block/{disk}/removable") == "1";

        var bus = disk is null ? DeviceBus.Unknown
            : sysPath.Contains("/usb", StringComparison.Ordinal) ? DeviceBus.Usb
            : disk.StartsWith("nvme", StringComparison.Ordinal) ? DeviceBus.Nvme
            : disk.StartsWith("mmcblk", StringComparison.Ordinal) ? DeviceBus.SdCard
            : disk.StartsWith("md", StringComparison.Ordinal) ? DeviceBus.Raid
            : sysPath.Contains("/sas", StringComparison.Ordinal) || sysPath.Contains("end_device", StringComparison.Ordinal) ? DeviceBus.Sas
            : sysPath.Contains("/ata", StringComparison.Ordinal) ? DeviceBus.Sata
            : sysPath.Contains("/virtio", StringComparison.Ordinal) ? DeviceBus.Virtual
            : DeviceBus.Unknown;
        var kind = isSystem ? DeviceKind.Boot
            : bus == DeviceBus.SdCard ? DeviceKind.Memory
            : bus is DeviceBus.Usb or DeviceBus.Thunderbolt || removable ? DeviceProvider.PortableKind(removable, total)
            : DeviceKind.Internal;

        var uuid = name is null ? null : LinkTo("/dev/disk/by-uuid", name);
        var label = (name is null ? null : LinkTo("/dev/disk/by-label", name)?.Replace("\\x20", " ")) ?? (isSystem ? null : Path.GetFileName(root));
        var model = disk is null ? null : Read($"/sys/block/{disk}/device/model");
        return new DeviceInfo(uuid ?? root, root, label, kind, bus, removable, isSystem, format, total, 0, model,
            DeviceIdentity.Of(("VolumeUUID", uuid)));
    }

    private static string? DeviceOf(string root)
    {
        try
        {
            foreach (var line in File.ReadLines("/proc/self/mounts"))
            {
                var parts = line.Split(' ');
                var mount = parts.Length > 2 ? parts[1].Replace("\\040", " ") : "";
                if (mount == root || (mount.Length > 1 && mount == root.TrimEnd('/')))
                    return parts[0].StartsWith("/dev/", StringComparison.Ordinal) ? parts[0] : null;
            }
        }
        catch (IOException) { }
        return null;
    }

    // sdb1 → sdb; nvme0n1p1 → nvme0n1. La partición tiene el disco como carpeta padre en /sys/class/block.
    private static string? WholeDisk(string name)
    {
        var path = Resolve($"/sys/class/block/{name}");
        if (!Directory.Exists(path)) return null;
        return File.Exists(Path.Combine(path, "partition")) ? Path.GetFileName(Path.GetDirectoryName(path)) : name;
    }

    private static string? LinkTo(string folder, string name)
    {
        try
        {
            foreach (var link in Directory.EnumerateFileSystemEntries(folder))
                if (Path.GetFileName(Resolve(link)) == name) return Path.GetFileName(link);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static string Resolve(string path)
    {
        try { return new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path; }
        catch (IOException) { return path; }
    }

    private static string? Read(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
