using Xpress.Engine.Devices;

namespace Xpress.Engine.Host.Hosting;

/// <summary>Tareas de copia desde la shell por un named pipe: a la carpeta o dispositivo indicado, o a todos los activos.</summary>
public static class ShellPipe
{
    public static void StartShellPipe(this WebApplication app, string pipeName)
    {
        var engine = app.Services.GetRequiredService<CopyEngine>();
        var settings = app.Services.GetRequiredService<Settings>();
        var devices = app.Services.GetRequiredService<DeviceCatalog>();
        var feed = app.Services.GetRequiredService<EventFeed>();
        var jobs = app.Services.GetRequiredService<JobRegistry>();
        var options = app.Services.GetRequiredService<XpressEngineHostOptions>();

        _ = CopyPipe.Start(engine, pipeName, copy =>
            {
                if (copy.Target is null) return engine.Targets.Where(t => t.IsConnected && devices.IsVisible(t)).ToList();
                var full = Path.GetFullPath(copy.Target);
                // El dispositivo que contiene esa carpeta (el de raíz más larga, por si hay uno dentro de otro).
                var device = devices.Scan()
                    .Where(d => Directory.Exists(d.Root) && DevicePaths.IsUnder(full, d.Root))
                    .MaxBy(d => d.Root.Length);
                return device is null ? [] : [AutoAttach.Activate(engine, settings, device, options)];
            },
            app.Lifetime.ApplicationStopping,
            new CopyOptions { StructureOf = t => settings.StructureFor(devices.DeviceOf(t.Root)?.Kind) },
            (job, copy) =>
            {
                jobs.Add(job);
                var to = copy.Target is null ? "todos los destinos"
                    : devices.NameOf(engine.Targets.Where(t => DevicePaths.IsUnder(Path.GetFullPath(copy.Target), t.Root)).MaxBy(t => t.Root.Length)?.Root ?? copy.Target);
                feed.Note($"Shell: {Format.Describe([.. copy.Sources])} a {to}", "acc");
            });
        Console.WriteLine($"Tareas de copia por pipe: {pipeName}");
    }
}
