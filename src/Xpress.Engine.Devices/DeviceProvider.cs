using System.Diagnostics;
using Xpress.Engine.Copy;
using Xpress.Engine.Devices.Platforms;

namespace Xpress.Engine.Devices;

public static class DeviceProvider
{
    /// <summary>
    /// Los teléfonos y tabletas por MTP del sistema actual, o null donde aún no hay (solo Windows,
    /// por ahora). Ya va sumado a <see cref="System"/>; está aquí para escuchar sus avisos.
    /// </summary>
    public static MtpDeviceProvider? Phones { get; } = MtpDeviceProvider.ForSystem();

    /// <summary>El proveedor del sistema actual (Windows, macOS o Linux), con los teléfonos donde los hay.</summary>
    public static IDeviceProvider System { get; } =
        OperatingSystem.IsWindows() ? Combine(new WindowsDeviceProvider(), Phones!)
        : OperatingSystem.IsMacOS() ? new MacDeviceProvider()
        : new LinuxDeviceProvider();

    /// <summary>El proveedor del sistema actual (igual que <see cref="System"/>).</summary>
    public static IDeviceProvider Default => System;

    /// <summary>
    /// Une varios proveedores en uno: «los del sistema más los míos». Si dos dan el mismo
    /// dispositivo (mismo <see cref="DeviceInfo.Id"/> o misma raíz), vale el del primero. Un
    /// proveedor que falla no tumba a los demás: su lista se omite en esa vuelta.
    /// </summary>
    public static IDeviceProvider Combine(params IDeviceProvider[] providers) => new CombinedProvider(providers);

    private sealed class CombinedProvider(IDeviceProvider[] providers) : IDeviceProvider
    {
        public IReadOnlyList<DeviceInfo> List()
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<DeviceInfo>();
            List<Exception>? errors = null;
            foreach (var provider in providers)
            {
                IReadOnlyList<DeviceInfo> devices;
                try { devices = provider.List(); }
                catch (Exception e) { (errors ??= []).Add(e); continue; }
                foreach (var device in devices)
                    if (ids.Add(device.Id) & roots.Add(Path.TrimEndingDirectorySeparator(device.Root))) result.Add(device);
            }
            // Si fallaron todos, que se sepa (quien revisa lo anota); si solo alguno, los demás siguen.
            if (errors is not null && errors.Count == providers.Length) throw new AggregateException(errors);
            return result;
        }
    }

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

    /// <summary>
    /// Identidad de un montaje de red en macOS o Linux: el origen del montaje
    /// (<c>//servidor/recurso</c>, sin usuario), con la misma clave que <see cref="NetworkShareProvider"/>.
    /// Así se reconoce el recurso aunque vuelva montado en otra ruta.
    /// </summary>
    internal static DeviceIdentity NetworkIdentity(string root)
    {
        try
        {
            var source = OperatingSystem.IsLinux() ? LinuxMountSource(root) : OperatingSystem.IsMacOS() ? MacMountSource(root) : null;
            return source is null ? DeviceIdentity.Empty : DeviceIdentity.Of(("share", NormalizeMountSource(source)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or global::System.ComponentModel.Win32Exception)
        {
            return DeviceIdentity.Empty;   // sin identidad: solo se reconoce por la marca de sesión
        }
    }

    /// <summary>«//usuario@NAS.local/Series» → «//nas.local/series».</summary>
    internal static string NormalizeMountSource(string source)
    {
        var s = source.Trim();
        var at = s.IndexOf('@');
        var slash = s.IndexOf('/', 2);
        if (s.StartsWith("//", StringComparison.Ordinal) && at > 1 && (slash < 0 || at < slash)) s = "//" + s[(at + 1)..];
        return NetworkShareProvider.ShareKey(s);
    }

    private static string? LinuxMountSource(string root)
    {
        var mount = Path.TrimEndingDirectorySeparator(root);
        foreach (var line in File.ReadLines("/proc/self/mounts"))
        {
            var parts = line.Split(' ');
            if (parts.Length > 2 && Unescape(parts[1]) == mount) return Unescape(parts[0]);
        }
        return null;
        static string Unescape(string s) => s.Replace("\\040", " ", StringComparison.Ordinal).Replace("\\011", "\t", StringComparison.Ordinal);
    }

    private static string? MacMountSource(string root)
    {
        // «//usuario@nas/Series on /Volumes/Series (smbfs, nodev, nosuid, mounted by usuario)»
        using var mount = Process.Start(new ProcessStartInfo("/sbin/mount") { RedirectStandardOutput = true, UseShellExecute = false })!;
        var output = mount.StandardOutput.ReadToEnd();
        mount.WaitForExit(2000);
        var target = $" on {Path.TrimEndingDirectorySeparator(root)} (";
        foreach (var line in output.Split('\n'))
            if (line.IndexOf(target, StringComparison.Ordinal) is var i and > 0) return line[..i];
        return null;
    }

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
