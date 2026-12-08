using System.Diagnostics;
using System.Xml.Linq;
using Xpress.Engine.Copy;

namespace Xpress.Engine.Devices.Platforms;

/// <summary>macOS: el tipo sale de <c>diskutil info -plist</c> (Internal, RemovableMedia, BusProtocol).</summary>
internal sealed class MacDeviceProvider : CachingProvider
{
    protected override IEnumerable<(DriveInfo, string)> Mounted() =>
        ReadyDrives()
            .Select(d => (d, d.RootDirectory.FullName))
            .Where(x => x.Item2 == "/" || (x.Item2.StartsWith("/Volumes/", StringComparison.Ordinal)
                && !x.Item2.StartsWith("/Volumes/Recovery", StringComparison.Ordinal)
                && !IsSystemAlias(x.Item2)));

    // «/Volumes/Macintosh HD» es el mismo volumen del sistema que «/».
    private static bool IsSystemAlias(string root)
    {
        try { return new DirectoryInfo(root).LinkTarget is "/"; }
        catch (IOException) { return false; }
    }

    protected override DeviceInfo? Describe(DriveInfo drive, string root, string format, long total)
    {
        var isSystem = root == "/";
        if (DeviceProvider.NetworkFormats.Contains(format))
            return new DeviceInfo(root, root, Path.GetFileName(root), DeviceKind.Network, DeviceBus.Network, false, false, format, total, 0, null, DeviceProvider.NetworkIdentity(root));

        var info = DiskUtil(root);
        string? Str(string key) => info.TryGetValue(key, out var v) && v is string s && s.Length > 0 ? s : null;
        bool Flag(string key) => info.TryGetValue(key, out var v) && v is true;

        var bus = Str("BusProtocol") switch
        {
            "USB" => DeviceBus.Usb,
            "SATA" => DeviceBus.Sata,
            "PCI-Express" or "PCI" => DeviceBus.Nvme,
            "Apple Fabric" => DeviceBus.AppleFabric,
            "Thunderbolt" => DeviceBus.Thunderbolt,
            "SAS" => DeviceBus.Sas,
            "Secure Digital" => DeviceBus.SdCard,
            "FireWire" => DeviceBus.FireWire,
            "Disk Image" or "Virtual Interface" => DeviceBus.Virtual,
            _ => DeviceBus.Unknown,
        };
        var removable = Flag("RemovableMedia") || Flag("Removable");
        var kind = isSystem ? DeviceKind.Boot
            : bus == DeviceBus.SdCard ? DeviceKind.Memory
            : Flag("Internal") && !removable && bus != DeviceBus.Usb ? DeviceKind.Internal
            : bus == DeviceBus.Virtual ? DeviceKind.External
            : DeviceProvider.PortableKind(removable, total);
        var uuid = Str("VolumeUUID");
        if (Str("FilesystemName") is { } fsName && fsName.StartsWith("MS-DOS ", StringComparison.Ordinal))
            format = fsName["MS-DOS ".Length..];   // «MS-DOS FAT32» → «FAT32» (msdos no distingue FAT16 de FAT32)
        var label = Str("VolumeName") ?? (isSystem ? null : Path.GetFileName(root));
        return new DeviceInfo(uuid ?? root, root, label, kind, bus, removable, isSystem, format, total, 0, Str("MediaName"),
            DeviceIdentity.Of(("VolumeUUID", uuid), ("DiskUUID", Str("DiskUUID"))));
    }

    /// <summary>Las claves simples del plist de diskutil (texto, números y verdadero/falso).</summary>
    private static Dictionary<string, object> DiskUtil(string root)
    {
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        var start = new ProcessStartInfo("/usr/sbin/diskutil") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add("info");
        start.ArgumentList.Add("-plist");
        start.ArgumentList.Add(root);
        using var process = Process.Start(start);
        if (process is null) return values;
        var output = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(5000) || process.ExitCode != 0 || output.Length == 0) return values;

        var dict = XDocument.Parse(output).Root?.Element("dict");
        if (dict is null) return values;
        foreach (var key in dict.Elements("key"))
        {
            if (key.NextNode is not XElement value) continue;
            values[key.Value] = value.Name.LocalName switch
            {
                "true" => true,
                "false" => false,
                _ => value.Value,
            };
        }
        return values;
    }
}
