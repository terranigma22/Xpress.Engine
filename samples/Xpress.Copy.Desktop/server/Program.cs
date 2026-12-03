using System.Text.Json;
using System.Text.Json.Serialization;
using Xpress.Copy;
using Xpress.Copy.Server;

// Proceso local que aloja el engine para la app de escritorio (Tauri). Solo escucha en 127.0.0.1.
//   xcopy-server [--port 5199]
var port = 5199;
for (var i = 0; i < args.Length - 1; i++)
    if (args[i] == "--port" && int.TryParse(args[i + 1], out var p)) port = p;

var builder = WebApplication.CreateSlimBuilder(args);
builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});
builder.Services.AddCors(o => o.AddDefaultPolicy(policy => policy
    .SetIsOriginAllowed(origin => origin.StartsWith("http://localhost", StringComparison.Ordinal)
        || origin.StartsWith("http://127.0.0.1", StringComparison.Ordinal)
        || origin.StartsWith("tauri://", StringComparison.Ordinal)
        || origin.StartsWith("http://tauri.localhost", StringComparison.Ordinal))
    .AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddSingleton(_ => CopyEngine.Create());
builder.Services.AddSingleton<EventFeed>();
builder.Services.AddSingleton<Settings>();
builder.Services.AddSingleton<AutoAttach>();

var app = builder.Build();
app.UseCors();
var engine = app.Services.GetRequiredService<CopyEngine>();
var feed = app.Services.GetRequiredService<EventFeed>();
await feed.StartAsync(engine);
var settings = app.Services.GetRequiredService<Settings>();
app.Services.GetRequiredService<AutoAttach>().Start(app.Lifetime.ApplicationStopping);
var jobs = new List<CopyJob>();
var startedAt = DateTime.Now;

Target? FindTarget(int id) => engine.Targets.FirstOrDefault(t => t.Id == id);

app.MapGet("/api/health", () => Results.Ok(new { ok = true }));

// Dispositivos detectados (esto es del cliente, no del engine).
app.MapGet("/api/devices", () => DeviceScanner.List(engine.Targets));

// Usar un dispositivo como destino a mano (los externos se activan solos; el del equipo, no).
app.MapPost("/api/targets", (AddTargetRequest request) =>
{
    var device = DeviceScanner.List(engine.Targets).FirstOrDefault(d => d.Root == request.Root);
    if (device is null || !Directory.Exists(device.Root))
        return Results.BadRequest(new { error = "Ese dispositivo no está disponible." });
    var target = AutoAttach.Activate(engine, settings, device.Root, DeviceScanner.LooksLikeMemory(device));
    return Results.Ok(new { id = target.Id });
});

app.MapGet("/api/settings", () => new { settings.Folder });
app.MapPost("/api/settings", (SettingsRequest request) =>
{
    var folder = request.Folder?.Trim() ?? "";
    if (folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        return Results.BadRequest(new { error = "Ese nombre de carpeta no es válido." });
    settings.Folder = folder;
    return Results.Ok();
});

app.MapPost("/api/targets/{id:int}/{action}", (int id, string action, PriorityRequest? body) =>
{
    var target = FindTarget(id);
    if (target is null) return Results.NotFound();
    switch (action)
    {
        case "pause": target.Pause(); break;
        case "resume": target.Resume(); break;
        case "cancel": target.Cancel(); break;
        case "priority": target.Priority += body?.Delta ?? 1; break;
        default: return Results.BadRequest(new { error = $"Acción desconocida: {action}" });
    }
    return Results.Ok();
});

app.MapPost("/api/pause-all", () => { foreach (var t in engine.Targets) t.Pause(); return Results.Ok(); });
app.MapPost("/api/resume-all", () => { foreach (var t in engine.Targets) t.Resume(); return Results.Ok(); });

// Tirar rutas: vuelve al instante; el engine recorre, encola y reparte.
app.MapPost("/api/copy", (CopyRequest request) =>
{
    var paths = request.Paths?.Where(p => !string.IsNullOrWhiteSpace(p)).ToList() ?? [];
    if (paths.Count == 0) return Results.BadRequest(new { error = "No hay nada que copiar." });
    var targets = request.TargetIds is { Length: > 0 } ids
        ? engine.Targets.Where(t => ids.Contains(t.Id)).ToList()
        : engine.Targets.Where(t => t.IsConnected).ToList();
    if (targets.Count == 0) return Results.BadRequest(new { error = "No hay destinos activos. Activa algún dispositivo." });
    var job = engine.Copy(paths, targets);
    lock (jobs) jobs.Add(job);
    feed.Note($"Tirado: {Describe(paths)} a {targets.Count} destino{(targets.Count == 1 ? "" : "s")}", "acc");
    return Results.Ok(new { jobId = job.Id });
});

// Foto del estado para pintar la interfaz.
app.MapGet("/api/snapshot", () =>
{
    var snapshot = engine.GetSnapshot();
    var targets = snapshot.Targets.Select(t => new
    {
        t.Id,
        t.Root,
        Name = DisplayName(t.Root),
        Mode = t.IsIsolated ? "isolated" : "shared",
        State = StateOf(t),
        t.IsPaused,
        t.IsConnected,
        t.Priority,
        t.BytesDone,
        t.BytesTotal,
        Percent = Math.Round(t.Percent, 1),
        t.FilesDone,
        t.FilesTotal,
        t.FilesFailed,
        t.FilesSkipped,
        t.FilesRecopied,
        Speed = Math.Round(t.BytesPerSecond),
        EtaSeconds = t.Eta is { } eta ? (int?)Math.Round(eta.TotalSeconds) : null,
        Now = t.Running.Select(r => new { Name = Path.GetFileName(r.Name), Percent = r.Length == 0 ? 100 : Math.Round(100.0 * r.BytesWritten / r.Length) }).ToList(),
    }).ToList();
    return new
    {
        targets,
        readers = snapshot.ActiveReaders.Select(DisplayName).ToList(),
        snapshot.SharedRamInUse,
        snapshot.SharedRamCapacity,
        // RAM del equipo: el total lo da el runtime; la disponible, el sondeo del engine.
        systemRamTotal = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
        systemRamAvailable = MemoryProbe.Default?.AvailableBytes(),
        sessionBytes = targets.Sum(t => t.BytesDone),
        sessionFiles = targets.Sum(t => t.FilesDone),
        startedAt,
    };
});

app.MapGet("/api/events", (long? after) => feed.Since(after ?? 0));

app.Lifetime.ApplicationStopping.Register(() => engine.DisposeAsync().AsTask().GetAwaiter().GetResult());
Console.WriteLine($"xcopy-server escuchando en http://127.0.0.1:{port}");
await app.RunAsync();
return;

static string StateOf(TargetSnapshot t)
{
    if (!t.IsConnected) return "off";
    if (t.IsPaused) return "paused";
    if (t.Running.Count > 0) return "copy";
    if (t.FilesTotal > t.FilesDone) return "queued";
    if (t.FilesTotal + t.FilesSkipped + t.FilesFailed > 0) return "done";
    return "idle";
}

static string DisplayName(string root)
{
    var trimmed = Path.TrimEndingDirectorySeparator(root);
    var name = Path.GetFileName(trimmed);
    var parent = Path.GetFileName(Path.GetDirectoryName(trimmed) ?? "");
    if (name.Length == 0) return root;
    return parent is "" or "Volumes" ? name : $"{parent} · {name}";
}

static string Describe(List<string> paths) =>
    paths.Count == 1 ? Path.GetFileName(Path.TrimEndingDirectorySeparator(paths[0])) : $"{paths.Count} elementos";

internal sealed record AddTargetRequest(string Root);
internal sealed record SettingsRequest(string? Folder);
internal sealed record CopyRequest(string[]? Paths, int[]? TargetIds);
internal sealed record PriorityRequest(int Delta);
