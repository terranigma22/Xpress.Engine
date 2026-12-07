using Microsoft.Extensions.DependencyInjection;

namespace Xpress.Engine.Server.Endpoints;

/// <summary>Salud del engine y memoria del proceso.</summary>
public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        var engine = app.ServiceProvider.GetRequiredService<CopyEngine>();
        var settings = app.ServiceProvider.GetRequiredService<Settings>();

        app.MapGet("/api/health", () =>
        {
            var snapshot = engine.GetSnapshot();
            var health = snapshot.Health;
            var memory = ProcessMemory.Read();
            return Results.Ok(new
            {
                // Degradado: el engine sigue vivo, pero algún servicio de fondo está reintentando.
                ok = health is null || health.State != EngineHealth.Degraded,
                engine = EngineStatus.HealthJson(health),
                // La cifra del engine es contabilidad; la del proceso es la real.
                memory = new
                {
                    mode = EngineStatus.MemoryModeText(engine),
                    sharedRamInUse = snapshot.SharedRamInUse,
                    sharedRamCapacity = snapshot.SharedRamCapacity,
                    sharedRamRetained = snapshot.SharedRamRetained,
                    sharedRamAuto = settings.SharedRamMb == 0,
                    process = EngineStatus.ProcessJson(memory),
                },
            });
        });
        return app;
    }
}
