using Xpress.Engine.Desktop.Telegram;

// Proceso local de la demo que publica en Telegram cómo va la copia. No forma parte del motor:
// lee la foto del estado por /api/snapshot y no toca ni la copia ni sus ficheros.
//   xpress-copy-telegram [--port 5201] [--engine http://127.0.0.1:5199/] [--data-dir ruta] [--parent pid]
var options = TelegramHostOptions.Parse(args);

var app = TelegramHost.Create(options);
if (options.ParentId is { } parentId) app.WatchParent(parentId);

await app.StartAsync();
Console.WriteLine($"xpress-copy-telegram escuchando en http://127.0.0.1:{options.Port} (motor: {options.EngineBase})");
await app.WaitForShutdownAsync();
