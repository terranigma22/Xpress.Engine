using Xpress.Engine.Host.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Xpress.Engine.Host.Endpoints;

/// <summary>Dispositivos detectados (esto es del cliente, no del engine) y sus ajustes.</summary>
public static class DevicesEndpoints
{
    private const string Unavailable = "Ese dispositivo no está disponible.";

    public static IEndpointRouteBuilder MapDevicesEndpoints(this IEndpointRouteBuilder app)
    {
        var engine = app.ServiceProvider.GetRequiredService<CopyEngine>();
        var settings = app.ServiceProvider.GetRequiredService<Settings>();
        var devices = app.ServiceProvider.GetRequiredService<DeviceCatalog>();
        var feed = app.ServiceProvider.GetRequiredService<EventFeed>();
        var options = app.ServiceProvider.GetRequiredService<XpressEngineHostOptions>();

        app.MapGet("/api/devices", () => devices.Scan());

        // Cambiar el tipo de un dispositivo a mano (null: el detectado). La estructura cambia ya; la
        // lectura y la escritura, al volver a conectarlo (el destino activo no se toca a mitad de copia).
        app.MapPost("/api/devices/kind", (DeviceKindRequest request) =>
        {
            if (request.Kind is not null && !DeviceScanner.Kinds.Contains(request.Kind))
                return Results.BadRequest(new { error = $"Tipo desconocido: {request.Kind}" });
            var device = devices.Scan().FirstOrDefault(d => d.Id == request.Id);
            if (device is null) return Results.BadRequest(new { error = Unavailable });
            settings.SetKind(device.Id, request.Kind == device.DetectedKind ? null : request.Kind);
            devices.Invalidate();
            // Lo que copie desde ahora se anota en el historial con su tipo nuevo.
            var kind = request.Kind ?? device.DetectedKind;
            foreach (var t in engine.Targets.Where(t => Path.GetFullPath(t.Root) == Path.GetFullPath(device.Root)))
                t.Labels = new Dictionary<string, string>(t.Labels) { ["kind"] = kind };
            feed.Note($"{device.Name}: tipo cambiado a mano; la lectura y la escritura se aplican al volver a conectarlo", "acc");
            IndexDepths.ApplyAll(engine, settings, devices.Scan());
            return Results.Ok(devices.Scan());
        });

        // Poner o quitar el alias de un dispositivo: se enseña en lugar de su nombre, también en su destino activo.
        app.MapPost("/api/devices/alias", (DeviceAliasRequest request) =>
        {
            var device = devices.Scan().FirstOrDefault(d => d.Id == request.Id);
            if (device is null) return Results.BadRequest(new { error = Unavailable });
            var alias = string.IsNullOrWhiteSpace(request.Alias) ? null : request.Alias.Trim();
            if (alias is { Length: > 40 }) return Results.BadRequest(new { error = "El alias no puede pasar de 40 caracteres." });
            settings.SetAlias(device.Id, alias);
            foreach (var t in engine.Targets.Where(t => Path.GetFullPath(t.Root) == Path.GetFullPath(device.Root)))
            {
                t.Alias = alias;
                // Lo que copie desde ahora va al historial del día con su alias.
                var labels = new Dictionary<string, string>(t.Labels);
                if (alias is null) labels.Remove("alias"); else labels["alias"] = alias;
                t.Labels = labels;
            }
            devices.Invalidate();
            return Results.Ok(devices.Scan());
        });

        // Mostrar u ocultar dispositivos (como «Ocultar» del Copier). Uno visible se activa como destino;
        // uno oculto no sale en Destinos (salvo con trabajo en curso) ni recibe las tiradas «a todos».
        app.MapPost("/api/devices/visible", (DeviceVisibleRequest request) =>
        {
            var chosen = devices.Scan().Where(d => request.Ids?.Contains(d.Id) == true).ToList();
            if (chosen.Count == 0) return Results.BadRequest(new { error = Unavailable });
            settings.SetVisible(chosen.Select(d => (d.Id, d.IsSystem)), request.Visible);
            devices.Invalidate();
            if (request.Visible)
                foreach (var d in chosen.Where(d => d.TargetId is null && AutoAttach.Available(d, options)))
                {
                    try { AutoAttach.Activate(engine, settings, d with { Visible = true }, options); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { feed.Note($"{d.Name}: no se puede usar como destino ({e.Message})", "bad"); }
                }
            return Results.Ok(devices.Scan());
        });

        // Dejar o no borrar desde el explorador en un dispositivo (por defecto sí, salvo en el del equipo).
        app.MapPost("/api/devices/delete-allowed", (DeviceDeleteRequest request) =>
        {
            var chosen = devices.Scan().Where(d => request.Ids?.Contains(d.Id) == true).ToList();
            if (chosen.Count == 0) return Results.BadRequest(new { error = Unavailable });
            settings.SetCanDelete(chosen.Select(d => (d.Id, d.IsSystem)), request.Allowed);
            devices.Invalidate();
            return Results.Ok(devices.Scan());
        });

        // Profundidad de indexado del explorador por dispositivo. null: la de su categoría.
        app.MapPost("/api/devices/index", (DeviceIndexRequest request) =>
        {
            if (request.Depth is not null && !Settings.IndexModes.Contains(request.Depth))
                return Results.BadRequest(new { error = $"Modo de indexado desconocido: {request.Depth}" });
            var chosen = devices.Scan().Where(d => request.Ids?.Contains(d.Id) == true).ToList();
            if (chosen.Count == 0) return Results.BadRequest(new { error = Unavailable });
            settings.SetIndexDepth(chosen.Select(d => (d.Id, d.Kind)), request.Depth);
            IndexDepths.ApplyAll(engine, settings, devices.Scan());
            devices.Invalidate();
            return Results.Ok(devices.Scan());
        });
        return app;
    }
}
