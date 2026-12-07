using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xpress.Engine.Copy;
using Xpress.Engine.Server;

// Proceso local que aloja el engine para la app de escritorio (Tauri). Solo escucha en 127.0.0.1.
//   xpress-engine-server [--port 5199] [--pipe [nombre]]
// --pipe: escucha tareas de copia de la shell por un named pipe (ver docs/pipe.md).
var port = 5199;
int? parent = null;
string? pipeName = null;
for (var i = 0; i < args.Length; i++)
{
    if (args[i] != "--pipe") continue;
    pipeName = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)
        ? args[i + 1]
        : OperatingSystem.IsWindows()
            ? "Xpress.Engine"
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".xpress", "engine.pipe");
}
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--port" && int.TryParse(args[i + 1], out var p)) port = p;
    if (args[i] == "--parent" && int.TryParse(args[i + 1], out var pp)) parent = pp;
}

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
// La copia sin terminar de la vez anterior (apagón, cierre) se aparta antes de que el engine
// empiece su propio diario: el operador decide si continuarla, guardarla o descartarla.
var sessions = new Sessions(Settings.DataDir);
sessions.TakePrevious();
// El engine anota cada fichero copiado o fallido en su historial del día (historial/aaaa-mm-dd.jsonl).
var historyDir = Path.Combine(Settings.DataDir, "historial");
builder.Services.AddSingleton(_ => Settings.Load());
builder.Services.AddSingleton(sp =>
{
    var settings = sp.GetRequiredService<Settings>();
    return CopyEngine.Create(new EngineOptions
    {
        JournalPath = sessions.JournalPath,
        HistoryDir = historyDir,
        // El nivel de memoria lo resuelve el engine para la RAM del equipo; Avanzado usa los
        // valores explícitos. El techo se fija al crear el engine: cambiarlo requiere reiniciar.
        Preset = MemoryPresets.Parse(settings.MemoryPreset),
        SharedRam = settings.SharedRamBytes(),
        MemoryMode = Settings.ToMemoryMode(settings.MemoryMode),
    });
});
builder.Services.AddSingleton(new EventFeed { LogDir = Path.Combine(Settings.DataDir, "registro") });
builder.Services.AddSingleton<AutoAttach>();

var app = builder.Build();
app.UseCors();
var engine = app.Services.GetRequiredService<CopyEngine>();

