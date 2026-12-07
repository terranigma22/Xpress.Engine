using Xpress.Engine.Server.Endpoints;
using Xpress.Engine.Server.Hosting;

// Proceso local que aloja el engine para la app de escritorio (Tauri). Solo escucha en 127.0.0.1.
//   xpress-engine-server [--port 5199] [--parent pid] [--pipe [nombre]]
var options = ServerOptions.Parse(args);
// Lo que se valida sin engine (estructura, nombres de preset) sigue la cultura del hilo: español.
ServerCulture.Apply();

var builder = WebApplication.CreateSlimBuilder(args);
builder.WebHost.UseUrls($"http://127.0.0.1:{options.Port}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddXpressServer();

var app = builder.Build();
app.UseCors();
await app.StartEngineAsync();

app.MapHealthEndpoints();
app.MapSnapshotEndpoints();
app.MapSettingsEndpoints();
app.MapDevicesEndpoints();
app.MapTargetsEndpoints();
app.MapExplorerEndpoints();
app.MapWorkEndpoints();
app.MapReadersEndpoints();
app.MapCopyEndpoints();
app.MapRemoveEndpoints();
app.MapTodayEndpoints();
app.MapSessionsEndpoints();

if (options.PipeName is { } pipeName) app.StartShellPipe(pipeName);
app.StopEngineOnShutdown();
if (options.ParentId is { } parentId) app.WatchParent(parentId);

Console.WriteLine($"xpress-engine-server escuchando en http://127.0.0.1:{options.Port}");
await app.RunAsync();
