using Microsoft.Extensions.DependencyInjection;

namespace Xpress.Engine.Server.Endpoints;

/// <summary>Lectores de origen: cambiar, ayudar, paralelo, pausar, continuar y cancelar.</summary>
public static class ReadersEndpoints
{
    public static IEndpointRouteBuilder MapReadersEndpoints(this IEndpointRouteBuilder app)
    {
        var engine = app.ServiceProvider.GetRequiredService<CopyEngine>();
        var devices = app.ServiceProvider.GetRequiredService<DeviceCatalog>();
        var feed = app.ServiceProvider.GetRequiredService<EventFeed>();

        // Cambiar lector: lo pendiente que se lee de un disco pasa a leerse de otro con la misma información.
        app.MapPost("/api/readers/switch", (SwitchReaderRequest request) =>
        {
            var result = engine.SwitchSource(request.Root, request.To);
            if (result.Switched)
                feed.Note($"Lector {devices.ReaderName(request.Root)} → {devices.ReaderName(request.To)}: {result.Files} fichero{(result.Files == 1 ? "" : "s")} pendiente{(result.Files == 1 ? "" : "s")} se leen ahora de {result.ToFolder}", "acc");
            return Results.Ok(new
            {
                result.Switched,
                result.Error,
                result.FromFolder,
                result.ToFolder,
                result.Files,
                result.Bytes,
                Missing = result.Missing.Take(500).ToList(),
                MissingCount = result.Missing.Count,
            });
        });

        // Cuántos ficheros lee a la vez un lector (como la prioridad: se sube y se baja).
        app.MapPost("/api/readers/parallel", (ReaderParallelRequest request) =>
            Results.Ok(new { parallel = engine.SetReaderParallel(request.Root, request.Value) }));

        // Ayudar a lector: otro disco con la misma información lee parte de lo pendiente.
        app.MapPost("/api/readers/help", (ReaderHelperRequest request) =>
        {
            var result = engine.AddReaderHelper(request.Root, request.Folder);
            if (result.Added)
                feed.Note($"{devices.ReaderName(request.Folder)} ayuda a {devices.ReaderName(request.Root)}: tiene {result.Files} de los ficheros pendientes", "acc");
            return Results.Ok(result);
        });

        app.MapPost("/api/readers/unhelp", (ReaderHelperRequest request) =>
        {
            if (engine.RemoveReaderHelper(request.Root, request.Folder))
                feed.Note($"{devices.ReaderName(request.Folder)} ya no ayuda a {devices.ReaderName(request.Root)}", "mute");
            return Results.Ok();
        });

        // Pausar, continuar y cancelar un lector: solo lo que se lee de ese disco. Los demás lectores siguen.
        app.MapPost("/api/readers/pause", (ReaderRequest request) =>
        {
            if (engine.PauseReader(request.Root))
                feed.Note($"Lector {devices.ReaderName(request.Root)} en pausa: termina lo que lee y no empieza nada más", "warn");
            return Results.Ok();
        });

        app.MapPost("/api/readers/resume", (ReaderRequest request) =>
        {
            if (engine.ResumeReader(request.Root))
                feed.Note($"Lector {devices.ReaderName(request.Root)} continúa", "ok");
            return Results.Ok();
        });

        app.MapPost("/api/readers/cancel", (ReaderRequest request) =>
        {
            var cancelled = engine.CancelReader(request.Root);
            if (cancelled > 0)
                feed.Note($"Lector {devices.ReaderName(request.Root)} cancelado: {cancelled} copia{(cancelled == 1 ? "" : "s")} pendiente{(cancelled == 1 ? "" : "s")} sin hacer", "warn");
            return Results.Ok(new { cancelled });
        });
        return app;
    }
}
