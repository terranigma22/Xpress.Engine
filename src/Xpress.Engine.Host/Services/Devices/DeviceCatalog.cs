using Xpress.Engine.Host.Hosting;

namespace Xpress.Engine.Host.Services;

/// <summary>
/// Los dispositivos vistos desde el servidor: la lista (con una caché corta), a qué dispositivo
/// pertenece una ruta y los nombres que enseña la interfaz.
/// </summary>
public sealed class DeviceCatalog(CopyEngine engine, Settings settings, DeviceScanner scanner, XpressEngineHostOptions? options = null)
{
    // El último nombre de un disco de otro equipo, aunque ese equipo ya no responda.
    private string? remoteLabel(string root) => options?.Remote?.LabelOf(root);

    // Los datos de los dispositivos (formato, libre) se refrescan como mucho cada 1,5 s.
    private static readonly TimeSpan CacheTime = TimeSpan.FromSeconds(1.5);

    private readonly Lock _sync = new();
    private IReadOnlyList<Device> _cached = [];
    private DateTime _cachedAt = DateTime.MinValue;
    // Último nombre de cada destino, para cuando se desconecta y ya no hay dispositivo del que sacarlo.
    private readonly Dictionary<int, string> _lastNames = [];

    /// <summary>Lista recién leída del sistema (sin caché).</summary>
    public IReadOnlyList<Device> Scan() => scanner.List(engine.Targets, settings);

    /// <summary>Lista con caché de 1,5 s, para lo que se pide muchas veces (la foto).</summary>
    public IReadOnlyList<Device> Cached()
    {
        lock (_sync)
        {
            if (DateTime.UtcNow - _cachedAt > CacheTime)
            {
                _cached = Scan();
                _cachedAt = DateTime.UtcNow;
            }
            return _cached;
        }
    }

    /// <summary>Que la próxima lectura vuelva a mirar el sistema (cambió un ajuste de dispositivo).</summary>
    public void Invalidate()
    {
        lock (_sync) _cachedAt = DateTime.MinValue;
    }

    /// <summary>El dispositivo que contiene esa ruta (el de raíz más larga).</summary>
    public Device? DeviceOf(string root) => Cached()
        .Where(d => (Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar)
            .StartsWith(Path.TrimEndingDirectorySeparator(d.Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(d => d.Root.Length)
        .FirstOrDefault();

    /// <summary>¿Sale en Destinos y recibe lo que se tira «a todos»? Sin dispositivo conocido, sí.</summary>
    public bool IsVisible(Target t) => DeviceOf(t.Root)?.Visible ?? true;

    /// <summary>El nombre del dispositivo («DATOS (D:)»); si el destino es una carpeta dentro, el de la carpeta.</summary>
    public string NameOf(string root) => DeviceOf(root) is { IsSystem: false } d
        && string.Equals(Path.TrimEndingDirectorySeparator(d.Root), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase)
        ? d.Name : DisplayName(root);

    /// <summary>
    /// El nombre de un lector, el mismo que enseñan Destinos y Dispositivos: el de su dispositivo, también
    /// el del sistema («Este Mac», «Este equipo»). Sin dispositivo conocido, «Disco del sistema» para una
    /// raíz de volumen (/, C:\) y el de la carpeta para lo demás (carpetas de red).
    /// </summary>
    public string ReaderName(string root)
    {
        if (DeviceOf(root) is { } device) return device.Name;
        // El dispositivo del sistema es la carpeta del usuario: su volumen (/, C:\) está por encima de ella.
        if (Cached().FirstOrDefault(d => d.IsSystem) is { } system && HoldsSystem(root, system.Root)) return system.Name;
        return IsVolumeRoot(root) ? "Disco del sistema" : DisplayName(root);
    }

    // ¿Ese volumen contiene la carpeta del usuario? En macOS, /Users está en el volumen de datos.
    private static bool HoldsSystem(string volume, string home)
    {
        var v = Path.TrimEndingDirectorySeparator(volume);
        if (v.Length == 0 || volume == "/" || (OperatingSystem.IsMacOS() && v == "/System/Volumes/Data")) return true;
        return (Path.TrimEndingDirectorySeparator(home) + Path.DirectorySeparatorChar)
            .StartsWith(v + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsVolumeRoot(string root) =>
        root is "/" or "" || string.Equals(Path.GetPathRoot(root), root, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// El nombre de un destino. Desconectado ya no hay dispositivo del que sacarlo: se usa el último
    /// que tuvo, no la letra que dejó (E:\).
    /// </summary>
    public string TargetName(TargetSnapshot t)
    {
        // Con su dispositivo en la lista, su nombre; sin él (aunque el engine aún no lo haya dado por
        // desconectado), el último que tuvo, o el que recuerda la red para un disco de otro equipo.
        if (DeviceOf(t.Root) is not null || (t.IsConnected && remoteLabel(t.Root) is null))
        {
            var name = NameOf(t.Root);
            lock (_sync) _lastNames[t.Id] = name;
            return name;
        }
        lock (_sync)
            if (_lastNames.TryGetValue(t.Id, out var last)) return last;
        return remoteLabel(t.Root) ?? NameOf(t.Root);
    }

    /// <summary>¿Esa ruta está en ese volumen? (el volumen "/" solo cuenta si no hay otro montaje más largo).</summary>
    public bool SameVolume(string root, string volume)
    {
        var v = Path.TrimEndingDirectorySeparator(volume);
        if (v.Length == 0 || volume == "/")
            return !Cached().Any(d => !d.IsSystem && (root + "/").StartsWith(Path.TrimEndingDirectorySeparator(d.Root) + "/", StringComparison.OrdinalIgnoreCase));
        return (Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar)
            .StartsWith(v + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Nombre de una carpeta sin dispositivo conocido: «padre · carpeta», o solo la carpeta en /Volumes.</summary>
    public static string DisplayName(string root)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(root);
        var name = Path.GetFileName(trimmed);
        var parent = Path.GetFileName(Path.GetDirectoryName(trimmed) ?? "");
        if (name.Length == 0) return root;
        return parent is "" or "Volumes" ? name : $"{parent} · {name}";
    }
}
