using Xpress.Engine.Copy;
using Xpress.Engine.Devices;
namespace Xpress.Engine.Server;

/// <summary>Un dispositivo montado que se puede usar como destino.</summary>
/// <param name="Id">Identificador estable del volumen (para recordar el tipo elegido a mano).</param>
/// <param name="IsSystem">El disco del propio equipo: se lista, pero nunca se activa solo (suele ser el origen).</param>
/// <param name="Kind">Tipo efectivo, como en el Copier: boot, hdd, external, memory, cell, network.</param>
/// <param name="DetectedKind">El tipo que detectó el sistema; distinto de <paramref name="Kind"/> si se cambió a mano.</param>
/// <param name="Bus">Conexión del disco: USB, SATA, NVMe, SAS, RAID...</param>
/// <param name="Visible">Sale en Destinos y recibe copias. Oculto: ni se activa solo ni se le tira nada.</param>
/// <param name="CanDelete">Desde el explorador se puede borrar en él.</param>
/// <param name="IndexDepth">Cuánto indexa: off, root, two o full (lo elegido para este dispositivo o su categoría).</param>
/// <param name="IndexCategory">Profundidad de su categoría: lo que se aplica al encender la casilla sin override.</param>
/// <param name="Index">Cómo va el indexado (null si no indexa o aún no se ha creado).</param>
public sealed record Device(
    string Id, string Name, string Root, long TotalBytes, long FreeBytes, string Format, bool IsSystem, int? TargetId,
    string Kind, string DetectedKind, string Bus, string? Model, bool Visible, bool CanDelete,
    string IndexDepth, string IndexCategory, DeviceIndexState? Index,
    [property: System.Text.Json.Serialization.JsonIgnore] DeviceIdentity Identity);

/// <summary>Progreso del indexado de un dispositivo.</summary>
public sealed record DeviceIndexState(string Depth, int Folders, int Pending, bool Complete, long Reads);

/// <summary>
/// Dispositivos para la app, a partir del proveedor de <c>Xpress.Engine.Devices</c> (tipo por bus,
/// nunca por tamaño). Aquí solo se decide lo que es de esta app: nombres, tipo cambiado a mano y el
/// disco del equipo, que se ofrece por la carpeta del usuario.
/// </summary>
public static class DeviceScanner
{
    public static IDeviceProvider Provider { get; set; } = DeviceProvider.Default;

    public static IReadOnlyList<Device> List(IReadOnlyList<Target> targets, Settings settings)
    {
        var all = Provider.List();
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
        var target = TargetsIn(targets, root).FirstOrDefault();
        return new Device(info.Id, name, root, info.TotalBytes, info.FreeBytes, info.FileSystem, isSystem, target?.Id,
            kind, detected, BusText(info.Bus), info.Model, settings.VisibleFor(info.Id, isSystem),
            settings.CanDeleteFor(info.Id, isSystem),
            IndexDepthText(target?.IndexDepth ?? settings.IndexDepthFor(info.Id, kind)),
            IndexDepthText(settings.IndexDepthFor(info.Id, kind)),
            target?.IndexState is { } state
                ? new DeviceIndexState(IndexDepthText(state.Depth), state.Folders, state.Pending, state.Complete, state.DiskReads)
                : null,
            info.Identity);
    }

    /// <summary>Modo de indexado como texto para la interfaz y los ajustes.</summary>
    public static string IndexDepthText(IndexDepth depth) => depth switch
    {
        IndexDepth.Off => "off",
        IndexDepth.Two => "two",
        IndexDepth.Full => "full",
        _ => "root",
    };

