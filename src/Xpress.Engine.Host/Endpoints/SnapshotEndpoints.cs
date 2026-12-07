using Microsoft.Extensions.DependencyInjection;

namespace Xpress.Engine.Host.Endpoints;

/// <summary>La foto del estado y los eventos del registro.</summary>
public static class SnapshotEndpoints
{
    public static IEndpointRouteBuilder MapSnapshotEndpoints(this IEndpointRouteBuilder app)
    {
        var snapshots = app.ServiceProvider.GetRequiredService<SnapshotBuilder>();
        var feed = app.ServiceProvider.GetRequiredService<EventFeed>();
        var exporter = app.ServiceProvider.GetRequiredService<LogExporter>();
        var shell = app.ServiceProvider.GetRequiredService<DesktopShell>();

        // Foto del estado para pintar la interfaz.
        app.MapGet("/api/snapshot", () => snapshots.Build());

        app.MapGet("/api/events", (long? after) => feed.Since(after ?? 0));

        // Exportar el registro para enviarlo si hay problemas; se muestra en el Finder / Explorador.
        app.MapPost("/api/log/export", async () =>
        {
            try
            {
                await feed.FlushAsync();   // lo último anotado, también en el fichero
                var path = exporter.Export();
                shell.Reveal(path);
                return Results.Ok(new { path });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Results.BadRequest(new { error = $"No se pudo guardar el registro: {e.Message}" });
            }
        });
        return app;
    }
}
