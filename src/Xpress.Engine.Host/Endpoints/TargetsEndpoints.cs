using Xpress.Engine.Host.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Xpress.Engine.Host.Endpoints;

/// <summary>Destinos: activarlos a mano y sus acciones (pausa, prioridad, abrir…), y la pausa general.</summary>
public static class TargetsEndpoints
{
    // Prioridad de 0 a 5: más prioridad, su lector lo atiende antes.
    private const int MaxPriority = 5;

    public static IEndpointRouteBuilder MapTargetsEndpoints(this IEndpointRouteBuilder app)
    {
        var engine = app.ServiceProvider.GetRequiredService<CopyEngine>();
        var settings = app.ServiceProvider.GetRequiredService<Settings>();
        var devices = app.ServiceProvider.GetRequiredService<DeviceCatalog>();
        var feed = app.ServiceProvider.GetRequiredService<EventFeed>();
        var shell = app.ServiceProvider.GetRequiredService<DesktopShell>();
        var options = app.ServiceProvider.GetRequiredService<XpressEngineHostOptions>();

        // Usar un dispositivo como destino a mano (los externos se activan solos; el del equipo, no).
        app.MapPost("/api/targets", (AddTargetRequest request) =>
        {
            var device = devices.Scan().FirstOrDefault(d => d.Root == request.Root);
            if (device is null || !AutoAttach.Available(device, options))
                return Results.BadRequest(new { error = "Ese dispositivo no está disponible." });
            var target = AutoAttach.Activate(engine, settings, device, options);
            return Results.Ok(new { id = target.Id });
        });

        app.MapPost("/api/targets/{id:int}/{action}", (int id, string action, PriorityRequest? body) =>
        {
            var target = engine.FindTarget(id);
            if (target is null) return Results.NotFound();
            switch (action)
            {
                case "pause": target.Pause(); break;
                case "resume": target.Resume(); break;
                case "cancel": target.Cancel(); break;
                case "retry": target.RetryFailed(); break;   // «Copiar ficheros con errores», como el Copier
                // «unpriority» quita la prioridad.
                case "priority": target.Priority = Math.Clamp(target.Priority + (body?.Delta ?? 1), 0, MaxPriority); break;
                case "unpriority": target.Priority = 0; break;
                case "open":
                    // Abrir en el Finder / Explorador (cosa del cliente, no del engine): la raíz, una carpeta o
                    // el fichero señalado dentro de su carpeta.
                    if (!Directory.Exists(target.Root)) return Results.BadRequest(new { error = "La carpeta del dispositivo no está disponible." });
                    if (TargetPaths.Inside(target, body?.Path) is not { } where) return Results.BadRequest(new { error = "Ruta no válida." });
                    shell.Reveal(where);
                    break;
                case "launch":
                    // Abrir un fichero del destino con su aplicación (reproducir un vídeo, ver una foto…).
                    if (TargetPaths.Inside(target, body?.Path) is not { } file || !File.Exists(file)) return Results.BadRequest(new { error = "El fichero ya no existe." });
                    shell.Launch(file);
                    break;
                default: return Results.BadRequest(new { error = $"Acción desconocida: {action}" });
            }
            return Results.Ok();
        });

        // Pausa general: todo el trabajo de la app. Cada destino pausado a mano sigue así al continuar.
        app.MapPost("/api/pause", () => { engine.Pause(); feed.Note("Todo en pausa", "warn"); return Results.Ok(); });
        app.MapPost("/api/resume", () => { engine.Resume(); feed.Note("Todo continúa", "ok"); return Results.Ok(); });
        return app;
    }
}
