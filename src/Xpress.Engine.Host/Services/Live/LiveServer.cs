using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

namespace Xpress.Engine.Host.Services.Live;

/// <summary>Cómo está la página en vivo, para la interfaz local.</summary>
/// <param name="Available">Este host puede abrirla (tiene <see cref="XpressLiveOptions"/>).</param>
/// <param name="Running">Escuchando ahora.</param>
/// <param name="Addresses">Las IPv4 de este equipo en la red: la URL es <c>http://ip:puerto/</c>.</param>
/// <param name="Error">Por qué no se pudo abrir (puerto ocupado…), o null.</param>
public sealed record LiveStatus(bool Available, bool Enabled, bool ShowFiles, bool Running, int Port, IReadOnlyList<string> Addresses, string? Error);

/// <summary>
/// La página en vivo: un servidor aparte (su propio Kestrel y su puerto) que solo sabe servir la
/// página y su estado. Nada de la API local (<c>/api</c>) ni de la de otros equipos (<c>/agent</c>)
/// existe en él: no hay manera de llegar a ellas por este puerto. Se abre al encenderla y se cierra
/// al apagarla; apagada, el puerto no escucha.
/// </summary>
public sealed class LiveServer(XpressLiveOptions options, Settings settings, SnapshotBuilder snapshots, DeviceCatalog devices) : IHostedService, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WebApplication? _app;
    private int _port;
    private string? _error;

    /// <summary>El puerto en que escucha (el real si se pidió 0), o el configurado si está cerrada.</summary>
    public int Port => _app is null ? options.Port : _port;

    public LiveStatus Status()
    {
        var (enabled, showFiles) = settings.Live();
        return new LiveStatus(true, enabled, showFiles, _app is not null, Port, Network.XpressNetworkOptions.LocalAddresses(), _error);
    }

    /// <summary>
    /// La dirección para abrirla en este equipo: la de la red, la misma que ven los clientes (así se
    /// comprueba que llega), o la local si no hay red. Null si está cerrada.
    /// </summary>
    public string? LocalUrl()
    {
        if (_app is null) return null;
        var ip = Network.XpressNetworkOptions.LocalAddresses().OrderBy(Rank).FirstOrDefault() ?? "127.0.0.1";
        return $"http://{ip}:{_port}/";
    }

    // La de casa o la oficina antes que las demás, y la que el sistema se pone sin red (169.254) al final.
    private static int Rank(string ip) =>
        ip.StartsWith("192.168.", StringComparison.Ordinal) ? 0 : ip.StartsWith("10.", StringComparison.Ordinal) ? 1
        : ip.StartsWith("169.254.", StringComparison.Ordinal) ? 3 : 2;

    /// <summary>Abre o cierra el servidor según los ajustes.</summary>
    public async Task ApplyAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (settings.Live().Enabled)
            {
                if (_app is null) await OpenAsync(ct);
            }
            else
            {
                _error = null;
                await CloseAsync();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task OpenAsync(CancellationToken ct)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ApplicationName = typeof(LiveServer).Assembly.GetName().Name });
        builder.WebHost.ConfigureKestrel(k => k.Listen(options.Address, options.Port));
        builder.Logging.ClearProviders();
        var app = builder.Build();

        app.Use((context, next) =>
        {
            var headers = context.Response.Headers;
            headers.CacheControl = "no-store";
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            headers.ContentSecurityPolicy = "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src data:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
            return next(context);
        });
        app.MapGet("/", () => Results.Text(Page.Value, "text/html; charset=utf-8"));
        app.MapGet("/state", () => Results.Json(LiveStates.Build(snapshots, devices, settings.Live().ShowFiles), JsonOptions));

        try
        {
            await app.StartAsync(ct);
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or InvalidOperationException)
        {
            await app.DisposeAsync();
            _error = $"No se pudo abrir el puerto {options.Port}: {e.Message}";
            return;
        }
        _port = new Uri(app.Urls.First()).Port;
        _app = app;
        _error = null;
    }

    private async Task CloseAsync()
    {
        if (_app is not { } app) return;
        _app = null;
        await app.StopAsync();
        await app.DisposeAsync();
    }

    // Encendida la vez anterior: se abre con el host. Un puerto ocupado queda en Error; la copia sigue.
    Task IHostedService.StartAsync(CancellationToken ct) => ApplyAsync(ct);

    async Task IHostedService.StopAsync(CancellationToken ct) => await DisposeAsync();

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try { await CloseAsync(); }
        finally { _gate.Release(); }
    }

    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    // La página va dentro del ensamblado, como la documentación.
    private static readonly Lazy<string> Page = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("live/index.html")
            ?? throw new InvalidOperationException("Falta la página en vivo en el ensamblado.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });
}
