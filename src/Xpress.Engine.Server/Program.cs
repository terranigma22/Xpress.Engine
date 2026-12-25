using Xpress.Engine.Server;
using Xpress.Engine.Server.Shared;
using Xpress.Engine.Server.Shared.Errors;

// El proceso que lleva el motor para una interfaz: la API solo se oye en este equipo.
//   xpress-engine-server [--port 5199] [--data carpeta] [--parent pid] [--pipe [nombre]] [--ffmpeg carpeta] [--ntfs-tables]
//   Con XPRESS_ENGINE_KEY en el entorno, solo contesta a quien trae esa clave.
var options = ServerOptions.Parse(args);
var app = ServerApp.Build(options);
if (options.ParentId is { } parent)
{
    app.StopWithParent(parent);
}

app.ExitForSure();
var texts = app.Services.GetRequiredService<ServerTexts>();
app.Lifetime.ApplicationStarted.Register(() => Console.WriteLine(texts.Text("ConsoleListening", options.Port)));
await app.RunAsync();
