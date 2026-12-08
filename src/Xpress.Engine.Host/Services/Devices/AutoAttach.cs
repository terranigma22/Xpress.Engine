using Xpress.Engine.Host.Hosting;
using Xpress.Engine.Devices;

namespace Xpress.Engine.Host.Services;

/// <summary>
/// Activa como destino cada dispositivo visible que aparece, con <see cref="DeviceAttacher{TDevice}"/>
/// de <c>Xpress.Engine.Devices</c>. Aquí solo va lo de esta app: qué se activa y cómo (los ajustes)
/// y las notas del registro.
/// </summary>
public sealed class AutoAttach
{
    private readonly DeviceAttacher<Device> _attacher;

    public AutoAttach(CopyEngine engine, EventFeed feed, Settings settings, DeviceScanner scanner, XpressEngineHostOptions options)
    {
        _attacher = new DeviceAttacher<Device>(engine, new Policy(engine, settings, scanner, options));
        _attacher.ScanFailed += e => feed.Note($"Error al revisar dispositivos: {e.Message}", "bad");
        _attacher.Attached += (device, target) =>
            feed.Note($"{device.Name} conectado: listo como destino ({(target.Config.Read is IsolatedRead ? "aislado" : "compartido")}, {(target.WriteMode == WriteMode.Unbuffered ? "sin búfer" : "con búfer")})", "acc");
        _attacher.AttachFailed += (device, e) => feed.Note($"{device.Name}: no se puede usar como destino ({e.Message})", "bad");
        _attacher.FolderRestored += device => feed.Note($"{device.Name}: su carpeta se había borrado; se creó otra vez", "warn");
        _attacher.FolderRestoreFailed += (device, e) => feed.Note($"{device.Name}: no se pudo recrear la carpeta ({e.Message})", "bad");
        // Si la categoría o el override cambiaron mientras estaba desconectado, al volver se aplica
        // la profundidad que dicen los ajustes (antes se quedaba la de cuando se conectó).
        _attacher.Scanned += devices =>
        {
            foreach (var device in devices) IndexDepths.Apply(engine, settings, device);
        };
    }

    public void Start(CancellationToken stopping) => _ = _attacher.Start(stopping);

    /// <summary>Da de alta el dispositivo como destino desde su raíz, como el Copier: dónde queda cada cosa lo decide la estructura.</summary>
    public static Target Activate(CopyEngine engine, Settings settings, Device device, XpressEngineHostOptions? options = null)
    {
        var isolated = DeviceScanner.ReadsIsolated(device);
        var config = new TargetConfig
        {
            Read = isolated ? Read.Isolated() : Read.Shared(),
            WriteMode = settings.WriteModeFor(device.Kind),
            IndexDepth = settings.IndexDepthFor(device.Id, device.Kind),
            SmallFileWriters = SmallFileWritersFor(device, isolated),
        };
        // Un disco de otro equipo se escribe allí, con su caché y de uno en uno: aquí no hay «sin búfer».
        var remote = options?.Remote?.DriverFor(device.Root);
        if (remote is not null) config = config with { WriteMode = WriteMode.Buffered, SmallFileWriters = 1 };
        // El desarrollador puede ajustarla (lectura, escritura, RAM) antes de engancharlo.
        if (options?.TargetConfigurator is { } configure) config = configure(device, config);
        var target = remote is not null
            ? engine.AddTarget(remote, config, device.Identity)
            : engine.AddTarget(device.Root, config, device.Identity);
        // Nombre y tipo van con cada fichero al historial del día.
        target.Labels = new Dictionary<string, string> { ["name"] = device.Name, ["kind"] = device.Kind };
        return target;
    }

    /// <summary>
    /// Ficheros pequeños a la vez: 4 en los discos compartidos y 1 (uno tras otro, en orden) en los
    /// aislados y en FAT, FAT32 y exFAT, donde el orden de creación es el que enseñan la radio del coche,
    /// la tele o el reproductor.
    /// </summary>
    public static int SmallFileWritersFor(Device device, bool isolated) =>
        isolated || IsFat(device.Format) ? 1 : 4;

    private static bool IsFat(string format) =>
        format.Contains("fat", StringComparison.OrdinalIgnoreCase) || format.Contains("msdos", StringComparison.OrdinalIgnoreCase);

    /// <summary>¿Se puede activar ya? Una carpeta que existe, o un disco de otro equipo que responde.</summary>
    public static bool Available(Device device, XpressEngineHostOptions? options) =>
        options?.Remote?.Owns(device.Root) == true || (DevicePaths.IsFolder(device.Root) && Directory.Exists(device.Root));

    /// <summary>
    /// Los visibles se activan solos; el del equipo empieza oculto (suele ser el origen).
    /// </summary>
    private sealed class Policy(CopyEngine engine, Settings settings, DeviceScanner scanner, XpressEngineHostOptions options) : IAttachPolicy<Device>
    {
        public IReadOnlyList<Device> List() => scanner.List(engine.Targets, settings);

        public string RootOf(Device device) => device.Root;

        // Un teléfono por MTP sale en la lista, pero aún no tiene driver para ser destino.
        public bool ShouldAttach(Device device) =>
            device.Visible && (DevicePaths.IsFolder(device.Root) || options.Remote?.Owns(device.Root) == true)
            && (options.AttachRule?.Invoke(device) ?? true);

        public Target Attach(Device device) => Activate(engine, settings, device, options);
    }
}
