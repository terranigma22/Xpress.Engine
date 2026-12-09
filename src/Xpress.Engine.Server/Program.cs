using System.Net;
using System.Net.Sockets;
using Xpress.Engine.Host.Endpoints;
using Xpress.Engine.Host.Hosting;
using Xpress.Engine.Host.Services.Live;
using Xpress.Engine.Host.Services.Network;
using Xpress.Engine.Server;

// Proceso local que aloja el engine para interfaces no .NET (la app de Tauri). La API escucha solo en
// 127.0.0.1; para la app en otros equipos se abre además un puerto TLS que solo sirve /agent/….
// La página en vivo para los clientes (solo lectura) tiene su propio puerto, y solo se abre si el usuario la enciende.
//   xpress-engine-server [--port 5199] [--parent pid] [--pipe [nombre]] [--agent-port 5200] [--live-port 5202] [--no-network]
var options = ServerOptions.Parse(args);

// Si el puerto de red está ocupado (otra copia de la app), se arranca sin red: la copia local sigue.
var network = options.AgentPort is { } agentPort && PortFree(agentPort) ? new XpressNetworkOptions { AgentPort = agentPort } : null;

var builder = WebApplication.CreateSlimBuilder(args);
builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.Listen(IPAddress.Loopback, options.Port);
    if (network is not null) kestrel.ListenForPeers(network);
});
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddXpressEngine(o =>
{
    o.EngineServices = DemoMode.Services();
    o.Network = network;
    o.Live = options.LivePort is { } livePort ? new XpressLiveOptions { Port = livePort } : null;
    // Telegram solo sale a internet si el usuario lo enciende con su bot y su canal.
    o.Telegram = new Xpress.Engine.Host.Services.Telegram.XpressTelegramOptions();
});

var app = builder.Build();
app.UseCors();
await app.StartEngineAsync();
app.MapXpressEngine();

if (options.PipeName is { } pipeName) app.StartShellPipe(pipeName);
app.StopEngineOnShutdown();
if (options.ParentId is { } parentId) app.WatchParent(parentId);

Console.WriteLine($"xpress-engine-server escuchando en http://127.0.0.1:{options.Port}"
    + (network is null ? " (sin red)" : $" y en el puerto {network.AgentPort} para otros equipos"));
await app.RunAsync();

static bool PortFree(int port)
{
    try
    {
        var probe = new TcpListener(IPAddress.Any, port);
        probe.Start();
        probe.Stop();
        return true;
    }
    catch (SocketException)
    {
        return false;
    }
}
