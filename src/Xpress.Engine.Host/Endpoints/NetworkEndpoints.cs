using Xpress.Engine.Host.Services.Network;

namespace Xpress.Engine.Host.Endpoints;

/// <summary>
/// La app en otros equipos: <c>/api/network…</c> para la interfaz local y <c>/agent/…</c> para los
/// otros equipos, solo por el puerto TLS. Nada más se sirve por ese puerto: la API local nunca sale
/// a la red, y <c>/agent</c> nunca se sirve por el puerto local.
/// </summary>
public static class NetworkEndpoints
{
    public static IEndpointRouteBuilder MapNetworkEndpoints(this IEndpointRouteBuilder app)
    {
        if (app is IApplicationBuilder pipeline)
            pipeline.Use((context, next) =>
            {
                var agent = context.Request.Path.StartsWithSegments("/agent");
                if (context.Request.IsHttps == agent) return next(context);
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            });

        var network = app.ServiceProvider.GetService<NetworkService>();
        if (network is null)
        {
            app.MapGet("/api/network", () => new NetworkStatus(false, null, null, [], []));
            return app;
        }

        var devices = app.ServiceProvider.GetRequiredService<DeviceCatalog>();
        app.ServiceProvider.GetRequiredService<IHostApplicationLifetime>().ApplicationStarted.Register(network.StartDiscovery);

        // ───── Para la interfaz local ─────
        app.MapGet("/api/network", () => network.Status());

        app.MapPost("/api/network/code", () =>
        {
            network.CreateCode();
            return network.Status();
        });

        app.MapPost("/api/network/probe", async (NetworkAddressRequest request, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Address)) return Results.BadRequest(new { error = "Escribe la IP del otro equipo." });
            try
            {
                await network.ProbeAsync(request.Address.Trim(), request.Port, ct);
                return Results.Ok(network.Status());
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException or UriFormatException)
            {
                return Results.BadRequest(new { error = Unreachable(request.Address, e) });
            }
        });

        app.MapPost("/api/network/pair", async (NetworkPairRequest request, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Address) || string.IsNullOrWhiteSpace(request.Code))
                return Results.BadRequest(new { error = "Falta la IP o el código." });
            try
            {
                await network.PairAsync(request.Address.Trim(), request.Port, request.Code, ct);
                devices.Invalidate();
                return Results.Ok(network.Status());
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException or UriFormatException)
            {
                return Results.BadRequest(new { error = e is InvalidOperationException ? e.Message : Unreachable(request.Address, e) });
            }
        });

        app.MapDelete("/api/network/peers/{id:guid}", async (Guid id, CancellationToken ct) =>
        {
            if (!await network.UnpairAsync(id, ct)) return Results.NotFound(new { error = "Ese equipo no está emparejado." });
            devices.Invalidate();
            return Results.Ok(network.Status());
        });

        // ───── Para los otros equipos (solo TLS) ─────
        app.MapGet("/agent/hello", () => new NetworkService.Hello("xpress-copy", network.Me.Id, network.Me.Name));

        app.MapPost("/agent/pair", (PairRequest request, HttpContext context) =>
        {
            var address = context.Connection.RemoteIpAddress is { } ip ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString() : "";
            var answer = network.AcceptPair(request, address);
            if (answer is null) return Results.Json(new { error = "Código incorrecto o caducado." }, statusCode: StatusCodes.Status403Forbidden);
            devices.Invalidate();
            return Results.Ok(answer);
        });

        app.MapGet("/agent/devices", (HttpContext context) =>
        {
            if (network.Authenticate(context) is null) return Results.Unauthorized();
            // Los de este equipo, nunca los que ve de otros (no se encadenan).
            return Results.Ok(devices.Cached()
                .Where(d => !d.Root.StartsWith("agent://", StringComparison.Ordinal))
                .Select(d => new RemoteDevice(d.Id, d.Name, d.Kind, d.TotalBytes, d.FreeBytes, d.Format, d.Model)));
        });

        app.MapDelete("/agent/pair", (HttpContext context) =>
        {
            if (network.Authenticate(context) is not { } peer) return Results.Unauthorized();
            network.Forget(peer);
            devices.Invalidate();
            return Results.Ok();
        });
        return app;
    }

    private static string Unreachable(string? address, Exception e) => e is TaskCanceledException
        ? $"{address} no responde. ¿Está la app abierta allí y el cortafuegos deja pasar el puerto 5200?"
        : $"No se pudo hablar con {address}: {e.Message}";
}
