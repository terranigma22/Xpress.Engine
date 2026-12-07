using Microsoft.Extensions.DependencyInjection;

namespace Xpress.Engine.Server.Endpoints;

/// <summary>Copia sin terminar (apagón, cierre) y sesiones guardadas.</summary>
public static class SessionsEndpoints
{
    private const string Gone = "Esa sesión ya no existe.";

    public static IEndpointRouteBuilder MapSessionsEndpoints(this IEndpointRouteBuilder app)
    {
        var sessions = app.ServiceProvider.GetRequiredService<Sessions>();
        var restorer = app.ServiceProvider.GetRequiredService<SessionRestorer>();
        var feed = app.ServiceProvider.GetRequiredService<EventFeed>();

        app.MapGet("/api/recovery", () => sessions.Recovery() is { } r ? Results.Ok(restorer.ViewOf(null, r)) : Results.NoContent());

        app.MapPost("/api/recovery/continue", () =>
        {
            if (sessions.Recovery() is not { } r) return Results.BadRequest(new { error = "No hay ninguna copia sin terminar." });
            if (restorer.Continue(r, "Copia sin terminar retomada") is { } error) return Results.BadRequest(new { error });
            sessions.DiscardRecovery();
            return Results.Ok();
        });

        app.MapPost("/api/recovery/discard", () =>
        {
            sessions.DiscardRecovery();
            feed.Note("Copia sin terminar descartada", "warn");
            return Results.Ok();
        });

        app.MapPost("/api/recovery/save", (SaveSessionRequest request) =>
        {
            var error = sessions.SaveRecovery(request.Name, request.Replace ?? false);
            if (error == "exists") return Results.Conflict(new { error = "Ya hay una sesión guardada con ese nombre." });
            if (error is not null) return Results.BadRequest(new { error });
            feed.Note($"Copia sin terminar guardada como «{request.Name!.Trim()}»", "acc");
            return Results.Ok();
        });

        app.MapGet("/api/sessions", () => sessions.Saved().Select(s => restorer.ViewOf(s.Name, s.Session)));

        // Cargar una sesión guardada: se continúa y deja de estar en la lista (ahora es trabajo en curso).
        app.MapPost("/api/sessions/{name}/load", (string name) =>
        {
            if (sessions.Load(name) is not { } session) return Results.NotFound(new { error = Gone });
            if (restorer.Continue(session, $"Sesión «{name}» cargada") is { } error) return Results.BadRequest(new { error });
            sessions.Delete(name);
            return Results.Ok();
        });

        app.MapDelete("/api/sessions/{name}", (string name) =>
        {
            if (!sessions.Delete(name)) return Results.NotFound(new { error = Gone });
            feed.Note($"Sesión «{name}» borrada", "warn");
            return Results.Ok();
        });
        return app;
    }
}
