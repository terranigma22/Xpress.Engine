namespace Xpress.Engine.Server.Services;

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
