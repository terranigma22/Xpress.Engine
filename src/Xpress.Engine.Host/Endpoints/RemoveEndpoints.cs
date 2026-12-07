using Microsoft.Extensions.DependencyInjection;

namespace Xpress.Engine.Server.Endpoints;

/// <summary>
/// Quitar tirando (Ctrl al soltar): lo contrario de una tirada. Solo se quitan los ficheros que son
/// el mismo que se tira; lo distinto se deja.
/// </summary>
public static class RemoveEndpoints
{
    public static IEndpointRouteBuilder MapRemoveEndpoints(this IEndpointRouteBuilder app)
    {
        var engine = app.ServiceProvider.GetRequiredService<CopyEngine>();
        var devices = app.ServiceProvider.GetRequiredService<DeviceCatalog>();
        var resolver = app.ServiceProvider.GetRequiredService<CopyRequestResolver>();
        var deletes = app.ServiceProvider.GetRequiredService<DeleteService>();

        // Lo que se quitaría de cada destino, sin tocar nada, para confirmar.
        app.MapPost("/api/remove/preview", (CopyRequest request) =>
        {
            if (resolver.Resolve(request, out var error) is not { } copy) return Results.BadRequest(new { error });
            try
            {
                return Results.Ok(engine.PlanRemoval(copy.Paths, copy.Targets, copy.Options).Select(p => new
                {
                    p.TargetId,
                    Name = devices.NameOf(p.Root),
                    Refused = p.Refused ?? (devices.DeviceOf(p.Root) is { CanDelete: false } ? "No deja borrar: actívalo en Dispositivos." : null),
                    RemoveCount = p.Remove.Count,
                    p.RemoveBytes,
                    DifferentCount = p.Different.Count,
                    Different = p.Different.Take(50).Select(f => f.Path),
                    p.Missing,
                }));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Results.BadRequest(new { error = e.Message });
            }
        });

        // Vuelve a calcular lo que se quita (el disco pudo cambiar desde la confirmación) y lo quita en
        // segundo plano, destino a destino; el resultado va al feed.
        app.MapPost("/api/remove", (CopyRequest request) =>
        {
            if (resolver.Resolve(request, out var error) is not { } copy) return Results.BadRequest(new { error });
            IReadOnlyList<RemovalPlan> plans;
            try { plans = engine.PlanRemoval(copy.Paths, copy.Targets, copy.Options); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Results.BadRequest(new { error = e.Message });
            }
            return Results.Ok(new { started = deletes.StartRemoval(plans, copy.Targets) });
        });
        return app;
    }
}
