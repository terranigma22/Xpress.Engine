using Xpress.Engine.Host.Services.Network;

namespace Xpress.Engine.Host.Endpoints;

/// <summary>
/// Estar en la pantalla de Destinos de otro equipo desde la tuya. Cada app hace lo suyo: este equipo
/// le pide al otro su foto y le manda órdenes; el otro las hace con su engine y las apunta en su
/// registro.
/// <list type="bullet">
/// <item><c>/agent/v1/…</c>: lo que este equipo deja hacer a los emparejados (solo TLS).</item>
/// <item><c>/api/peers/{id}/…</c>: la interfaz local, reenviado a <c>/agent/v1/…</c> de ese equipo.</item>
/// </list>
/// </summary>
internal static class PeerScreenEndpoints
{
    public static void MapPeerScreenEndpoints(this IEndpointRouteBuilder app, NetworkService network)
    {
        var engine = app.ServiceProvider.GetRequiredService<CopyEngine>();
        var snapshots = app.ServiceProvider.GetRequiredService<SnapshotBuilder>();
        var devices = app.ServiceProvider.GetRequiredService<DeviceCatalog>();
        var feed = app.ServiceProvider.GetRequiredService<EventFeed>();
        var relay = app.ServiceProvider.GetRequiredService<PeerRelay>();

        // ───── Para los otros equipos (solo TLS) ─────
        // La misma foto que pinta esta pantalla, sin los discos de otros equipos (salen en el suyo).
        app.MapGet("/agent/v1/snapshot", (HttpContext context) =>
            network.Authenticate(context) is null ? Results.Unauthorized() : Results.Ok(snapshots.Build(remote: false)));

        app.MapPost("/agent/v1/pause", (HttpContext context) =>
        {
            if (network.Authenticate(context) is not { } peer) return Results.Unauthorized();
            engine.Pause();
            feed.Note($"{peer.Name} puso todo en pausa", "warn");
            return Results.Ok();
        });

        app.MapPost("/agent/v1/resume", (HttpContext context) =>
        {
            if (network.Authenticate(context) is not { } peer) return Results.Unauthorized();
            engine.Resume();
            feed.Note($"{peer.Name} reanudó todo", "ok");
            return Results.Ok();
        });

        app.MapPost("/agent/v1/targets/{id:int}/{action}", (HttpContext context, int id, string action, PriorityRequest? body) =>
        {
            if (network.Authenticate(context) is not { } peer) return Results.Unauthorized();
            // Solo los destinos que maneja esta app: un disco de otro equipo se maneja en el suyo.
            if (engine.FindTarget(id) is not { } target || RemoteDeviceProvider.IsRemoteRoot(target.Root))
                return Results.NotFound(new { error = "Ese destino ya no está en ese equipo." });
            if (!TargetActions.Apply(target, action, body?.Delta))
                return Results.BadRequest(new { error = $"Acción desconocida: {action}" });
            var name = devices.DeviceOf(target.Root)?.Name ?? DeviceCatalog.DisplayName(target.Root);
            feed.Note($"{peer.Name} {TargetActions.Verb(action, body?.Delta)} {name}", action == "cancel" ? "warn" : "acc");
            return Results.Ok();
        });

        // ───── Para la interfaz local: lo mismo, en el equipo que se elija ─────
        app.MapMethods("/api/peers/{id:guid}/{**path}", [HttpMethods.Get, HttpMethods.Post], (Guid id, string path, HttpContext context) =>
            relay.ForwardAsync(id, context.Request.Method, path, context.Request.QueryString.Value,
                context.Request.Body, context.Request.ContentType, context.RequestAborted));
    }
}
