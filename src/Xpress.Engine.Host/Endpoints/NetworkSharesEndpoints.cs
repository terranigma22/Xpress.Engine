using Microsoft.Extensions.DependencyInjection;
using Xpress.Engine.Devices;

namespace Xpress.Engine.Host.Endpoints;

/// <summary>Carpetas de red registradas a mano: salen como dispositivos de red mientras responden.</summary>
public static class NetworkSharesEndpoints
{
    public static IEndpointRouteBuilder MapNetworkSharesEndpoints(this IEndpointRouteBuilder app)
    {
        var settings = app.ServiceProvider.GetRequiredService<Settings>();
        var shares = app.ServiceProvider.GetRequiredService<NetworkShareProvider>();
        var devices = app.ServiceProvider.GetRequiredService<DeviceCatalog>();
        var feed = app.ServiceProvider.GetRequiredService<EventFeed>();

        app.MapGet("/api/network-shares", () => shares.Status());

        app.MapPost("/api/network-shares", (NetworkShareRequest request) =>
        {
            if (settings.AddNetworkShare(request.Path) is { } error) return Results.BadRequest(new { error });
            feed.Note($"Carpeta de red añadida: {request.Path!.Trim()}", "acc");
            // La primera revisión va por detrás: sale en Dispositivos en cuanto responda.
            _ = shares.List();
            devices.Invalidate();
            return Results.Ok(shares.Status());
        });

        app.MapDelete("/api/network-shares", (string path) =>
        {
            if (!settings.RemoveNetworkShare(path)) return Results.NotFound(new { error = "Esa carpeta de red no está registrada." });
            feed.Note($"Carpeta de red quitada: {path}", "acc");
            devices.Invalidate();
            return Results.Ok(shares.Status());
        });
        return app;
    }
}
