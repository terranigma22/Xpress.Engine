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
        if (DeviceProvider.Phones is { } phones)
            phones.ReadFailed += (device, e) => feed.Note($"No se pudo leer el celular ({device}): {e.Message}", "warn");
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
        var config = settings.ApplyCopy(new TargetConfig
        {
            Read = isolated ? Read.Isolated() : Read.Shared(),
            WriteMode = settings.WriteModeFor(device.Kind),
            IndexDepth = settings.IndexDepthFor(device.Id, device.Kind),
        });
        // Celulares y memorias leen y escriben por su cuenta: los pequeños nunca van por copia directa.
        if (isolated) config = config with { SmallFiles = SmallFileCopy.Shared };
        // Un disco de otro equipo o un celular se escriben con su driver: allí no hay «sin búfer».
        var driver = DriverFor(device, options);
        if (driver is not null) config = config with { WriteMode = WriteMode.Buffered };
        // El desarrollador puede ajustarla (lectura, escritura, RAM) antes de engancharlo.
        if (options?.TargetConfigurator is { } configure) config = configure(device, config);
        var target = driver is not null
            ? engine.AddTarget(driver, config, device.Identity)
            : engine.AddTarget(device.Root, config, device.Identity);
        // Nombre y tipo van con cada fichero al historial del día.
        target.Labels = new Dictionary<string, string> { ["name"] = device.Name, ["kind"] = device.Kind };
        target.Alias = settings.AliasFor(device.Id);
        if (target.Alias is { } alias) target.Labels = new Dictionary<string, string>(target.Labels) { ["alias"] = alias };
        return target;
    }

    /// <summary>¿Se puede activar ya? Una carpeta que existe, un disco de otro equipo que responde o un celular conectado.</summary>
    public static bool Available(Device device, XpressEngineHostOptions? options) =>
        options?.Remote?.Owns(device.Root) == true
        || DeviceProvider.Phones?.DriverFor(device.Root)?.RootExists() == true
        || (DevicePaths.IsFolder(device.Root) && Directory.Exists(device.Root));

    /// <summary>El driver de lo que no es una carpeta de este equipo: un disco de otro equipo o un celular (MTP).</summary>
    private static ITargetDriver? DriverFor(Device device, XpressEngineHostOptions? options) =>
        options?.Remote?.DriverFor(device.Root) ?? DeviceProvider.Phones?.DriverFor(device.Root);

    /// <summary>
    /// Los visibles se activan solos; el del equipo empieza oculto (suele ser el origen).
    /// </summary>
    private sealed class Policy(CopyEngine engine, Settings settings, DeviceScanner scanner, XpressEngineHostOptions options) : IAttachPolicy<Device>
    {
        public IReadOnlyList<Device> List() => scanner.List(engine.Targets, settings);

        public string RootOf(Device device) => device.Root;

        // Una carpeta, un disco de otro equipo o un celular (con su driver MTP).
        public bool ShouldAttach(Device device) =>
            device.Visible && (DevicePaths.IsFolder(device.Root) || options.Remote?.Owns(device.Root) == true
                || DeviceProvider.Phones?.DriverFor(device.Root) is not null)
            && (options.AttachRule?.Invoke(device) ?? true);

        public Target Attach(Device device) => Activate(engine, settings, device, options);
    }
}