// Modo demo (para pruebas, nunca se activa solo): XPRESS_DEMO_MBPS=15 limita la escritura de cada destino a 15 MB/s para
// poder ver con calma lo que pasa (cambiar lector, pausas…). Usa el gancho interno de los tests.
if (double.TryParse(Environment.GetEnvironmentVariable("XPRESS_DEMO_MBPS"),
        System.Globalization.CultureInfo.InvariantCulture, out var demoMbps) && demoMbps > 0)
{
    typeof(CopyEngine).GetProperty("TestBeforeWrite", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .SetValue(engine, (Func<Target, int, Task>)((_, bytes) => Task.Delay(TimeSpan.FromSeconds(bytes / (demoMbps * 1024 * 1024)))));
    Console.WriteLine($"Modo demo: escritura limitada a {demoMbps} MB/s por destino");
}
// XPRESS_DEMO_READ_MBPS=20: cada lectura del origen va a 20 MB/s (un disco lento), para ver ayudantes y trabajadores.
if (double.TryParse(Environment.GetEnvironmentVariable("XPRESS_DEMO_READ_MBPS"),
        System.Globalization.CultureInfo.InvariantCulture, out var demoRead) && demoRead > 0)
{
    typeof(CopyEngine).GetProperty("TestBeforeRead", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .SetValue(engine, (Func<string, int, Task>)((_, bytes) => Task.Delay(TimeSpan.FromSeconds(bytes / (demoRead * 1024 * 1024)))));
    Console.WriteLine($"Modo demo: cada lectura limitada a {demoRead} MB/s");
}
var feed = app.Services.GetRequiredService<EventFeed>();
await feed.StartAsync(engine);
var settings = app.Services.GetRequiredService<Settings>();
settings.ApplyTo(engine);
app.Services.GetRequiredService<AutoAttach>().Start(app.Lifetime.ApplicationStopping);
var jobs = new List<CopyJob>();
var startedAt = DateTime.Now;

Target? FindTarget(int id) => engine.Targets.FirstOrDefault(t => t.Id == id);

// Lleva a los destinos activos la profundidad de indexado que toca (por categoría o por dispositivo).
void ApplyIndexDepths() => IndexDepths.ApplyAll(engine, settings);

// Los datos de los dispositivos (formato, libre) se refrescan como mucho cada 1,5 s.
IReadOnlyList<Device> cachedDevices = [];
var devicesAt = DateTime.MinValue;
IReadOnlyList<Device> Devices()
{
    if (DateTime.UtcNow - devicesAt > TimeSpan.FromSeconds(1.5))
    {
        cachedDevices = DeviceScanner.List(engine.Targets, settings);
        devicesAt = DateTime.UtcNow;
    }
    return cachedDevices;
}

string ReaderName(string root) => DeviceOf(root) is { IsSystem: false } d ? d.Name : root is "/" or "" ? "Disco del sistema" : DisplayName(root);

Device? DeviceOf(string root) => Devices()
    .Where(d => (Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar)
        .StartsWith(Path.TrimEndingDirectorySeparator(d.Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
    .OrderByDescending(d => d.Root.Length)
    .FirstOrDefault();


// Memoria real del proceso (lo que ve el sistema), no la contabilidad del presupuesto del engine.
static (long WorkingSet, long PrivateBytes, long GcHeap, long Committed) ProcessMemory()
{
    using var process = System.Diagnostics.Process.GetCurrentProcess();
    return (process.WorkingSet64, process.PrivateMemorySize64,
        GC.GetTotalMemory(forceFullCollection: false), GC.GetGCMemoryInfo().TotalCommittedBytes);
}

const int MaxPriority = 5;

app.MapGet("/api/health", () =>
{
    var snapshot = engine.GetSnapshot();
    var health = snapshot.Health;
    var memory = ProcessMemory();
    return Results.Ok(new
    {
        // Degradado: el engine sigue vivo, pero algún servicio de fondo está reintentando.
        ok = health is null || health.State != EngineHealth.Degraded,
        engine = health is null ? null : new
        {
            state = health.State.ToString(),
            health.Component,
            health.Reason,
            health.Faults,
        },
        // La cifra del engine es contabilidad; la del proceso es la real.
        memory = new
        {
            mode = engine.MemoryMode == MemoryMode.Bounded ? "bounded" : "throughput",
            sharedRamInUse = snapshot.SharedRamInUse,
            sharedRamCapacity = snapshot.SharedRamCapacity,
            sharedRamRetained = snapshot.SharedRamRetained,
            sharedRamAuto = settings.SharedRamMb == 0,
            process = new
            {
                workingSet = memory.WorkingSet,
                privateBytes = memory.PrivateBytes,
                gcHeap = memory.GcHeap,
                committed = memory.Committed,
            },
        },
    });
});

// Dispositivos detectados (esto es del cliente, no del engine).
app.MapGet("/api/devices", () => DeviceScanner.List(engine.Targets, settings));

// Cambiar el tipo de un dispositivo a mano (null: el detectado). La estructura cambia ya; la
// lectura y la escritura, al volver a conectarlo (el destino activo no se toca a mitad de copia).
app.MapPost("/api/devices/kind", (DeviceKindRequest request) =>
{
    if (request.Kind is not null && !DeviceScanner.Kinds.Contains(request.Kind))
        return Results.BadRequest(new { error = $"Tipo desconocido: {request.Kind}" });
    var device = DeviceScanner.List(engine.Targets, settings).FirstOrDefault(d => d.Id == request.Id);
    if (device is null) return Results.BadRequest(new { error = "Ese dispositivo no está disponible." });
    settings.SetKind(device.Id, request.Kind == device.DetectedKind ? null : request.Kind);
    devicesAt = DateTime.MinValue;
    // Lo que copie desde ahora se anota en el historial con su tipo nuevo.
    var kind = request.Kind ?? device.DetectedKind;
    foreach (var t in engine.Targets.Where(t => Path.GetFullPath(t.Root) == Path.GetFullPath(device.Root)))
        t.Labels = new Dictionary<string, string>(t.Labels) { ["kind"] = kind };
    feed.Note($"{device.Name}: tipo cambiado a mano; la lectura y la escritura se aplican al volver a conectarlo", "acc");
    ApplyIndexDepths();
    return Results.Ok(DeviceScanner.List(engine.Targets, settings));
});

// Mostrar u ocultar dispositivos (como «Ocultar» del Copier). Uno visible se activa como destino;
// uno oculto no sale en Destinos (salvo con trabajo en curso) ni recibe las tiradas «a todos».
app.MapPost("/api/devices/visible", (DeviceVisibleRequest request) =>
{
    var all = DeviceScanner.List(engine.Targets, settings);
    var chosen = all.Where(d => request.Ids?.Contains(d.Id) == true).ToList();
    if (chosen.Count == 0) return Results.BadRequest(new { error = "Ese dispositivo no está disponible." });
    settings.SetVisible(chosen.Select(d => (d.Id, d.IsSystem)), request.Visible);
    devicesAt = DateTime.MinValue;
    if (request.Visible)
        foreach (var d in chosen.Where(d => d.TargetId is null && Directory.Exists(d.Root)))
        {
            try { AutoAttach.Activate(engine, settings, d with { Visible = true }); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { feed.Note($"{d.Name}: no se puede usar como destino ({e.Message})", "bad"); }
        }
    return Results.Ok(DeviceScanner.List(engine.Targets, settings));
});

// Dejar o no borrar desde el explorador en un dispositivo (por defecto sí, salvo en el del equipo).
app.MapPost("/api/devices/delete-allowed", (DeviceDeleteRequest request) =>
{
    var chosen = DeviceScanner.List(engine.Targets, settings).Where(d => request.Ids?.Contains(d.Id) == true).ToList();
    if (chosen.Count == 0) return Results.BadRequest(new { error = "Ese dispositivo no está disponible." });
    settings.SetCanDelete(chosen.Select(d => (d.Id, d.IsSystem)), request.Allowed);
    devicesAt = DateTime.MinValue;
    return Results.Ok(DeviceScanner.List(engine.Targets, settings));
});

// Profundidad de indexado del explorador por dispositivo. null: la de su categoría.
app.MapPost("/api/devices/index", (DeviceIndexRequest request) =>
{
    if (request.Depth is not null && !Settings.IndexModes.Contains(request.Depth))
        return Results.BadRequest(new { error = $"Modo de indexado desconocido: {request.Depth}" });
    var chosen = DeviceScanner.List(engine.Targets, settings).Where(d => request.Ids?.Contains(d.Id) == true).ToList();
    if (chosen.Count == 0) return Results.BadRequest(new { error = "Ese dispositivo no está disponible." });
    settings.SetIndexDepth(chosen.Select(d => (d.Id, d.Kind)), request.Depth);
    ApplyIndexDepths();
    devicesAt = DateTime.MinValue;
    return Results.Ok(DeviceScanner.List(engine.Targets, settings));
});

// ¿Sale en Destinos y recibe lo que se tira «a todos»? Sin dispositivo conocido, sí.
var lastNames = new Dictionary<int, string>();
// Borrados en curso por destino (uno a la vez en cada uno) y los que siguen en segundo plano.
var deletes = new System.Collections.Concurrent.ConcurrentDictionary<int, DeleteJob>();
var deleteTasks = new List<Task>();
bool IsVisible(Target t) => DeviceOf(t.Root)?.Visible ?? true;

// Usar un dispositivo como destino a mano (los externos se activan solos; el del equipo, no).
app.MapPost("/api/targets", (AddTargetRequest request) =>
{
    var device = DeviceScanner.List(engine.Targets, settings).FirstOrDefault(d => d.Root == request.Root);
    if (device is null || !Directory.Exists(device.Root))
        return Results.BadRequest(new { error = "Ese dispositivo no está disponible." });
    var target = AutoAttach.Activate(engine, settings, device);
    return Results.Ok(new { id = target.Id });
});

app.MapGet("/api/settings", () => settings.View(engine));
// Cambia solo lo que venga; se guarda en disco al momento.
app.MapPost("/api/settings", (SettingsRequest request) =>
{
    var error = settings.Apply(request);
    settings.ApplyTo(engine);
    ApplyIndexDepths();
    devicesAt = DateTime.MinValue;   // que la próxima lectura de dispositivos ya vea la profundidad nueva
    return error is null ? Results.Ok(settings.View(engine)) : Results.BadRequest(new { error });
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
        case "retry": target.RetryFailed(); break;   // «Copiar ficheros con errores», como el Copier
        // Más prioridad: su lector lo atiende antes. De 0 a 5; «unpriority» la quita.
        case "priority": target.Priority = Math.Clamp(target.Priority + (body?.Delta ?? 1), 0, MaxPriority); break;
        case "unpriority": target.Priority = 0; break;
        case "open":
            // Abrir en el Finder / Explorador (cosa del cliente, no del engine): la raíz, una carpeta o
            // el fichero señalado dentro de su carpeta.
            if (!Directory.Exists(target.Root)) return Results.BadRequest(new { error = "La carpeta del dispositivo no está disponible." });
            if (InsideTarget(target, body?.Path) is not { } where) return Results.BadRequest(new { error = "Ruta no válida." });
            Reveal(where);
            break;
        case "launch":
            // Abrir un fichero del destino con su aplicación (reproducir un vídeo, ver una foto…).
            if (InsideTarget(target, body?.Path) is not { } file || !File.Exists(file)) return Results.BadRequest(new { error = "El fichero ya no existe." });
            Launch(file);
            break;
        default: return Results.BadRequest(new { error = $"Acción desconocida: {action}" });
    }
    return Results.Ok();
});

// Explorador interno: la carpeta con el estado de cada fichero, y carpeta nueva, renombrar y borrar.
// El engine se niega a tocar lo que se está copiando, la raíz del dispositivo o algo fuera de él.
// Carpetas que el explorador está mirando: se vigilan con el sistema para volver a leerlas solo si
// cambian. Se dejan de vigilar cuando nadie las pide en 30 s.
var watches = new Dictionary<string, (FolderWatch Watch, DateTime Seen)>();
var watchesSync = new Lock();
FolderWatch? WatchOf(Target t, string path, bool create)
{
    var key = $"{t.Id}|{path}";
    lock (watchesSync)
    {
        foreach (var old in watches.Where(w => DateTime.UtcNow - w.Value.Seen > TimeSpan.FromSeconds(30)).ToList())
        {
            old.Value.Watch.Dispose();
            watches.Remove(old.Key);
        }
        if (watches.TryGetValue(key, out var found))
        {
            watches[key] = (found.Watch, DateTime.UtcNow);
            return found.Watch;
        }
        if (!create) return null;
        try
        {
            var watch = t.Watch(path);
            watches[key] = (watch, DateTime.UtcNow);
            return watch;
        }
        catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

app.MapGet("/api/targets/{id:int}/browse", (int id, string? path) =>
    Explore(id, t =>
    {
        // La versión se lee antes de leer la carpeta: lo que cambie mientras tanto se verá en la siguiente.
        var watch = WatchOf(t, path ?? "", create: true);
        var version = watch?.Version ?? -1;
        var listing = t.Browse(path ?? "");
        return Results.Ok(new
        {
            Version = version,
            Watching = watch?.IsWatching == true,
            listing.FromCache,
            listing.Folder,
            listing.Free,
            listing.Total,
            Entries = listing.Entries.Select(EntryJson),
        });
    }));
// ¿Cambió la carpeta desde la versión que tiene la interfaz? No toca el disco.
app.MapGet("/api/targets/{id:int}/changed", (int id, string? path, long? since) =>
{
    var target = FindTarget(id);
    if (target is null) return Results.NotFound();
    var watch = WatchOf(target, path ?? "", create: false);
    if (watch is null || !watch.IsWatching) return Results.Ok(new { version = -1L, changed = true, watching = false });
    return Results.Ok(new { version = watch.Version, changed = watch.Version != since, watching = true });
});
// Buscar por nombre en la carpeta y todo lo de dentro. Recorre el dispositivo fuera del hilo de
// peticiones y se corta si la interfaz deja de esperar (escribió otra cosa o cerró la búsqueda).
app.MapGet("/api/targets/{id:int}/search", (int id, string? q, string? path, int? limit, CancellationToken ct) =>
    Task.Run(() => Explore(id, t =>
    {
        var result = t.Search(q ?? "", path ?? "", limit ?? 500, ct);
        return Results.Ok(new { result.Truncated, Entries = result.Entries.Select(EntryJson) });
    }), ct).ContinueWith(task => task.IsCanceled || task.Exception?.InnerException is OperationCanceledException
        ? Results.StatusCode(499) : task.Result, TaskScheduler.Default));
app.MapPost("/api/targets/{id:int}/folder", (int id, ExplorerRequest request) =>
    Explore(id, t => Results.Ok(new { path = t.CreateFolder(request.Path ?? "", request.Name ?? "") })));
app.MapPost("/api/targets/{id:int}/rename", (int id, ExplorerRequest request) =>
    Explore(id, t =>
    {
        var to = t.Rename(request.Path ?? "", request.Name ?? "");
        feed.Note($"{NameOf(t.Root)}: renombrado {request.Path} → {Path.GetFileName(to)}", "acc");
        return Results.Ok(new { path = to });
    }));
// Lista de trabajo de un destino: lo que copia, lo que espera (en orden), lo fallido, lo cancelado y lo entregado.
app.MapGet("/api/targets/{id:int}/work", (int id) =>
    Explore(id, t => Results.Ok(t.GetWork().Select(w => new
    {
        w.Id,
        w.Path,
        w.Length,
        State = w.State switch
        {
            WorkState.Queued => "queued",
            WorkState.Copying => "copying",
            WorkState.Done => "done",
            WorkState.Failed => "failed",
            _ => "cancelled",
        },
        w.Written,
        w.First,
        w.Reason,
    }))));
app.MapPost("/api/targets/{id:int}/work/cancel", (int id, WorkRequest request) =>
    Explore(id, t =>
    {
        var n = request.Ids.Count(t.CancelFile);
        if (n > 0) feed.Note($"{NameOf(t.Root)}: {n} fichero{(n == 1 ? "" : "s")} cancelado{(n == 1 ? "" : "s")} desde la lista", "warn");
        return Results.Ok(new { cancelled = n });
    }));
app.MapPost("/api/targets/{id:int}/work/remove", (int id, WorkRequest request) =>
    Explore(id, t =>
    {
        var n = t.RemoveFromWork(request.Ids);
        if (n > 0) feed.Note($"{NameOf(t.Root)}: {n} fichero{(n == 1 ? "" : "s")} quitado{(n == 1 ? "" : "s")} de la lista", "warn");
        return Results.Ok(new { removed = n });
    }));
app.MapPost("/api/targets/{id:int}/work/first", (int id, WorkRequest request) =>
    Explore(id, t =>
    {
        // En el orden en que se eligieron: el primero de la selección se copia primero.
        var n = request.Ids.Count(t.CopyFirst);
        if (n > 0) feed.Note($"{NameOf(t.Root)}: {n} fichero{(n == 1 ? "" : "s")} se copia{(n == 1 ? "" : "n")} primero", "acc");
        return Results.Ok(new { first = n });
    }));

// Borrar. En un dispositivo lento tarda: si no acaba enseguida, sigue en segundo plano con su progreso
// en la foto del destino («deleting») y el resultado llega al feed.
app.MapPost("/api/targets/{id:int}/delete", async (int id, ExplorerRequest request) =>
{
    var t = FindTarget(id);
    if (t is null) return Results.NotFound();
    if (DeviceOf(t.Root) is { CanDelete: false } device)
        return Results.BadRequest(new { error = $"{device.Name} no deja borrar: actívalo en Dispositivos." });
    var job = new DeleteJob();
    if (!deletes.TryAdd(id, job))
        return Results.BadRequest(new { error = $"Ya se está borrando en {NameOf(t.Root)}: espera a que termine." });
    var paths = request.Paths ?? [];
    var task = Task.Run(() =>
    {
        try { return t.Delete(paths, job); }
        finally { deletes.TryRemove(id, out _); }
    });
    object Done(DeleteResult result)
    {
        feed.Note($"{NameOf(t.Root)}: borrados {result.Files} ficheros ({FormatSize(result.Bytes)})"
            + (result.Failed.Count > 0 ? $", {result.Failed.Count} sin borrar: {result.Failed[0].Reason}" : ""),
            result.Failed.Count > 0 ? "warn" : "acc");
        return new { result.Files, result.Bytes, Running = false, Failed = result.Failed.Select(f => new { f.Path, f.Reason }) };
    }
    async Task FinishAsync()
    {
        try { Done(await task); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            feed.Note($"{NameOf(t.Root)}: no se pudo borrar: {e.Message}", "warn");
        }
    }
    if (await Task.WhenAny(task, Task.Delay(400)) != task)
    {
        // Sigue borrando: el resultado irá al feed.
        lock (deleteTasks) { deleteTasks.RemoveAll(x => x.IsCompleted); deleteTasks.Add(FinishAsync()); }
        return Results.Ok(new { Files = 0, Bytes = 0L, Running = true, Failed = Array.Empty<object>() });
    }
    try { return Results.Ok(Done(await task)); }
    catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
    {
        return Results.BadRequest(new { error = e.Message });
    }
});

static object EntryJson(BrowseEntry e) => new
{
    e.Name, e.Path, e.IsFolder, e.Length,
    Modified = e.LastWriteUtc == default ? (DateTime?)null : e.LastWriteUtc,
    State = e.State.ToString().ToLowerInvariant(),
    e.Progress, e.Pending, e.Failed, e.Items, e.Size,
};

IResult Explore(int id, Func<Target, IResult> action)
{
    var target = FindTarget(id);
    if (target is null) return Results.NotFound();
    try { return action(target); }
    catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
    {
        return Results.BadRequest(new { error = e.Message });
    }
}

// Pausa general: todo el trabajo de la app. Cada destino pausado a mano sigue así al continuar.
app.MapPost("/api/pause", () => { engine.Pause(); feed.Note("Todo en pausa", "warn"); return Results.Ok(); });
app.MapPost("/api/resume", () => { engine.Resume(); feed.Note("Todo continúa", "ok"); return Results.Ok(); });

// Cambiar lector: lo pendiente que se lee de un disco pasa a leerse de otro con la misma información.
app.MapPost("/api/readers/switch", (SwitchReaderRequest request) =>
{
    var result = engine.SwitchSource(request.Root, request.To);
    string NameOf(string root) => ReaderName(root);
    if (result.Switched)
        feed.Note($"Lector {NameOf(request.Root)} → {NameOf(request.To)}: {result.Files} fichero{(result.Files == 1 ? "" : "s")} pendiente{(result.Files == 1 ? "" : "s")} se leen ahora de {result.ToFolder}", "acc");
    return Results.Ok(new
    {
        result.Switched,
        result.Error,
        result.FromFolder,
        result.ToFolder,
        result.Files,
        result.Bytes,
        Missing = result.Missing.Take(500).ToList(),
        MissingCount = result.Missing.Count,
    });
});

// Cuántos ficheros lee a la vez un lector (como la prioridad: se sube y se baja).
app.MapPost("/api/readers/parallel", (ReaderParallelRequest request) =>
    Results.Ok(new { parallel = engine.SetReaderParallel(request.Root, request.Value) }));

// Ayudar a lector: otro disco con la misma información lee parte de lo pendiente.
app.MapPost("/api/readers/help", (ReaderHelperRequest request) =>
{
    var result = engine.AddReaderHelper(request.Root, request.Folder);
    if (result.Added)
        feed.Note($"{ReaderName(request.Folder)} ayuda a {ReaderName(request.Root)}: tiene {result.Files} de los ficheros pendientes", "acc");
    return Results.Ok(result);
});
app.MapPost("/api/readers/unhelp", (ReaderHelperRequest request) =>
{
    if (engine.RemoveReaderHelper(request.Root, request.Folder))
        feed.Note($"{ReaderName(request.Folder)} ya no ayuda a {ReaderName(request.Root)}", "mute");
    return Results.Ok();
});

// Pausar, continuar y cancelar un lector: solo lo que se lee de ese disco. Los demás lectores siguen.
app.MapPost("/api/readers/pause", (ReaderRequest request) =>
{
    if (engine.PauseReader(request.Root))
        feed.Note($"Lector {ReaderName(request.Root)} en pausa: termina lo que lee y no empieza nada más", "warn");
    return Results.Ok();
});
app.MapPost("/api/readers/resume", (ReaderRequest request) =>
{
    if (engine.ResumeReader(request.Root))
        feed.Note($"Lector {ReaderName(request.Root)} continúa", "ok");
    return Results.Ok();
});
app.MapPost("/api/readers/cancel", (ReaderRequest request) =>
{
    var cancelled = engine.CancelReader(request.Root);
    if (cancelled > 0)
        feed.Note($"Lector {ReaderName(request.Root)} cancelado: {cancelled} copia{(cancelled == 1 ? "" : "s")} pendiente{(cancelled == 1 ? "" : "s")} sin hacer", "warn");
    return Results.Ok(new { cancelled });
});

// Clonar lista: los destinos reciben lo que tiene «fromId», en la misma ruta, leído de los originales.
app.MapPost("/api/clone", (CloneRequest request) =>
{
    var from = FindTarget(request.FromId);
    if (from is null) return Results.BadRequest(new { error = "No existe el dispositivo de origen." });
    var to = engine.Targets.Where(t => request.ToIds?.Contains(t.Id) == true && t != from).ToList();
    if (to.Count == 0) return Results.BadRequest(new { error = "Selecciona los dispositivos que recibirán la lista." });
    try
    {
        var job = engine.Clone(from, to);
        lock (jobs) jobs.Add(job);
        feed.Note($"Clonado {DeviceOf(from.Root)?.Name ?? from.Root} → {to.Count} dispositivo{(to.Count == 1 ? "" : "s")}", "acc");
        return Results.Ok(new { jobId = job.Id });
    }
    catch (Exception e) when (e is ArgumentException or InvalidOperationException)
    {
        return Results.BadRequest(new { error = e.Message });
    }
});

// Tirar rutas: vuelve al instante; el engine recorre, encola y reparte.
// «mode»: copy (por defecto), differences, mirror o sync: dejar el destino igual que lo tirado.
app.MapPost("/api/copy", (CopyRequest request) =>
{
    if (Resolve(request) is { Error: { } error }) return Results.BadRequest(new { error });
    var (paths, targets, options, _) = Resolve(request);
    var job = engine.Copy(paths!, targets!, options);
    lock (jobs) jobs.Add(job);
    var how = options!.Mode switch
    {
        CopyMode.Differences => " (eliminar diferencias)",
        CopyMode.Mirror => " (espejo)",
        CopyMode.Sync => " (sincronizar)",
        _ => options.OnlyFiles ? " (solo ficheros)" : "",
    };
    feed.Note($"Tirado: {Describe(paths!)} a {targets!.Count} destino{(targets.Count == 1 ? "" : "s")}{how}", "acc");
    return Results.Ok(new { jobId = job.Id });
});

// Lo que haría una tirada en cada destino, sin tocar nada: para confirmar antes de borrar.
app.MapPost("/api/copy/preview", (CopyRequest request) =>
{
    var (paths, targets, options, error) = Resolve(request);
    if (error is not null) return Results.BadRequest(new { error });
    try
    {
        var plans = engine.PlanSync(paths!, targets!, options!);
        return Results.Ok(plans.Select(p => new
        {
            p.TargetId,
            Name = DeviceOf(p.Root)?.Name ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(p.Root)),
            p.Refused,
            p.Scopes,
            Delete = p.Delete.Take(200).Select(f => new { f.Path, f.Length }),
            DeleteCount = p.Delete.Count,
            p.DeleteBytes,
            MoveCount = p.Move.Count,
            CopyCount = p.Copy.Count,
            p.CopyBytes,
        }));
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        return Results.BadRequest(new { error = e.Message });
    }
});

// Quitar tirando (Ctrl al soltar): lo que se quitaría de cada destino, sin tocar nada, para confirmar.
// Solo los ficheros que son el mismo que se tira; lo distinto se deja.
app.MapPost("/api/remove/preview", (CopyRequest request) =>
{
    var (paths, targets, options, error) = Resolve(request);
    if (error is not null) return Results.BadRequest(new { error });
    try
    {
        return Results.Ok(engine.PlanRemoval(paths!, targets!, options!).Select(p => new
        {
            p.TargetId,
            Name = NameOf(p.Root),
            Refused = p.Refused ?? (DeviceOf(p.Root) is { CanDelete: false } ? "No deja borrar: actívalo en Dispositivos." : null),
            RemoveCount = p.Remove.Count,
            p.RemoveBytes,
            DifferentCount = p.Different.Count,
            Different = p.Different.Take(50).Select(f => f.Path),
            p.Missing,
        }));
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        return Results.BadRequest(new { error = e.Message });
    }
});

// Quitar tirando: vuelve a calcular lo que se quita (el disco pudo cambiar desde la confirmación) y lo
// quita en segundo plano, destino a destino; el resultado va al feed.
app.MapPost("/api/remove", (CopyRequest request) =>
{
    var (paths, targets, options, error) = Resolve(request);
    if (error is not null) return Results.BadRequest(new { error });
    IReadOnlyList<RemovalPlan> plans;
    try { plans = engine.PlanRemoval(paths!, targets!, options!); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        return Results.BadRequest(new { error = e.Message });
    }
    var started = 0;
    foreach (var plan in plans)
    {
        var t = targets!.First(x => x.Id == plan.TargetId);
        var name = NameOf(t.Root);
        if (plan.Refused is not null || DeviceOf(t.Root) is { CanDelete: false } || plan.Remove.Count == 0)
        {
            if (plan.Different.Count > 0) feed.Note($"{name}: {plan.Different.Count} distintos de lo tirado, se dejan", "warn");
            continue;
        }
        var job = new DeleteJob();
        if (!deletes.TryAdd(t.Id, job))
        {
            feed.Note($"Ya se está borrando en {name}: espera a que termine.", "warn");
            continue;
        }
        started++;
        async Task RunAsync()
        {
            try
            {
                var result = await Task.Run(() => t.RemoveDropped(plan, job));
                feed.Note($"{name}: quitados {result.Files} ficheros ({FormatSize(result.Bytes)})"
                    + (plan.Different.Count > 0 ? $", {plan.Different.Count} distintos se dejaron" : "")
                    + (result.Failed.Count > 0 ? $", {result.Failed.Count} sin quitar: {result.Failed[0].Reason}" : ""),
                    result.Failed.Count > 0 || plan.Different.Count > 0 ? "warn" : "acc");
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                feed.Note($"{name}: no se pudo quitar: {e.Message}", "warn");
            }
            finally { deletes.TryRemove(t.Id, out _); }
        }
        lock (deleteTasks) { deleteTasks.RemoveAll(x => x.IsCompleted); deleteTasks.Add(RunAsync()); }
    }
    return Results.Ok(new { started });
});

(List<string>? Paths, List<Target>? Targets, CopyOptions? Options, string? Error) Resolve(CopyRequest request)
{
    var paths = request.Paths?.Where(p => !string.IsNullOrWhiteSpace(p)).ToList() ?? [];
    if (paths.Count == 0) return (null, null, null, "No hay nada que copiar.");
    var targets = request.TargetIds is { Length: > 0 } ids
        ? engine.Targets.Where(t => ids.Contains(t.Id)).ToList()
        : engine.Targets.Where(t => t.IsConnected && IsVisible(t)).ToList();
    if (targets.Count == 0) return (null, null, null, "No hay destinos activos. Activa algún dispositivo.");
    var mode = request.Mode?.ToLowerInvariant() switch
    {
        null or "" or "copy" => (CopyMode?)CopyMode.Copy,
        "differences" => CopyMode.Differences,
        "mirror" => CopyMode.Mirror,
        "sync" => CopyMode.Sync,
        _ => null,
    };
    if (mode is null) return (null, null, null, $"Modo desconocido: {request.Mode}");
    // Cada destino con la estructura de su categoría (discos y red, memorias, celulares), como el
    // Copier; «onlyFiles» es el clic derecho: fuerza Ficheros salvo con Carpeta personalizada.
    // Soltado dentro de una carpeta del explorador: un fichero queda en ella; una carpeta, dentro con lo suyo.
    Structure? into = null;
    if (request.Explorer == true || !string.IsNullOrWhiteSpace(request.Folder))
    {
        if (targets.Count != 1) return (null, null, null, "Soltar en una carpeta es para un solo destino.");
        try
        {
            into = request.Explorer == true
                ? settings.ExplorerStructureFor(DeviceOf(targets[0].Root)?.Kind, request.Folder)
                : Structure.Inside(request.Folder!);
        }
        catch (ArgumentException e) { return (null, null, null, e.Message); }
    }
    var options = new CopyOptions
    {
        StructureOf = t => into ?? settings.StructureFor(DeviceOf(t.Root)?.Kind),
        OnlyFiles = request.OnlyFiles ?? false,
        Mode = mode.Value,
    };
    return (paths, targets, options, null);
}

// Foto del estado para pintar la interfaz.
app.MapGet("/api/snapshot", () =>
{
    var snapshot = engine.GetSnapshot();
    var memory = ProcessMemory();
    // Los ocultos no salen, salvo con trabajo en curso (como el Copier con los que leen).
    var hidden = engine.Targets.Where(t => !IsVisible(t)).Select(t => t.Id).ToHashSet();
    var targets = snapshot.Targets
        .Where(t => !hidden.Contains(t.Id) || StateOf(t) is "copy" or "queued" or "paused")
        // Desconectado y sin nada pendiente: ya no hace nada, sale de la lista. El engine guarda su
        // sesión: si vuelve, reaparece con sus contadores.
        .Where(t => t.IsConnected || HasWork(t))
        .Select(t => new
    {
        t.Id,
        t.Root,
        Name = TargetName(t),
        Mode = t.IsIsolated ? "isolated" : "shared",
        State = StateOf(t),
        t.IsPaused,
        t.IsConnected,
        // Cuántos ficheros tiene su lista de trabajo (la pestaña del explorador lo enseña).
        WorkCount = FindTarget(t.Id)?.WorkCount ?? 0,
        // Borrando en segundo plano: cuántos ficheros de cuántos.
        Deleting = deletes.TryGetValue(t.Id, out var del) && del.Last is { } dp ? new { dp.Files, dp.Total } : null,
        // Cómo va el indexado del explorador (no afecta a la copia).
        Index = t.Index is { } idx
            ? new { Depth = DeviceScanner.IndexDepthText(idx.Depth), idx.Folders, idx.Pending, idx.Complete, idx.DiskReads }
            : null,
        t.Priority,
        t.BytesDone,
        t.BytesTotal,
        Percent = Math.Round(t.Percent, 1),
        t.FilesDone,
        t.FilesTotal,
        t.FilesFailed,
        t.FilesSkipped,
        t.FilesRecopied,
        Unbuffered = engine.Targets.FirstOrDefault(x => x.Id == t.Id)?.Config.WriteMode == WriteMode.Unbuffered,
        t.FilesRecopying,
        t.FilesCancelled,
        t.FilesCancelledRecent,
        t.ProgressDone,
        t.ProgressTotal,
        ElapsedSeconds = (int)t.Elapsed.TotalSeconds,
        Device = DeviceOf(t.Root) is { } d ? new { d.Id, d.Format, d.FreeBytes, d.TotalBytes, d.Kind, d.DetectedKind, d.Bus } : null,
        Speed = Math.Round(t.BytesPerSecond),
        // La del momento: lo escrito en los últimos segundos (EngineOptions.SpeedWindow).
        CurrentSpeed = Math.Round(t.CurrentBytesPerSecond),
        // Lo leído que espera en RAM a escribirse en este destino, y su tope.
        t.RamInUse,
        t.RamLimit,
        EtaSeconds = t.Eta is { } eta ? (int?)Math.Round(eta.TotalSeconds) : null,
        // El fichero que se escribe ahora (uno) y cuántos esperan turno ya leídos.
        Current = t.Running.FirstOrDefault(r => r.IsWriting) is { } w
            ? new { Name = Path.GetFileName(w.Name), Percent = w.Length == 0 ? 100 : Math.Round(100.0 * w.BytesWritten / w.Length, 1) }
            : null,
        Queued = t.Running.Count(r => !r.IsWriting),
    }).ToList();
    return new
    {
        targets,
        // Lectores activos: volúmenes de origen que se están leyendo; si uno es también destino, su id.
        readers = snapshot.Readers.Select(r => new
        {
            r.Id,
            Root = r.Volume,
            Name = DeviceOf(r.Volume) is { IsSystem: false } d ? d.Name : r.Volume is "/" or "" ? "Disco del sistema" : DisplayName(r.Volume),
            // De qué disco leía antes de cambiar de lector.
            Previous = r.Previous is null ? null : DeviceOf(r.Previous) is { IsSystem: false } p ? p.Name : DisplayName(r.Previous),
            r.Reading,
            r.Parallel,
            r.Paused,
            Helpers = (r.Helpers ?? []).Select(h => new
            {
                Name = ReaderName(h.Volume),
                h.Folder,
                h.Volume,
                h.Reading,
                h.FilesRead,
                h.BytesRead,
                Speed = Math.Round(h.BytesPerSecond),
            }).ToList(),
            r.IsIsolated,
            r.TargetId,
            File = r.File is null ? null : Path.GetFileName(r.File),
            r.FileLength,
            r.FileRead,
            r.BytesRead,
            r.FilesRead,
            r.BytesTotal,
            r.FilesTotal,
            Speed = Math.Round(r.BytesPerSecond),
            State = r.State switch
            {
                ReaderState.Reading => "reading",
                ReaderState.WaitingFreeRam => "waitingFreeRam",
                ReaderState.WaitingWriters => "waitingWriters",
                ReaderState.WaitingPaused => "waitingPaused",
                ReaderState.Finished => "finished",
                ReaderState.Paused => "paused",
                _ => "idle",
            },
            // A quién tira ahora; si no lee nada, los destinos que están en ese volumen (origen y destino a la vez).
            r.TargetIds,
            SourceOfTargetIds = snapshot.Targets.Where(t => SameVolume(t.Root, r.Volume)).Select(t => t.Id).ToList(),
        }).ToList(),
        snapshot.SharedRamInUse,
        snapshot.SharedRamCapacity,
        // Búferes libres guardados en el pool y modo de memoria del lector compartido.
        snapshot.SharedRamRetained,
        // Techo automático (RAM del sistema − reserva) o fijado a mano.
        sharedRamAuto = settings.SharedRamMb == 0,
        memoryMode = engine.MemoryMode == MemoryMode.Bounded ? "bounded" : "throughput",
        // El nivel con el que está corriendo el engine (puede pedir reinicio si el ajuste cambió).
        memoryPreset = MemoryPresets.Name(engine.Preset),
        process = new
        {
            workingSet = memory.WorkingSet,
            privateBytes = memory.PrivateBytes,
            gcHeap = memory.GcHeap,
            committed = memory.Committed,
        },
        // Salud de los servicios de fondo: el engine nunca falla en silencio.
        health = snapshot.Health is { } healthState ? new
        {
            state = healthState.State.ToString(),
            healthState.Component,
            healthState.Reason,
            healthState.Faults,
        } : null,
        // RAM del equipo: el total lo da el runtime; la disponible, el sondeo del engine.
        systemRamTotal = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
        systemRamAvailable = MemoryProbe.Default?.AvailableBytes(),
        paused = snapshot.IsPaused,
        sessionBytes = targets.Sum(t => t.BytesDone),
        sessionFiles = targets.Sum(t => t.FilesDone),
        // La barra general es progreso (incluye recopias); los totales de la sesión, lo entregado.
        // Con algo aún abierto no llega a 100 (como el % de cada destino).
        sessionPercent = targets.Sum(t => t.ProgressTotal) is var all and > 0
            ? Math.Round(Math.Min(100.0 * targets.Sum(t => t.ProgressDone) / all, targets.Any(t => t.State is "copy" or "queued") ? 99.9 : 100), 1) : 0,
        startedAt,
    };
});

app.MapGet("/api/events", (long? after) => feed.Since(after ?? 0));

// Exportar para enviarlo si hay problemas: un .zip en Descargas con un resumen (equipo, dispositivos,
// destinos), el registro y el historial de los últimos 7 días, los ajustes y las sesiones. Se
// muestra en el Finder / Explorador.
app.MapPost("/api/log/export", () =>
{
    const int Days = 7;
    var now = DateTime.Now;
    var text = new System.Text.StringBuilder();
    text.AppendLine($"Xpress Copy — {now.ToString("yyyy-MM-dd h:mm:ss tt", CultureInfo.InvariantCulture)}");
    text.AppendLine($"Sistema: {System.Runtime.InteropServices.RuntimeInformation.OSDescription} ({System.Runtime.InteropServices.RuntimeInformation.OSArchitecture})");
    text.AppendLine($".NET: {Environment.Version} · Engine: {typeof(CopyEngine).Assembly.GetName().Version} · Abierta desde: {startedAt.ToString("yyyy-MM-dd h:mm:ss tt", CultureInfo.InvariantCulture)}");
    text.AppendLine($"RAM: {FormatSize(MemoryProbe.Default?.AvailableBytes() ?? 0)} libres de {FormatSize(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)}");
    text.AppendLine();
    text.AppendLine("== Dispositivos ==");
    foreach (var d in DeviceScanner.List(engine.Targets, settings))
        text.AppendLine($"{d.Name} · {KindText(d.Kind)} ({d.Bus}, {d.Format}) · {d.Root} · {FormatSize(d.FreeBytes)} libres de {FormatSize(d.TotalBytes)}{(d.Visible ? "" : " · oculto")}{(d.TargetId is { } id ? $" · destino {id}" : "")}");
    text.AppendLine();
    text.AppendLine("== Destinos ==");
    var snapshot = engine.GetSnapshot();
    text.AppendLine(snapshot.IsPaused ? "Todo en pausa" : "En marcha");
    foreach (var t in snapshot.Targets)
        text.AppendLine($"{t.Id}: {NameOf(t.Root)} · {StateText(StateOf(t))} · {t.FilesDone}/{t.FilesTotal} ficheros · {FormatSize(t.BytesDone)} de {FormatSize(t.BytesTotal)} · {t.FilesFailed} con error{(t.IsConnected ? "" : " · desconectado")}");
    text.AppendLine();
    text.AppendLine($"En el .zip: registro/ (lo que se ve en Registro) e historial/ (cada fichero copiado o fallido), de los últimos {Days} días; ajustes.json y sesiones/.");

    try
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folder = Directory.Exists(Path.Combine(home, "Downloads")) ? Path.Combine(home, "Downloads") : home;
        var path = Path.Combine(folder, $"Registro Xpress Copy {now.ToString("yyyy-MM-dd h.mm tt", CultureInfo.InvariantCulture)}.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
        {
            var summary = zip.CreateEntry("resumen.txt");
            using (var writer = new StreamWriter(summary.Open())) writer.Write(text.ToString());

            // Ficheros que pueden estar escribiéndose ahora: se leen compartidos. Si alguno falla, va el resto.
            void Add(string? file, string entry)
            {
                if (file is null || !File.Exists(file)) return;
                try
                {
                    using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var target = zip.CreateEntry(entry).Open();
                    source.CopyTo(target);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            for (var i = Days - 1; i >= 0; i--)
            {
                var day = DateOnly.FromDateTime(now).AddDays(-i);
                Add(feed.FileOf(day), $"registro/{day:yyyy-MM-dd}.log");
                Add(Path.Combine(historyDir, $"{day:yyyy-MM-dd}.jsonl"), $"historial/{day:yyyy-MM-dd}.jsonl");
            }
            Add(Path.Combine(Settings.DataDir, "settings.json"), "ajustes.json");
            Add(sessions.JournalPath, "sesiones/actual.json");
            Add(sessions.RecoveryPath, "sesiones/sin-terminar.json");
            if (Directory.Exists(sessions.SavedDir))
                foreach (var saved in Directory.EnumerateFiles(sessions.SavedDir))
                    Add(saved, $"sesiones/guardadas/{Path.GetFileName(saved)}");
        }
        Reveal(path);
        return Results.Ok(new { path });
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        return Results.BadRequest(new { error = $"No se pudo guardar el registro: {e.Message}" });
    }
});

// Lo copiado hoy: totales y cada dispositivo con sus ficheros.
app.MapGet("/api/today", () => Today.Of(historyDir));

// El día en un HTML para guardar o enviar: se deja en Descargas y se muestra en el Finder / Explorador.
app.MapPost("/api/today/export", () =>
{
    var now = DateTime.Now;
    var day = Today.Of(historyDir);
    try
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folder = Directory.Exists(Path.Combine(home, "Downloads")) ? Path.Combine(home, "Downloads") : home;
        var path = Path.Combine(folder, $"Xpress Copy {day.Date}.html");
        File.WriteAllText(path, TodayReport.Html(day, now));
        Reveal(path);
        return Results.Ok(new { path });
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        return Results.BadRequest(new { error = $"No se pudo guardar el día: {e.Message}" });
    }
});

// ── Copia sin terminar (apagón, cierre) y sesiones guardadas ──

SessionView ViewOf(string? name, JournalSession session) => new(name, session.SavedUtc,
    [.. session.Targets.Select(t => new SessionDeviceView(t.Root, NameOf(t.Root), t.Pending.Count + t.Failed.Count,
        t.Pending.Sum(f => f.Length) + t.Failed.Sum(f => f.Length)))],
    session.Files, session.Bytes);

// Continúa una sesión: cada dispositivo espera desconectado y sigue solo en cuanto se conecta.
IResult Continue(JournalSession session, string what)
{
    try
    {
        var job = engine.Restore(session);
        if (job is not null) lock (jobs) jobs.Add(job);
        feed.Note($"{what}: {session.Files} fichero{(session.Files == 1 ? "" : "s")} en {session.Targets.Count} dispositivo{(session.Targets.Count == 1 ? "" : "s")}; cada uno sigue al conectarlo", "acc");
        return Results.Ok();
    }
    catch (ArgumentException e)
    {
        return Results.BadRequest(new { error = $"No se puede continuar esa sesión: {e.Message}" });
    }
}

app.MapGet("/api/recovery", () => sessions.Recovery() is { } r ? Results.Ok(ViewOf(null, r)) : Results.NoContent());

app.MapPost("/api/recovery/continue", () =>
{
    if (sessions.Recovery() is not { } r) return Results.BadRequest(new { error = "No hay ninguna copia sin terminar." });
    var result = Continue(r, "Copia sin terminar retomada");
    if (result is Microsoft.AspNetCore.Http.HttpResults.Ok) sessions.DiscardRecovery();
    return result;
});

app.MapPost("/api/recovery/discard", () =>
{
    sessions.DiscardRecovery();
    feed.Note("Copia sin terminar descartada", "warn");
    return Results.Ok();
});

app.MapPost("/api/recovery/save", (SaveSessionRequest request) =>
{
    var error = sessions.SaveRecovery(request.Name, request.Replace ?? false);
    if (error == "exists") return Results.Conflict(new { error = "Ya hay una sesión guardada con ese nombre." });
    if (error is not null) return Results.BadRequest(new { error });
    feed.Note($"Copia sin terminar guardada como «{request.Name!.Trim()}»", "acc");
    return Results.Ok();
});

app.MapGet("/api/sessions", () => sessions.Saved().Select(s => ViewOf(s.Name, s.Session)));

// Cargar una sesión guardada: se continúa y deja de estar en la lista (ahora es trabajo en curso).
app.MapPost("/api/sessions/{name}/load", (string name) =>
{
    if (sessions.Load(name) is not { } session) return Results.NotFound(new { error = "Esa sesión ya no existe." });
    var result = Continue(session, $"Sesión «{name}» cargada");
    if (result is Microsoft.AspNetCore.Http.HttpResults.Ok) sessions.Delete(name);
    return result;
});

app.MapDelete("/api/sessions/{name}", (string name) =>
{
    if (!sessions.Delete(name)) return Results.NotFound(new { error = "Esa sesión ya no existe." });
    feed.Note($"Sesión «{name}» borrada", "warn");
    return Results.Ok();
});

// Tareas de copia desde la shell: a la carpeta o dispositivo indicado, o a todos los activos.
if (pipeName is not null)
{
    _ = CopyPipe.Start(engine, pipeName, copy =>
        {
            if (copy.Target is null) return engine.Targets.Where(t => t.IsConnected && IsVisible(t)).ToList();
            var full = Path.GetFullPath(copy.Target);
            // El dispositivo que contiene esa carpeta (el de raíz más larga, por si hay uno dentro de otro).
            var device = DeviceScanner.List(engine.Targets, settings)
                .Where(d => Directory.Exists(d.Root) && IsUnder(full, d.Root))
                .MaxBy(d => d.Root.Length);
            return device is null ? [] : [AutoAttach.Activate(engine, settings, device)];
        },
        app.Lifetime.ApplicationStopping,
        new CopyOptions { StructureOf = t => settings.StructureFor(DeviceOf(t.Root)?.Kind) },
        (job, copy) =>
        {
            lock (jobs) jobs.Add(job);
            var to = copy.Target is null ? "todos los destinos" : NameOf(engine.Targets.Where(t => IsUnder(Path.GetFullPath(copy.Target), t.Root)).MaxBy(t => t.Root.Length)?.Root ?? copy.Target);
            feed.Note($"Shell: {Describe([.. copy.Sources])} a {to}", "acc");
        });
    Console.WriteLine($"Tareas de copia por pipe: {pipeName}");
}

static bool IsUnder(string path, string root)
{
    // «/» y «C:\» ya acaban en separador; el resto, se le añade.
    var r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    var prefix = Path.EndsInDirectorySeparator(r) ? r : r + Path.DirectorySeparatorChar;
    var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    return path.Equals(r, cmp) || path.StartsWith(prefix, cmp);
}

app.Lifetime.ApplicationStopping.Register(() => engine.DisposeAsync().AsTask().GetAwaiter().GetResult());
// Si la app que nos lanzó ya no existe (se cerró de golpe), el servidor se cierra: no deja el puerto ocupado.
if (parent is int parentId)
{
    _ = Task.Run(async () =>
    {
        while (!app.Lifetime.ApplicationStopping.IsCancellationRequested)
        {
            await Task.Delay(1000);
            bool alive;
            try { using var proc = System.Diagnostics.Process.GetProcessById(parentId); alive = !proc.HasExited; }
            catch (ArgumentException) { alive = false; }
            if (!alive) { app.Lifetime.StopApplication(); return; }
        }
    });
}

Console.WriteLine($"xpress-engine-server escuchando en http://127.0.0.1:{port}");
await app.RunAsync();
return;

// ¿Le queda algo por hacer? (en curso, en cola, esperando un reintento o recopiando).
static bool HasWork(TargetSnapshot t) => t.Running.Count > 0 || t.FilesDone < t.FilesTotal || t.FilesRecopying > 0;

static string StateOf(TargetSnapshot t)
{
    if (!t.IsConnected) return "off";
    var open = t.Running.Count > 0 || t.FilesTotal > t.FilesDone || t.FilesRecopying > 0;
    // Sin nada pendiente, «Cancelado» dice más que «En pausa».
    if (!open && t.FilesCancelledRecent > 0) return "cancelled";
    if (t.IsPaused) return "paused";
    if (t.Running.Count > 0) return "copy";
    if (open) return "queued";
    // Como el Copier: terminado con ficheros sin copiar no es «terminado» (verde), es «con errores».
    if (t.FilesFailed > 0) return "errors";
    if (t.FilesTotal + t.FilesSkipped > 0) return "done";
    return "idle";
}

// ¿Esa ruta está en ese volumen? (el volumen "/" solo cuenta si no hay otro montaje más largo).
bool SameVolume(string root, string volume)
{
    var v = Path.TrimEndingDirectorySeparator(volume);
    if (v.Length == 0 || volume == "/")
        return !Devices().Any(d => !d.IsSystem && (root + "/").StartsWith(Path.TrimEndingDirectorySeparator(d.Root) + "/", StringComparison.OrdinalIgnoreCase));
    return (Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar)
        .StartsWith(v + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}

// El nombre de un destino. Desconectado ya no hay dispositivo del que sacarlo: se usa el último que tuvo,
// no la letra que dejó (E:\).
string TargetName(TargetSnapshot t)
{
    if (t.IsConnected || DeviceOf(t.Root) is not null)
    {
        var name = NameOf(t.Root);
        lock (lastNames) lastNames[t.Id] = name;
        return name;
    }
    lock (lastNames) return lastNames.GetValueOrDefault(t.Id) ?? NameOf(t.Root);
}

// El nombre del dispositivo («DATOS (D:)»); si el destino es una carpeta dentro, el de la carpeta.
string NameOf(string root) => DeviceOf(root) is { IsSystem: false } d
    && string.Equals(Path.TrimEndingDirectorySeparator(d.Root), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase)
    ? d.Name : DisplayName(root);

static string DisplayName(string root)
{
    var trimmed = Path.TrimEndingDirectorySeparator(root);
    var name = Path.GetFileName(trimmed);
    var parent = Path.GetFileName(Path.GetDirectoryName(trimmed) ?? "");
    if (name.Length == 0) return root;
    return parent is "" or "Volumes" ? name : $"{parent} · {name}";
}

/// <summary>Ruta completa de algo dentro del destino, o null si sale de él.</summary>
static string? InsideTarget(Target target, string? relative)
{
    var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.Root));
    if (string.IsNullOrWhiteSpace(relative)) return root;
    if (Path.IsPathRooted(relative) || relative.Split('/', '\\').Any(p => p == "..")) return null;
    var full = Path.GetFullPath(Path.Combine(root, relative));
    return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
}

/// <summary>Abre un fichero con la aplicación que tenga asociada el sistema.</summary>
static void Launch(string file)
{
    var start = OperatingSystem.IsWindows() ? new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true }
        : new System.Diagnostics.ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { ArgumentList = { file }, UseShellExecute = false };
    System.Diagnostics.Process.Start(start)?.Dispose();
}

/// <summary>Abre una carpeta en el Finder / Explorador, o muestra un fichero señalado en la suya.</summary>
static void Reveal(string path)
{
    var file = File.Exists(path);
    var start = OperatingSystem.IsWindows() ? new System.Diagnostics.ProcessStartInfo("explorer.exe")
        : OperatingSystem.IsMacOS() ? new System.Diagnostics.ProcessStartInfo("open")
        : new System.Diagnostics.ProcessStartInfo("xdg-open");
    start.UseShellExecute = false;
    if (file && OperatingSystem.IsWindows()) start.ArgumentList.Add($"/select,{path}");
    else if (file && OperatingSystem.IsMacOS()) { start.ArgumentList.Add("-R"); start.ArgumentList.Add(path); }
    else start.ArgumentList.Add(file ? Path.GetDirectoryName(path)! : path);
    System.Diagnostics.Process.Start(start)?.Dispose();
}

static string KindText(string kind) => kind switch
{
    "boot" => "disco del sistema",
    "hdd" => "disco interno",
    "external" => "disco externo",
    "network" => "red",
    "memory" => "memoria",
    "cell" => "celular",
    _ => kind,
};

static string StateText(string state) => state switch
{
    "copy" => "copiando",
    "queued" => "en cola",
    "paused" => "en pausa",
    "off" => "desconectado",
    "done" => "terminado",
    "errors" => "con errores",
    "cancelled" => "cancelado",
    "idle" => "sin trabajo",
    _ => state,
};

static string FormatSize(long bytes) => bytes switch
{
    >= 1L << 30 => $"{bytes / (double)(1L << 30):0.#} GB",
    >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
    >= 1L << 10 => $"{bytes / 1024.0:0} KB",
    _ => $"{bytes} B",
};

static string Describe(List<string> paths) =>
    paths.Count == 1 ? Path.GetFileName(Path.TrimEndingDirectorySeparator(paths[0])) : $"{paths.Count} elementos";

internal sealed record AddTargetRequest(string Root);
internal sealed record DeviceKindRequest(string Id, string? Kind);

internal sealed record DeviceVisibleRequest(string[]? Ids, bool Visible);

internal sealed record DeviceDeleteRequest(string[]? Ids, bool Allowed);
internal sealed record DeviceIndexRequest(string[]? Ids, string? Depth);
internal sealed record CloneRequest(int FromId, int[]? ToIds);
// Explorer: soltado en el explorador (en Folder, o en la raíz si no viene): como un explorador, o con
// la estructura de la categoría si el ajuste lo pide.
internal sealed record CopyRequest(string[]? Paths, int[]? TargetIds, bool? OnlyFiles, string? Mode = null, string? Folder = null, bool? Explorer = null);
internal sealed record SwitchReaderRequest(string Root, string To);
internal sealed record ReaderParallelRequest(string Root, int Value);
internal sealed record ReaderHelperRequest(string Root, string Folder);
internal sealed record ReaderRequest(string Root);
internal sealed record WorkRequest(long[] Ids);

/// <summary>Un borrado en curso: lo último que contó el engine.</summary>
internal sealed class DeleteJob : IProgress<DeleteProgress>
{
    private DeleteProgress? _last;
    public DeleteProgress? Last => Volatile.Read(ref _last);
    public void Report(DeleteProgress value) => Volatile.Write(ref _last, value);
}
internal sealed record PriorityRequest(int? Delta, string? Path = null);
internal sealed record ExplorerRequest(string? Path, string? Name, string[]? Paths);
internal sealed record SaveSessionRequest(string? Name, bool? Replace);
