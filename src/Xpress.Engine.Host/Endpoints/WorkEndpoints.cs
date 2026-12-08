using Microsoft.Extensions.DependencyInjection;

namespace Xpress.Engine.Host.Endpoints;

/// <summary>Lista de trabajo de un destino: lo que copia, lo que espera (en orden), lo fallido, lo que no cabe y lo entregado.</summary>
public static class WorkEndpoints
{
    public static IEndpointRouteBuilder MapWorkEndpoints(this IEndpointRouteBuilder app)
    {
        var engine = app.ServiceProvider.GetRequiredService<CopyEngine>();
        var devices = app.ServiceProvider.GetRequiredService<DeviceCatalog>();
        var feed = app.ServiceProvider.GetRequiredService<EventFeed>();

        app.MapGet("/api/targets/{id:int}/work", (int id) =>
            engine.WithTarget(id, t => Results.Ok(t.GetWork().Select(w => new
            {
                w.Id,
                w.Path,
                w.Length,
                State = w.State switch
                {
                    WorkState.Queued => "queued",
                    WorkState.Copying => "copying",
                    WorkState.Done => "done",
                    WorkState.Failed => "failed",
                    WorkState.NoRoom => "noroom",
                    _ => "cancelled",
                },
                w.Written,
                w.First,
                w.Reason,
            }))));

        app.MapPost("/api/targets/{id:int}/work/cancel", (int id, WorkRequest request) =>
            engine.WithTarget(id, t =>
            {
                var n = request.Ids.Count(t.CancelFile);
                if (n > 0) feed.Note($"{devices.NameOf(t.Root)}: {n} fichero{(n == 1 ? "" : "s")} cancelado{(n == 1 ? "" : "s")} desde la lista", "warn");
                return Results.Ok(new { cancelled = n });
            }));

        app.MapPost("/api/targets/{id:int}/work/remove", (int id, WorkRequest request) =>
            engine.WithTarget(id, t =>
            {
                var n = t.RemoveFromWork(request.Ids);
                if (n > 0) feed.Note($"{devices.NameOf(t.Root)}: {n} fichero{(n == 1 ? "" : "s")} quitado{(n == 1 ? "" : "s")} de la lista", "warn");
                return Results.Ok(new { removed = n });
            }));

        // «No caben»: encolar otra vez (los elegidos, o todos sin ids) y vaciar la lista.
        app.MapPost("/api/targets/{id:int}/work/requeue", (int id, WorkRequest? request) =>
            engine.WithTarget(id, t =>
            {
                var ids = request?.Ids is { Length: > 0 } chosen ? chosen : null;
                var n = ids?.Length ?? t.GetNoRoom().Count;
                var job = t.RequeueNoRoom(ids);
                if (job is not null) feed.Note($"{devices.NameOf(t.Root)}: «No caben» se encola otra vez", "acc");
                return Results.Ok(new { requeued = job is null ? 0 : n, jobId = job?.Id });
            }));

        app.MapPost("/api/targets/{id:int}/work/clear-noroom", (int id) =>
            engine.WithTarget(id, t =>
            {
                var n = t.ClearNoRoom();
                if (n > 0) feed.Note($"{devices.NameOf(t.Root)}: «No caben» vaciada ({n} fichero{(n == 1 ? "" : "s")})", "warn");
                return Results.Ok(new { cleared = n });
            }));

        app.MapPost("/api/targets/{id:int}/work/first", (int id, WorkRequest request) =>
            engine.WithTarget(id, t =>
            {
                // En el orden en que se eligieron: el primero de la selección se copia primero.
                var n = request.Ids.Count(t.CopyFirst);
                if (n > 0) feed.Note($"{devices.NameOf(t.Root)}: {n} fichero{(n == 1 ? "" : "s")} se copia{(n == 1 ? "" : "n")} primero", "acc");
                return Results.Ok(new { first = n });
            }));
        return app;
    }
}
