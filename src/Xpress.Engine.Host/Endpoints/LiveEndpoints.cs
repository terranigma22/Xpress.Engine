using Xpress.Engine.Host.Services.Live;

namespace Xpress.Engine.Host.Endpoints;

/// <summary>
/// Encender y apagar la página en vivo desde la interfaz local. La página en sí la sirve
/// <see cref="LiveServer"/> en su propio puerto, sin nada de esta API.
/// </summary>
public static class LiveEndpoints
{
    public sealed record LiveRequest(bool? Enabled, bool? ShowFiles);

    /// <summary>Qué dirección abrir: una de <see cref="LiveStatus.Addresses"/>; null, la más a mano.</summary>
    public sealed record LiveOpenRequest(string? Address);

    public static IEndpointRouteBuilder MapLiveEndpoints(this IEndpointRouteBuilder app)
    {
        var live = app.ServiceProvider.GetService<LiveServer>();
        var settings = app.ServiceProvider.GetRequiredService<Settings>();
        if (live is null)
        {
            app.MapGet("/api/live", () => new LiveStatus(false, false, false, false, 0, [], null));
            return app;
        }

        app.MapGet("/api/live", () => live.Status());
        app.MapPost("/api/live", async (LiveRequest request, CancellationToken ct) =>
        {
            settings.SetLive(request.Enabled, request.ShowFiles);
            await live.ApplyAsync(ct);
            return live.Status();
        });
        // Abrirla en el navegador de este equipo (por la red que se pida); si está apagada, se enciende primero.
        app.MapPost("/api/live/open", async (LiveOpenRequest? request, DesktopShell shell, CancellationToken ct) =>
        {
            var address = request?.Address;
            if (address is not null && !live.Status().Addresses.Contains(address))
                return Results.BadRequest(new { error = $"Este equipo no tiene la dirección {address}." });
            if (!settings.Live().Enabled)
            {
                settings.SetLive(true, null);
                await live.ApplyAsync(ct);
            }
            if (live.LocalUrl() is not { } url)
                return Results.Problem(live.Status().Error ?? "La página en vivo no está abierta.", statusCode: 409);
            if (address is not null) url = $"http://{address}:{live.Port}/";
            shell.Launch(url);
            return Results.Ok(live.Status());
        });
        return app;
    }
}
