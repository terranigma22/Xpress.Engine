using Microsoft.Extensions.DependencyInjection;

namespace Xpress.Engine.Server.Endpoints;

/// <summary>
/// Explorador interno: la carpeta con el estado de cada fichero, buscar, carpeta nueva, renombrar y
/// borrar. El engine se niega a tocar lo que se está copiando, la raíz del dispositivo o algo fuera de él.
/// </summary>
public static class ExplorerEndpoints
{
    public static IEndpointRouteBuilder MapExplorerEndpoints(this IEndpointRouteBuilder app)
    {
        var engine = app.ServiceProvider.GetRequiredService<CopyEngine>();
        var devices = app.ServiceProvider.GetRequiredService<DeviceCatalog>();
        var feed = app.ServiceProvider.GetRequiredService<EventFeed>();
        var watches = app.ServiceProvider.GetRequiredService<FolderWatches>();
        var deletes = app.ServiceProvider.GetRequiredService<DeleteService>();

        app.MapGet("/api/targets/{id:int}/browse", (int id, string? path) =>
            engine.WithTarget(id, t =>
            {
                // La versión se lee antes de leer la carpeta: lo que cambie mientras tanto se verá en la siguiente.
                var watch = watches.Of(t, path ?? "", create: true);
                var version = watch?.Version ?? -1;
                var listing = t.Browse(path ?? "");
                return Results.Ok(new
                {
                    Version = version,
                    Watching = watch?.IsWatching == true,
                    listing.FromCache,
                    listing.Folder,
                    listing.Free,
                    listing.Total,
                    Entries = listing.Entries.Select(EntryJson),
                });
            }));

        // ¿Cambió la carpeta desde la versión que tiene la interfaz? No toca el disco.
        app.MapGet("/api/targets/{id:int}/changed", (int id, string? path, long? since) =>
        {
            var target = engine.FindTarget(id);
            if (target is null) return Results.NotFound();
            var watch = watches.Of(target, path ?? "", create: false);
            if (watch is null || !watch.IsWatching) return Results.Ok(new { version = -1L, changed = true, watching = false });
            return Results.Ok(new { version = watch.Version, changed = watch.Version != since, watching = true });
        });

        // Buscar por nombre en la carpeta y todo lo de dentro. Recorre el dispositivo fuera del hilo de
        // peticiones y se corta si la interfaz deja de esperar (escribió otra cosa o cerró la búsqueda).
        app.MapGet("/api/targets/{id:int}/search", (int id, string? q, string? path, int? limit, CancellationToken ct) =>
            Task.Run(() => engine.WithTarget(id, t =>
            {
                var result = t.Search(q ?? "", path ?? "", limit ?? 500, ct);
                return Results.Ok(new { result.Truncated, Entries = result.Entries.Select(EntryJson) });
            }), ct).ContinueWith(task => task.IsCanceled || task.Exception?.InnerException is OperationCanceledException
                ? Results.StatusCode(499) : task.Result, TaskScheduler.Default));

        app.MapPost("/api/targets/{id:int}/folder", (int id, ExplorerRequest request) =>
            engine.WithTarget(id, t => Results.Ok(new { path = t.CreateFolder(request.Path ?? "", request.Name ?? "") })));

        app.MapPost("/api/targets/{id:int}/rename", (int id, ExplorerRequest request) =>
            engine.WithTarget(id, t =>
            {
                var to = t.Rename(request.Path ?? "", request.Name ?? "");
                feed.Note($"{devices.NameOf(t.Root)}: renombrado {request.Path} → {Path.GetFileName(to)}", "acc");
                return Results.Ok(new { path = to });
            }));

        // Borrar. Si no acaba enseguida, sigue en segundo plano y el resultado llega al feed.
        app.MapPost("/api/targets/{id:int}/delete", async (int id, ExplorerRequest request) =>
        {
            var t = engine.FindTarget(id);
            if (t is null) return Results.NotFound();
            var outcome = await deletes.DeleteAsync(t, request.Paths ?? []);
            return outcome.Error is { } error ? Results.BadRequest(new { error }) : Results.Ok(outcome.Result);
        });
        return app;
    }

    private static object EntryJson(BrowseEntry e) => new
    {
        e.Name, e.Path, e.IsFolder, e.Length,
        Modified = e.LastWriteUtc == default ? (DateTime?)null : e.LastWriteUtc,
        State = e.State.ToString().ToLowerInvariant(),
        e.Progress, e.Pending, e.Failed, e.Items, e.Size,
    };
}