    /// <summary>«DATOS (D:)» en Windows, «Disco local (D:)» sin etiqueta; en Mac y Linux, el nombre del volumen.</summary>
    private static string NameOf(DeviceInfo info)
    {
        if (OperatingSystem.IsWindows())
            return $"{info.Label ?? (info.Kind == DeviceKind.Network ? "Unidad de red" : "Disco local")} ({info.Root.TrimEnd('\\')})";
        return info.Label ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(info.Root));
    }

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
            var target = TargetsIn(targets, home).FirstOrDefault();
            return new Device(home, name, home, drive.TotalSize, drive.AvailableFreeSpace, drive.DriveFormat, true, target?.Id,
                "boot", "boot", "", null, settings.VisibleFor(home, true), settings.CanDeleteFor(home, true),
                IndexDepthText(target?.IndexDepth ?? settings.IndexDepthFor(home, "boot")),
                IndexDepthText(settings.IndexDepthFor(home, "boot")),
                target?.IndexState is { } state
                    ? new DeviceIndexState(IndexDepthText(state.Depth), state.Folders, state.Pending, state.Complete, state.DiskReads)
                    : null,
                DeviceIdentity.Empty);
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
}

/// <summary>
/// Lleva a los destinos activos la profundidad de indexado que dicen los ajustes: la elegida a mano
/// para el dispositivo o, si no, la de su categoría. Es idempotente: si no cambia, el engine no
/// rehace nada.
/// </summary>
public static class IndexDepths
{
    public static void ApplyAll(CopyEngine engine, Settings settings)
    {
        foreach (var device in DeviceScanner.List(engine.Targets, settings)) Apply(engine, settings, device);
    }

    public static void Apply(CopyEngine engine, Settings settings, Device device)
    {
        if (device.TargetId is not { } id) return;
        engine.Targets.FirstOrDefault(t => t.Id == id)
            ?.SetIndexDepth(settings.IndexDepthFor(device.Id, device.Kind));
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
        var devices = DeviceScanner.List(engine.Targets, settings);
        _failed.IntersectWith(devices.Select(d => d.Root)); // si lo quitan y vuelven a poner, se reintenta
        var previous = _present;
        _present = new HashSet<string>(devices.Select(d => d.Root), StringComparer.OrdinalIgnoreCase);
        foreach (var device in devices.Where(d => previous.Contains(d.Root)))
            RestoreFolders(device);
        foreach (var device in devices)
        {
            // Los visibles se activan solos; el del equipo empieza oculto (suele ser el origen). Si ya tiene
            // un destino conectado, nada; si el que tiene está desconectado (se quitó sin trabajo, así que
            // ya no lleva marca), registrarlo otra vez lo reengancha a su sesión por identidad.
            if (!device.Visible || _failed.Contains(device.Root)
                || DeviceScanner.TargetsIn(engine.Targets, device.Root).Any(t => t.IsConnected)) continue;
            try
            {
                var target = Activate(engine, settings, device);
                feed.Note($"{device.Name} conectado: listo como destino ({(target.Config.Read is IsolatedRead ? "aislado" : "compartido")}, {(target.Config.WriteMode == WriteMode.Unbuffered ? "sin búfer" : "con búfer")})", "acc");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _failed.Add(device.Root);
                feed.Note($"{device.Name}: no se puede usar como destino ({e.Message})", "bad");
            }
        }
        // Si la categoría o el override cambiaron mientras estaba desconectado, al volver se aplica
        // la profundidad que dicen los ajustes (antes se quedaba la de cuando se conectó).
        foreach (var device in devices) IndexDepths.Apply(engine, settings, device);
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

    /// <summary>Da de alta el dispositivo como destino desde su raíz, como el Copier: dónde queda cada cosa lo decide la estructura.</summary>
    public static Target Activate(CopyEngine engine, Settings settings, Device device)
    {
        var config = new TargetConfig
        {
            Read = DeviceScanner.ReadsIsolated(device) ? Read.Isolated() : Read.Shared(),
            WriteMode = settings.WriteModeFor(device.Kind),
            IndexDepth = settings.IndexDepthFor(device.Id, device.Kind),
        };
        var target = engine.AddTarget(device.Root, config, device.Identity);
        // Nombre y tipo van con cada fichero al historial del día.
        target.Labels = new Dictionary<string, string> { ["name"] = device.Name, ["kind"] = device.Kind };
        return target;
    }
}
