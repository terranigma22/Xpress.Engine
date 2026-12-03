namespace Xpress.Copy.Server;

/// <summary>Un dispositivo montado que se puede usar como destino.</summary>
/// <param name="IsSystem">El disco del propio equipo: se lista, pero nunca se activa solo (suele ser el origen).</param>
public sealed record Device(string Name, string Root, long TotalBytes, long FreeBytes, string Format, bool IsSystem, int? TargetId);

/// <summary>
/// Detección de dispositivos. Esto es del cliente, NO del engine: cada sistema tiene su forma.
/// En esta prueba de concepto se usa lo que da .NET (DriveInfo), sin identidad todavía.
/// </summary>
public static class DeviceScanner
{
    public static IReadOnlyList<Device> List(IReadOnlyList<Target> targets)
    {
        var devices = new List<Device>();
        if (SystemDevice(targets) is { } system) devices.Add(system);
        foreach (var drive in SafeDrives())
        {
            var root = drive.RootDirectory.FullName;
            if (!IsCandidate(drive, root)) continue;
            var name = OperatingSystem.IsWindows()
                ? $"{(string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Disco" : drive.VolumeLabel)} ({root.TrimEnd('\\')})"
                : Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
            devices.Add(new Device(name, root, drive.TotalSize, drive.AvailableFreeSpace, drive.DriveFormat, false, TargetIn(targets, root)));
        }
        return devices;
    }

    /// <summary>Memorias y discos pequeños leen aislados; los discos grandes comparten lector. Decisión del cliente.</summary>
    public static bool LooksLikeMemory(Device device) => device.TotalBytes < 300_000_000_000;

    // El disco del equipo se ofrece por la carpeta del usuario (la raíz del sistema no es escribible).
    private static Device? SystemDevice(IReadOnlyList<Target> targets)
    {
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(home) || !Directory.Exists(home)) return null;
            var drive = new DriveInfo(Path.GetPathRoot(home)!);
            var name = OperatingSystem.IsMacOS() ? "Este Mac" : "Este equipo";
            return new Device(name, home, drive.TotalSize, drive.AvailableFreeSpace, drive.DriveFormat, true, TargetIn(targets, home));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static int? TargetIn(IReadOnlyList<Target> targets, string root) => TargetsIn(targets, root).FirstOrDefault()?.Id;

    /// <summary>Destinos cuya carpeta está dentro de ese dispositivo.</summary>
    public static IEnumerable<Target> TargetsIn(IReadOnlyList<Target> targets, string root)
    {
        var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        return targets.Where(t =>
            (Path.TrimEndingDirectorySeparator(t.Root) + Path.DirectorySeparatorChar).StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<DriveInfo> SafeDrives()
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            bool ready;
            try { ready = drive.IsReady && drive.TotalSize > 0; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ready = false; }
            if (ready) yield return drive;
        }
    }

    private static bool IsCandidate(DriveInfo drive, string root)
    {
        if (OperatingSystem.IsMacOS())
            return root.StartsWith("/Volumes/", StringComparison.Ordinal)
                && !root.StartsWith("/Volumes/Recovery", StringComparison.Ordinal)
                && !root.StartsWith("/Volumes/Macintosh HD", StringComparison.Ordinal);
        if (OperatingSystem.IsLinux())
            return root.StartsWith("/media/", StringComparison.Ordinal)
                || root.StartsWith("/run/media/", StringComparison.Ordinal)
                || root.StartsWith("/mnt/", StringComparison.Ordinal);
        if (OperatingSystem.IsWindows())
        {
            var system = Path.GetPathRoot(Environment.SystemDirectory);
            return !string.Equals(root, system, StringComparison.OrdinalIgnoreCase)
                && drive.DriveType is DriveType.Removable or DriveType.Fixed or DriveType.Network;
        }
        return false;
    }
}

/// <summary>
/// Activa como destino cada dispositivo externo que aparece, sin que el operador toque nada.
/// Si vuelve uno que se desconectó, el engine lo reengancha a su sesión (marca o identidad).
/// </summary>
public sealed class AutoAttach(CopyEngine engine, EventFeed feed, Settings settings)
{
    private readonly HashSet<string> _failed = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _present = new(StringComparer.OrdinalIgnoreCase);

    public void Start(CancellationToken stopping) => _ = Task.Run(async () =>
    {
        while (!stopping.IsCancellationRequested)
        {
            try { Scan(); }
            catch (Exception e) { feed.Note($"Error al revisar dispositivos: {e.Message}", "bad"); }
            try { await Task.Delay(1500, stopping); } catch (OperationCanceledException) { return; }
        }
    });

    private void Scan()
    {
        var devices = DeviceScanner.List(engine.Targets);
        _failed.IntersectWith(devices.Select(d => d.Root)); // si lo quitan y vuelven a poner, se reintenta
        var previous = _present;
        _present = new HashSet<string>(devices.Select(d => d.Root), StringComparer.OrdinalIgnoreCase);
        foreach (var device in devices.Where(d => previous.Contains(d.Root)))
            RestoreFolders(device);
        foreach (var device in devices)
        {
            if (device.IsSystem || device.TargetId is not null || _failed.Contains(device.Root)) continue;
            try
            {
                var target = Activate(engine, settings, device.Root, DeviceScanner.LooksLikeMemory(device));
                feed.Note($"{device.Name} conectado: listo como destino ({(target.Config.Read is IsolatedRead ? "aislado" : "compartido")})", "acc");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _failed.Add(device.Root);
                feed.Note($"{device.Name}: no se puede usar como destino ({e.Message})", "bad");
            }
        }
    }

    /// <summary>
    /// Alguien borró la carpeta de trabajo con el dispositivo enchufado (sigue montado desde la
    /// revisión anterior, así que es el mismo). El engine no puede saberlo, el cliente sí: se
    /// vuelve a crear la carpeta y, si el engine lo dio por desconectado, se reengancha.
    /// Si el dispositivo se desenchufó de verdad, no se toca: eso lo decide el engine con su marca.
    /// </summary>
    private void RestoreFolders(Device device)
    {
        foreach (var target in DeviceScanner.TargetsIn(engine.Targets, device.Root))
        {
            if (Directory.Exists(target.Root)) continue;
            try
            {
                if (!Directory.Exists(device.Root)) return; // se acaba de desenchufar
                Directory.CreateDirectory(target.Root);
                if (!target.IsConnected) target.Reconnect();
                feed.Note($"{device.Name}: su carpeta se había borrado; se creó otra vez", "warn");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                feed.Note($"{device.Name}: no se pudo recrear la carpeta ({e.Message})", "bad");
            }
        }
    }

    /// <summary>Crea la carpeta de trabajo dentro del dispositivo (el cliente, nunca el engine) y lo da de alta.</summary>
    public static Target Activate(CopyEngine engine, Settings settings, string root, bool isolated)
    {
        var folder = string.IsNullOrWhiteSpace(settings.Folder) ? root : Path.Combine(root, settings.Folder.Trim());
        Directory.CreateDirectory(folder);
        var config = new TargetConfig { Read = isolated ? Read.Isolated() : Read.Shared() };
        return engine.AddTarget(folder, config);
    }
}

/// <summary>Ajustes de la app (en memoria en esta prueba).</summary>
public sealed class Settings
{
    public string Folder { get; set; } = "xcopy-prueba";
}
