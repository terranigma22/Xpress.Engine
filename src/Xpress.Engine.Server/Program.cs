using Xpress.Engine.Host.Endpoints;
using Xpress.Engine.Host.Hosting;
using Xpress.Engine.Server;

// Proceso local que aloja el engine para interfaces no .NET (la app de Tauri). Solo escucha en 127.0.0.1.
//   xpress-engine-server [--port 5199] [--parent pid] [--pipe [nombre]]
var options = ServerOptions.Parse(args);

var builder = WebApplication.CreateSlimBuilder(args);
builder.WebHost.UseUrls($"http://127.0.0.1:{options.Port}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddXpressEngine(o => o.EngineServices = DemoMode.Services());

var app = builder.Build();
app.UseCors();
await app.StartEngineAsync();
app.MapXpressEngine();

if (options.PipeName is { } pipeName) app.StartShellPipe(pipeName);
app.StopEngineOnShutdown();
if (options.ParentId is { } parentId) app.WatchParent(parentId);

Console.WriteLine($"xpress-engine-server escuchando en http://127.0.0.1:{options.Port}");
await app.RunAsync();
