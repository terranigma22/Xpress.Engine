using Xpress.Engine.Copy;

namespace Xpress.Engine.Devices;

/// <summary>
/// Carpetas de red que registra el usuario (<c>\\servidor\recurso</c>, un recurso ya montado o
/// cualquier carpeta) como dispositivos de tipo <see cref="DeviceKind.Network"/>.
/// <para>
/// Cada carpeta se sondea en segundo plano, todas a la vez y con tiempo límite: un servidor que no
/// responde nunca frena la lista ni a las demás. Una carpeta que responde se revisa cada
/// <see cref="Interval"/>; una que no, cada <see cref="RetryInterval"/>. Mientras no responde no
/// sale en la lista: para quien la use como destino, está desconectada.
/// </para>
/// Se suma a los del sistema con <see cref="DeviceProvider.Combine"/>.
/// </summary>
public sealed class NetworkShareProvider : IDeviceProvider
{
    private readonly Func<IReadOnlyList<string>> _shares;
    private readonly Lock _sync = new();
    private readonly Dictionary<string, Probe> _probes = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="shares">Las carpetas registradas; se leen en cada lista, así que pueden cambiar.</param>
    public NetworkShareProvider(Func<IReadOnlyList<string>> shares) => _shares = shares;

    /// <summary>Con una lista fija de carpetas.</summary>
    public NetworkShareProvider(params string[] shares) : this(() => shares) { }

    /// <summary>Cada cuánto se revisa una carpeta que responde. Por defecto, 5 s.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Cada cuánto se vuelve a probar una carpeta que no responde. Por defecto, 10 s.</summary>
    public TimeSpan RetryInterval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Lo que puede tardar una revisión. Si se pasa, la carpeta cuenta como que no responde hasta
    /// que la revisión acabe. Por defecto, 5 s.
    /// </summary>
    public TimeSpan ProbeTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Cómo está cada carpeta registrada, para enseñarlo en la interfaz.</summary>
    public IReadOnlyList<NetworkShareStatus> Status()
    {
        var shares = Normalized();
        lock (_sync)
            return shares.Select(path => _probes.TryGetValue(path, out var p)
                ? new NetworkShareStatus(path, p.Info is not null, p.CheckedUtc, p.Error)
                : new NetworkShareStatus(path, false, null, null)).ToList();
    }

    public IReadOnlyList<DeviceInfo> List()
    {
        var shares = Normalized();
        var now = DateTime.UtcNow;
        lock (_sync)
        {
            foreach (var gone in _probes.Keys.Where(k => !shares.Contains(k)).ToList())
                _probes.Remove(gone);
            foreach (var path in shares)
            {
                if (!_probes.TryGetValue(path, out var probe)) _probes[path] = probe = new Probe();
                if (probe.Running)
                {
                    // Un servidor colgado puede tardar minutos en devolver el error: no responde.
                    if (now - probe.StartedUtc > ProbeTimeout) { probe.Info = null; probe.Error = "No responde"; }
                    continue;
                }
                if (now < probe.NextUtc) continue;
                probe.Running = true;
                probe.StartedUtc = now;
                // Sin esperarla: la lista nunca se frena por un servidor. Lo que responda sale en la
                // siguiente. Check nunca lanza: todo fallo queda anotado en la carpeta.
                _ = Task.Run(() => Check(path, probe));
            }
            return shares.Select(path => _probes.TryGetValue(path, out var p) ? p.Info : null).OfType<DeviceInfo>().ToList();
        }
    }

    private void Check(string path, Probe probe)
    {
        DeviceInfo? info = null;
        string? error = null;
        try { info = Describe(path); }
        catch (Exception e)   // cualquier fallo al mirar la carpeta es «no responde», con su motivo
        {
            error = e.Message;
        }
        lock (_sync)
        {
            probe.Info = info;
            probe.Error = info is null ? error ?? "No responde" : null;
            probe.CheckedUtc = DateTime.UtcNow;
            probe.NextUtc = probe.CheckedUtc.Value + (info is null ? RetryInterval : Interval);
            probe.Running = false;
        }
    }

    /// <summary>La carpeta como dispositivo, o null si no está (el engine nunca crea la raíz de un destino).</summary>
    private static DeviceInfo? Describe(string path)
    {
        if (!Directory.Exists(path)) return null;
        long total = 0, free = 0;
        var format = "";
        // En Windows, una ruta \\servidor\recurso no es una unidad: su espacio queda sin saber.
        if (!path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var drive = new DriveInfo(path);
            total = drive.TotalSize;
            free = drive.AvailableFreeSpace;
            format = DeviceProvider.FileSystemName(drive.DriveFormat);
        }
        var key = ShareKey(path);
        return new DeviceInfo($"share:{key}", path, Path.GetFileName(Path.TrimEndingDirectorySeparator(path)),
            DeviceKind.Network, DeviceBus.Network, false, false, format, total, free, null, DeviceIdentity.Of(("share", key)));
    }

    /// <summary>Clave estable de una carpeta de red: la ruta sin separador final, en minúsculas.</summary>
    public static string ShareKey(string path) => Path.TrimEndingDirectorySeparator(path.Trim()).ToLowerInvariant();

    private HashSet<string> Normalized()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in _shares())
            if (!string.IsNullOrWhiteSpace(raw)) result.Add(Path.TrimEndingDirectorySeparator(raw.Trim()));
        return result;
    }

    private sealed class Probe
    {
        public bool Running;
        public DateTime StartedUtc;
        public DeviceInfo? Info;
        public string? Error;
        public DateTime? CheckedUtc;
        public DateTime NextUtc;
    }
}

/// <summary>Cómo está una carpeta de red registrada.</summary>
/// <param name="Path">La carpeta.</param>
/// <param name="Online">Respondió en la última revisión.</param>
/// <param name="CheckedUtc">Cuándo se revisó por última vez; null si aún no.</param>
/// <param name="Error">Por qué no responde, si se sabe.</param>
public sealed record NetworkShareStatus(string Path, bool Online, DateTime? CheckedUtc, string? Error);
