using Microsoft.Extensions.DependencyInjection;

namespace Xpress.Engine.Host.Endpoints;

/// <summary>Ajustes de la app.</summary>
public static class SettingsEndpoints
{
    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        var engine = app.ServiceProvider.GetRequiredService<CopyEngine>();
        var settings = app.ServiceProvider.GetRequiredService<Settings>();
        var devices = app.ServiceProvider.GetRequiredService<DeviceCatalog>();

        app.MapGet("/api/settings", () => settings.View(engine));

        // Cambia solo lo que venga; se guarda en disco al momento.
        app.MapPost("/api/settings", (SettingsRequest request) =>
        {
            var error = settings.Apply(request);
            settings.ApplyTo(engine);
            IndexDepths.ApplyAll(engine, settings, devices.Scan());
            devices.Invalidate();   // que la próxima lectura de dispositivos ya vea la profundidad nueva
            return error is null ? Results.Ok(settings.View(engine)) : Results.BadRequest(new { error });
        });
        return app;
    }
}
