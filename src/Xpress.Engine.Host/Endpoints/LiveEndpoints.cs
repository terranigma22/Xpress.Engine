using Xpress.Engine.Host.Services.Live;

namespace Xpress.Engine.Host.Endpoints;

/// <summary>
/// Encender y apagar la página en vivo desde la interfaz local. La página en sí la sirve
/// <see cref="LiveServer"/> en su propio puerto, sin nada de esta API.
/// </summary>
public static class LiveEndpoints
{
    public sealed record LiveRequest(bool? Enabled, bool? ShowFiles);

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
        return app;
    }
}
