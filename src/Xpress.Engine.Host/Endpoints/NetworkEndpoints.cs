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
            // Los de este equipo que se enseñan: nunca los ocultos aquí, ni los que ve de otros (no se encadenan).
            return Results.Ok(devices.Cached()
                .Where(d => d.Visible && !d.Id.StartsWith("agent:", StringComparison.Ordinal))
                .Select(d => new RemoteDevice(d.Id, d.Name, d.Kind, d.TotalBytes, d.FreeBytes, d.Format, d.Model)));
        });

        app.MapDelete("/agent/pair", (HttpContext context) =>
        {
            if (network.Authenticate(context) is not { } peer) return Results.Unauthorized();
            network.Forget(peer);
            devices.Invalidate();
            return Results.Ok();
        });

        MapAgentFiles(app, network, app.ServiceProvider.GetRequiredService<AgentFiles>());
        app.MapPeerScreenEndpoints(network);
        return app;
    }

    /// <summary>
    /// Copiar desde otro equipo a un disco de este: lo que el engine de allí le pide a su driver,
    /// hecho aquí con el driver de carpetas. Solo para equipos emparejados y discos que se enseñan.
    /// </summary>
    private static void MapAgentFiles(IEndpointRouteBuilder app, NetworkService network, AgentFiles files)
    {
        // Equipo emparejado y disco que este equipo enseña; si no, la respuesta que toca.
        (Peer? Peer, FileSystemTargetDriver? Driver, IResult? Refused) Check(HttpContext context, string? device)
        {
            if (network.Authenticate(context) is not { } peer) return (null, null, Results.Unauthorized());
            if (files.Driver(device) is not { } driver) return (peer, null, Results.NotFound(new { error = "Ese disco ya no está en este equipo." }));
            return (peer, driver, null);
        }
        static IResult Failed(Exception e) => Results.Json(new { error = e.Message }, statusCode: StatusCodes.Status409Conflict);
        static IResult BadPath() => Results.BadRequest(new { error = "Ruta no válida." });

        app.MapGet("/agent/fs/state", (HttpContext context, string? device) =>
        {
            if (network.Authenticate(context) is null) return Results.Unauthorized();
            var driver = files.Driver(device);
            return Results.Ok(driver is null
                ? new AgentDeviceState(false, false, null)
                : new AgentDeviceState(driver.RootExists(), driver.Responds(), driver.FreeSpace()));
        });

        app.MapPost("/agent/fs/stat", (HttpContext context, string? device, string[] paths) =>
        {
            var (_, driver, refused) = Check(context, device);
            if (refused is not null) return refused;
            if (!paths.All(AgentFiles.SafePath)) return BadPath();
            try { return Results.Ok(driver!.Stat(paths)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Failed(e); }
        });

        app.MapPost("/agent/fs/parts", (HttpContext context, string? device, AgentPartRequest request) =>
        {
            var (peer, driver, refused) = Check(context, device);
            if (refused is not null) return refused;
            if (!AgentFiles.SafePath(request.Path)) return BadPath();
            try { return Results.Ok(files.Open(peer!, device!, driver!, request)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Failed(e); }
        });

        app.MapPut("/agent/fs/write", async (HttpContext context, string? device, Guid part, long offset) =>
        {
            if (network.Authenticate(context) is not { } peer) return Results.Unauthorized();
            if (files.Part(peer.Id, part) is not { } open) return Results.NotFound(new { error = "Ese fichero ya no se está escribiendo." });
            // Un trozo entero en memoria (el engine los manda de unos MB): sin el límite de 30 MB de Kestrel.
            if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = null;
            using var buffer = new MemoryStream();
            await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);
            try
            {
                await open.WriteAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), offset, context.RequestAborted);
                files.Wrote(peer.Id, part, buffer.Length);
                return Results.Ok(true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Failed(e); }
        });

        app.MapPost("/agent/fs/complete", async (HttpContext context, string? device, Guid part) =>
        {
            if (network.Authenticate(context) is not { } peer) return Results.Unauthorized();
            if (files.Close(peer.Id, part) is not (var open, var closedDevice)) return Results.NotFound(new { error = "Ese fichero ya no se está escribiendo." });
            try
            {
                await open.CompleteAsync(context.RequestAborted);
                files.Completed(peer.Id, closedDevice);
                return Results.Ok(true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await open.AbortAsync();
                return Failed(e);
            }
        });

        app.MapPost("/agent/fs/abort", async (HttpContext context, string? device, Guid part) =>
        {
            if (network.Authenticate(context) is not { } peer) return Results.Unauthorized();
            return Results.Ok(files.Close(peer.Id, part) is not (var open, _) || await open.AbortAsync());
        });

        app.MapPost("/agent/fs/delete-part", (HttpContext context, string? device, [Microsoft.AspNetCore.Mvc.FromBody] string path) =>
        {
            var (_, driver, refused) = Check(context, device);
            if (refused is not null) return refused;
            return AgentFiles.SafePath(path) ? Results.Ok(driver!.DeletePart(path)) : BadPath();
        });

        // ───── Explorador: mirar, carpeta nueva, renombrar y borrar ─────
        static bool SafeOrRoot(string? path) => string.IsNullOrEmpty(path) || AgentFiles.SafePath(path);

        app.MapGet("/agent/fs/list", (HttpContext context, string? device, string? path, bool? recursive, bool? hidden) =>
        {
            var (_, driver, refused) = Check(context, device);
            if (refused is not null) return refused;
            if (!SafeOrRoot(path)) return BadPath();
            try { return Results.Ok(new AgentListing(driver!.List(path ?? "", recursive == true, hidden == true))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Failed(e); }
        });

        app.MapGet("/agent/fs/entry", (HttpContext context, string? device, string? path) =>
        {
            var (_, driver, refused) = Check(context, device);
            if (refused is not null) return refused;
            if (!SafeOrRoot(path)) return BadPath();
            try { return Results.Ok(new AgentFound(driver!.Entry(path ?? ""))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Failed(e); }
        });

        app.MapGet("/agent/fs/space", (HttpContext context, string? device) =>
        {
            var (_, driver, refused) = Check(context, device);
            return refused ?? Results.Ok(driver!.Space() is var (free, total) ? new AgentSpace(free, total) : null);
        });

        app.MapPost("/agent/fs/folder", (HttpContext context, string? device, [Microsoft.AspNetCore.Mvc.FromBody] string path) =>
        {
            var (_, driver, refused) = Check(context, device);
            if (refused is not null) return refused;
            if (!AgentFiles.SafePath(path)) return BadPath();
            try { driver!.CreateFolder(path); return Results.Ok(true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Failed(e); }
        });

        app.MapPost("/agent/fs/move", (HttpContext context, string? device, AgentMove request) =>
        {
            var (_, driver, refused) = Check(context, device);
            if (refused is not null) return refused;
            if (!AgentFiles.SafePath(request.From) || !AgentFiles.SafePath(request.To)) return BadPath();
            try { driver!.Move(request.From, request.To); return Results.Ok(true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Failed(e); }
        });

        app.MapPost("/agent/fs/delete", (HttpContext context, string? device, [Microsoft.AspNetCore.Mvc.FromBody] string path) =>
        {
            var (_, driver, refused) = Check(context, device);
            if (refused is not null) return refused;
            if (!AgentFiles.SafePath(path)) return BadPath();
            try { driver!.Delete(path); return Results.Ok(true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Failed(e); }
        });

        app.MapGet("/agent/fs/marker", (HttpContext context, string? device) =>
        {
            var (_, driver, refused) = Check(context, device);
            return refused ?? Results.Ok(driver!.ReadMarker());
        });

        app.MapPut("/agent/fs/marker", (HttpContext context, string? device, [Microsoft.AspNetCore.Mvc.FromBody] Guid session) =>
        {
            var (_, driver, refused) = Check(context, device);
            if (refused is not null) return refused;
            try { driver!.WriteMarker(session); return Results.Ok(true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Failed(e); }
        });

        app.MapDelete("/agent/fs/marker", (HttpContext context, string? device) =>
        {
            var (_, driver, refused) = Check(context, device);
            if (refused is not null) return refused;
            try { driver!.DeleteMarker(); return Results.Ok(true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Failed(e); }
        });
    }

    private static string Unreachable(string? address, Exception e) => e is TaskCanceledException
        ? $"{address} no responde. ¿Está la app abierta allí y el cortafuegos deja pasar el puerto 5200?"
        : $"No se pudo hablar con {address}: {e.Message}";
}
