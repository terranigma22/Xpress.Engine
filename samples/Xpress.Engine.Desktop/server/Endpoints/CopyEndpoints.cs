using Microsoft.Extensions.DependencyInjection;

namespace Xpress.Engine.Server.Endpoints;

/// <summary>Tiradas (copiar, diferencias, espejo, sincronizar), su vista previa y clonar listas.</summary>
public static class CopyEndpoints
{
    public static IEndpointRouteBuilder MapCopyEndpoints(this IEndpointRouteBuilder app)
    {
        var engine = app.ServiceProvider.GetRequiredService<CopyEngine>();
        var devices = app.ServiceProvider.GetRequiredService<DeviceCatalog>();
        var feed = app.ServiceProvider.GetRequiredService<EventFeed>();
        var jobs = app.ServiceProvider.GetRequiredService<JobRegistry>();
        var resolver = app.ServiceProvider.GetRequiredService<CopyRequestResolver>();

        // Tirar rutas: vuelve al instante; el engine recorre, encola y reparte.
        // «mode»: copy (por defecto), differences, mirror o sync: dejar el destino igual que lo tirado.
        app.MapPost("/api/copy", (CopyRequest request) =>
        {
            if (resolver.Resolve(request, out var error) is not { } copy) return Results.BadRequest(new { error });
            var job = engine.Copy(copy.Paths, copy.Targets, copy.Options);
            jobs.Add(job);
            var how = copy.Options.Mode switch
            {
                CopyMode.Differences => " (eliminar diferencias)",
                CopyMode.Mirror => " (espejo)",
                CopyMode.Sync => " (sincronizar)",
                _ => copy.Options.OnlyFiles ? " (solo ficheros)" : "",
            };
            feed.Note($"Tirado: {Format.Describe(copy.Paths)} a {copy.Targets.Count} destino{(copy.Targets.Count == 1 ? "" : "s")}{how}", "acc");
            return Results.Ok(new { jobId = job.Id });
        });

        // Lo que haría una tirada en cada destino, sin tocar nada: para confirmar antes de borrar.
        app.MapPost("/api/copy/preview", (CopyRequest request) =>
        {
            if (resolver.Resolve(request, out var error) is not { } copy) return Results.BadRequest(new { error });
            try
            {
                var plans = engine.PlanSync(copy.Paths, copy.Targets, copy.Options);
                return Results.Ok(plans.Select(p => new
                {
                    p.TargetId,
                    Name = devices.DeviceOf(p.Root)?.Name ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(p.Root)),
                    p.Refused,
                    p.Scopes,
                    Delete = p.Delete.Take(200).Select(f => new { f.Path, f.Length }),
                    DeleteCount = p.Delete.Count,
                    p.DeleteBytes,
                    MoveCount = p.Move.Count,
                    CopyCount = p.Copy.Count,
                    p.CopyBytes,
                }));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Results.BadRequest(new { error = e.Message });
            }
        });

        // Clonar lista: los destinos reciben lo que tiene «fromId», en la misma ruta, leído de los originales.
        app.MapPost("/api/clone", (CloneRequest request) =>
        {
            var from = engine.FindTarget(request.FromId);
            if (from is null) return Results.BadRequest(new { error = "No existe el dispositivo de origen." });
            var to = engine.Targets.Where(t => request.ToIds?.Contains(t.Id) == true && t != from).ToList();
            if (to.Count == 0) return Results.BadRequest(new { error = "Selecciona los dispositivos que recibirán la lista." });
            try
            {
                var job = engine.Clone(from, to);
                jobs.Add(job);
                feed.Note($"Clonado {devices.DeviceOf(from.Root)?.Name ?? from.Root} → {to.Count} dispositivo{(to.Count == 1 ? "" : "s")}", "acc");
                return Results.Ok(new { jobId = job.Id });
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = e.Message });
            }
        });
        return app;
    }
}
