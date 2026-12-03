using Xpress.Engine.Devices.Platforms;

namespace Xpress.Engine.Devices;

public static class DeviceProvider
{
    /// <summary>El proveedor del sistema actual (Windows, macOS o Linux).</summary>
    public static IDeviceProvider Default { get; } =
        OperatingSystem.IsWindows() ? new WindowsDeviceProvider()
        : OperatingSystem.IsMacOS() ? new MacDeviceProvider()
        : new LinuxDeviceProvider();

    /// <summary>Regla común para discos USB o Thunderbolt: medio extraíble o menos de 64 GB es memoria (como el Copier).</summary>
    internal static DeviceKind PortableKind(bool removable, long totalBytes) =>
        removable || totalBytes < 64L * 1024 * 1024 * 1024 ? DeviceKind.Memory : DeviceKind.External;

    /// <summary>
    /// El nombre común del sistema de ficheros en todos los sistemas: «FAT32», «exFAT», «NTFS», «APFS»…
    /// (en el Mac, por ejemplo, .NET da «msdos» tanto para FAT16 como para FAT32).
    /// </summary>
    public static string FileSystemName(string raw) => raw.ToLowerInvariant() switch
    {
        "msdos" or "vfat" or "fat32" => "FAT32",
        "fat" or "fat16" => "FAT16",
        "exfat" => "exFAT",
        "ntfs" or "ntfs3" or "fuseblk" => "NTFS",
        "apfs" => "APFS",
        "hfs" => "HFS+",
        "refs" => "ReFS",
        "smbfs" or "cifs" or "smb3" => "SMB",
        _ => raw,
    };

    internal static readonly string[] NetworkFormats = ["smbfs", "afpfs", "nfs", "nfs4", "webdav", "cifs", "smb3", "fuse.sshfs", "9p"];
}

/// <summary>
/// Avisa cuando se conecta o desconecta un dispositivo, revisando el proveedor cada cierto tiempo.
/// </summary>
public sealed class DeviceWatcher(IDeviceProvider provider) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private Dictionary<string, DeviceInfo> _present = new(StringComparer.OrdinalIgnoreCase);

    public event Action<DeviceInfo>? Connected;
    public event Action<DeviceInfo>? Disconnected;

    public IReadOnlyCollection<DeviceInfo> Present => _present.Values;

    public void Start(TimeSpan interval) => _ = Task.Run(async () =>
    {
        while (!_stop.IsCancellationRequested)
        {
            try { Check(); } catch (Exception) { /* una revisión fallida no para al vigilante */ }
            try { await Task.Delay(interval, _stop.Token); } catch (OperationCanceledException) { return; }
        }
    });

    /// <summary>Revisa una vez y lanza los avisos.</summary>
    public void Check()
    {
        var now = provider.List().ToDictionary(d => d.Root, StringComparer.OrdinalIgnoreCase);
        var before = _present;
        _present = now;
        foreach (var gone in before.Values.Where(d => !now.ContainsKey(d.Root))) Disconnected?.Invoke(gone);
        foreach (var added in now.Values.Where(d => !before.ContainsKey(d.Root))) Connected?.Invoke(added);
    }

    public void Dispose() { _stop.Cancel(); _stop.Dispose(); }
}

/// <summary>
/// Base de los proveedores: lo que no cambia mientras el volumen está montado (tipo, bus, etiqueta,
/// identidad) se calcula una vez por montaje; el espacio libre, en cada lista.
/// </summary>
internal abstract class CachingProvider : IDeviceProvider
{
    private readonly Lock _sync = new();
    private readonly Dictionary<string, DeviceInfo> _cache = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<DeviceInfo> List()
    {
        var result = new List<DeviceInfo>();
        foreach (var (drive, root) in Mounted())
        {
            long total, free;
            string format;
            try { total = drive.TotalSize; free = drive.AvailableFreeSpace; format = drive.DriveFormat; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            if (total <= 0) continue;

            var key = $"{root}|{total}";
            DeviceInfo? info;
            lock (_sync) _cache.TryGetValue(key, out info);
            if (info is null)
            {
                try { info = Describe(drive, root, format, total); }
                catch (Exception) { info = null; }
                info ??= new DeviceInfo(root, root, null, DeviceKind.External, DeviceBus.Unknown, false, false, format, total, free, null, Copy.DeviceIdentity.Empty);
                lock (_sync) _cache[key] = info;
            }
            result.Add(info with { FreeBytes = free, FileSystem = DeviceProvider.FileSystemName(info.FileSystem) });
        }
        lock (_sync)
        {
            var live = result.Select(d => $"{d.Root}|{d.TotalBytes}").ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var stale in _cache.Keys.Where(k => !live.Contains(k)).ToList()) _cache.Remove(stale);
        }
        return result;
    }

    /// <summary>Volúmenes que el sistema considera candidatos, con su raíz.</summary>
    protected abstract IEnumerable<(DriveInfo Drive, string Root)> Mounted();

    /// <summary>Tipo, bus, etiqueta e identidad de un volumen (se llama una vez por montaje).</summary>
    protected abstract DeviceInfo? Describe(DriveInfo drive, string root, string format, long total);

    protected static IEnumerable<DriveInfo> ReadyDrives()
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            bool ready;
            try { ready = drive.IsReady; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ready = false; }
            if (ready) yield return drive;
        }
    }
}
