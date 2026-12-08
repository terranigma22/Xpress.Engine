using System.Collections.Concurrent;
using System.Globalization;
using System.Diagnostics;
using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;
using Xpress.Engine.Copy;

// xcopy-tui <origen> <destino> [iso:<destino> ...] [--ram MB] [--chunk MB] [--bench]
// xcopy-tui --tirar <destino> [iso:<destino> ...]
//   iso:<destino>  ese destino lee aislado (memorias USB, teléfonos)
//   --tirar        arranca sin nada que copiar: arrastra ficheros o carpetas desde el Finder a la
//                  ventana, pulsa Enter y se copian. Se puede seguir tirando mientras copia.
//   --ram MB       RAM para el reparto compartido (por defecto 512)
//   --chunk MB     trozo del lector compartido (por defecto 7)
//   --bench        sin interfaz: copia y muestra tiempos y velocidades
//   --small N      antes de copiar, llena <origen> (si no existe) con N ficheros pequeños (4-200 KB)
//   --unbuffered   los destinos compartidos escriben sin caché (como los discos internos en la app)
//   --writers N    ficheros pequeños a la vez por destino compartido (por defecto 1)

if (args is ["--probar-rutas", var sample])
{
    // Ayuda de diagnóstico: cómo se entiende lo que pega Terminal al arrastrar.
    foreach (var p in DroppedPaths.Parse(sample)) Console.WriteLine($"[{p}]");
    return 0;
}

var parsed = Arguments.Parse(args);
if (parsed is null)
{
    AnsiConsole.MarkupLine("[bold]Uso:[/] xcopy-tui <origen> <destino> [[iso:<destino> ...]] [[--ram MB]] [[--chunk MB]] [[--bench]] [[--small N]] [[--unbuffered]] [[--writers N]]");
    AnsiConsole.MarkupLine("     xcopy-tui --tirar <destino> [[iso:<destino> ...]]");
    return 1;
}

// La TUI habla español: el engine también (por defecto habla inglés).
var engineOptions = new EngineOptions { Culture = CultureInfo.GetCultureInfo("es") };
if (parsed.RamMb is int ram) engineOptions = engineOptions with { SharedRam = ram.MB() };
if (parsed.ChunkMb is int chunk) engineOptions = engineOptions with { SharedChunk = chunk.MB() };
CopyEngine engine;
try { engine = CopyEngine.Create(engineOptions); }
catch (ArgumentException e)
{
    AnsiConsole.MarkupLineInterpolated($"[red]{e.Message}[/]");
    return 1;
}
await using var disposeEngine = engine;

if (parsed.Small is int small && parsed.Source is { } smallSource && !Directory.Exists(smallSource))
{
    // Ficheros pequeños de prueba, en carpetas de 500, como una biblioteca de música o de fotos.
    var random = new Random(42);
    var buffer = new byte[200 * 1024];
    for (var i = 0; i < small; i++)
    {
        var folder = Path.Combine(smallSource, $"carpeta-{i / 500:D3}");
        if (i % 500 == 0) Directory.CreateDirectory(folder);
        random.NextBytes(buffer);
        File.WriteAllBytes(Path.Combine(folder, $"fichero-{i:D6}.bin"), buffer.AsSpan(0, random.Next(4 * 1024, buffer.Length)).ToArray());
    }
    AnsiConsole.MarkupLineInterpolated($"[grey]Creados {small} ficheros pequeños en {smallSource}[/]");
}

List<Target> targets;
try
{
    var shared = new TargetConfig
    {
        WriteMode = parsed.Unbuffered ? WriteMode.Unbuffered : WriteMode.Buffered,
        SmallFileWriters = parsed.Writers ?? 1,
    };
    targets = [.. parsed.Targets.Select(t => t.Isolated
        ? engine.AddTarget(t.Path, new TargetConfig { Read = Read.Isolated() })
        : engine.AddTarget(t.Path, shared))];
}
catch (Exception e) when (e is ArgumentException or DirectoryNotFoundException or InvalidOperationException)
{
    AnsiConsole.MarkupLineInterpolated($"[red]{e.Message}[/]");
    return 1;
}

using var quit = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    // Ctrl-C: se cancela la copia de forma ordenada (los .xpart se borran) en vez de matar el proceso.
    e.Cancel = true;
    quit.Cancel();
};
var log = new ConcurrentQueue<string>();
var clock = new Stopwatch();
// Cuándo terminó su último fichero cada destino (para medir cada uno por separado).
var finishedAt = new ConcurrentDictionary<int, TimeSpan>();
var listening = new TaskCompletionSource();
var listener = Task.Run(async () =>
{
    var events = engine.SubscribeEvents(quit.Token).GetAsyncEnumerator(quit.Token);
    var next = events.MoveNextAsync();
    listening.TrySetResult();
    try
    {
        while (await next)
        {
            if (events.Current is FileCompleted or FileFailed or FileCancelled)
                finishedAt[TargetOf(events.Current)] = clock.Elapsed;
            if (Describe(events.Current) is { } line) AddLog(line);
            next = events.MoveNextAsync();
        }
    }
    catch (OperationCanceledException) { /* salir */ }
    finally { await events.DisposeAsync(); }
});
await listening.Task;

// Todos los trabajos lanzados (en --tirar, uno por cada vez que se tira algo).
var jobs = new List<CopyJob>();
var jobsLock = new Lock();
void Throw(IReadOnlyList<string> paths)
{
    var job = engine.Copy(paths, targets);   // vuelve al instante: el engine encola y reparte
    lock (jobsLock) jobs.Add(job);
    AddLog(paths.Count == 1
        ? $"[deepskyblue1]⇣[/] tirado: {Markup.Escape(Short(paths[0], 70))}"
        : $"[deepskyblue1]⇣[/] tirados {paths.Count} elementos");
}
bool AllDone() { lock (jobsLock) return jobs.All(j => j.Completion.IsCompleted); }

clock.Start();
if (parsed.Source is { } source) Throw([source]);

if (parsed.Bench)
{
    var result = await jobs[0].Completion;
    clock.Stop();
    PrintSummary(engine.GetSnapshot(), [result], clock.Elapsed);
    await quit.CancelAsync();
    await listener;
    return result.Failed == 0 ? 0 : 2;
}

var selected = 0;
var typing = new StringBuilder();          // ruta que se está pegando al arrastrar desde el Finder
var typingLock = new Lock();
string TypingText() { lock (typingLock) return typing.ToString(); }

var input = Console.IsInputRedirected ? Task.CompletedTask : Task.Run(async () =>
{
    while (!quit.IsCancellationRequested && (parsed.Throwing || !AllDone()))
    {
        if (!Console.KeyAvailable) { await Task.Delay(15); continue; }
        var key = Console.ReadKey(intercept: true);

        // Al arrastrar, Terminal "teclea" la ruta: empieza por / ' " o ~. Mientras se escribe una
        // ruta, las teclas van al texto; Enter la tira al engine y Esc la descarta.
        lock (typingLock)
        {
            var isTyping = typing.Length > 0;
            if (parsed.Throwing && (isTyping || key.KeyChar is '/' or '\'' or '"' or '~'))
            {
                if (key.Key == ConsoleKey.Enter)
                {
                    var paths = DroppedPaths.Parse(typing.ToString());
                    typing.Clear();
                    if (paths.Count > 0) Throw(paths);
                }
                else if (key.Key == ConsoleKey.Escape) typing.Clear();
                else if (key.Key == ConsoleKey.Backspace) { if (typing.Length > 0) typing.Length--; }
                else if (!char.IsControl(key.KeyChar)) typing.Append(key.KeyChar);
                continue;
            }
        }

        var snapshot = engine.GetSnapshot();
        var target = targets[Math.Clamp(selected, 0, targets.Count - 1)];
        switch (key.Key)
        {
            case ConsoleKey.UpArrow: selected = Math.Max(0, selected - 1); break;
            case ConsoleKey.DownArrow: selected = Math.Min(targets.Count - 1, selected + 1); break;
            case ConsoleKey.Spacebar:
                if (target.IsPaused) target.Resume(); else target.Pause();
                break;
            case ConsoleKey.C:
                var running = snapshot.Targets.First(t => t.Id == target.Id).Running.FirstOrDefault();
                if (running is not null)
                    lock (jobsLock) foreach (var j in jobs) j.CancelFile(running.TransferId);
                break;
            case ConsoleKey.X: target.Cancel(); break;   // todo lo pendiente de este destino (también desconectado)
            case ConsoleKey.OemPlus or ConsoleKey.Add: target.Priority++; break;
            case ConsoleKey.OemMinus or ConsoleKey.Subtract: target.Priority--; break;
            case ConsoleKey.Q or ConsoleKey.Escape:
                await quit.CancelAsync();
                return;
        }
    }
});

await AnsiConsole.Live(Render(engine.GetSnapshot(), selected, clock.Elapsed, finished: false))
    .AutoClear(false)
    .StartAsync(async ctx =>
    {
        while (!quit.IsCancellationRequested && (parsed.Throwing || !AllDone()))
        {
            ctx.UpdateTarget(Render(engine.GetSnapshot(), selected, clock.Elapsed, finished: false));
            try { await Task.Delay(200, quit.Token); }
            catch (OperationCanceledException) { break; }
        }
        ctx.UpdateTarget(Render(engine.GetSnapshot(), selected, clock.Elapsed, finished: true));
    });

List<CopyJob> all;
lock (jobsLock) all = [.. jobs];
if (quit.IsCancellationRequested) foreach (var j in all) j.Cancel();
var results = await Task.WhenAll(all.Select(j => j.Completion));
clock.Stop();
await quit.CancelAsync();
await Task.WhenAll(listener, input);
PrintSummary(engine.GetSnapshot(), results, clock.Elapsed);
return results.Sum(r => r.Failed) == 0 ? 0 : 2;

// ───────────────────────── pintado ─────────────────────────

void AddLog(string line)
{
    log.Enqueue(line);
    while (log.Count > 8) log.TryDequeue(out _);
}

IRenderable Render(EngineSnapshot snapshot, int sel, TimeSpan elapsed, bool finished)
{
    var table = new Table().Border(TableBorder.Rounded).BorderColor(Color.Grey35).Expand();
    table.AddColumn(new TableColumn(" ").Width(1));
    table.AddColumn(new TableColumn("Destino").NoWrap());
    table.AddColumn(new TableColumn("Modo").NoWrap());
    table.AddColumn(new TableColumn("Progreso").NoWrap());
    table.AddColumn(new TableColumn("%").RightAligned().NoWrap());
    table.AddColumn(new TableColumn("Media").RightAligned().NoWrap());
    table.AddColumn(new TableColumn("ETA").RightAligned().NoWrap());
    table.AddColumn(new TableColumn("Ficheros").RightAligned().NoWrap());
    table.AddColumn(new TableColumn("Ahora").NoWrap());

    for (var i = 0; i < snapshot.Targets.Count; i++)
    {
        var t = snapshot.Targets[i];
        var done = t.Running.Count == 0 && t.FilesDone == t.FilesTotal && t.FilesTotal + t.FilesSkipped + t.FilesFailed > 0;
        var color = !t.IsConnected ? "red" : t.IsPaused ? "grey" : t.FilesFailed > 0 ? "yellow" : done ? "green" : "deepskyblue1";
        var state = !t.IsConnected ? "[red]⏏[/]" : t.IsPaused ? "[grey]‖[/]" : done ? "[green]✓[/]" : $"[{color}]●[/]";
        var current = t.Running.FirstOrDefault();
        table.AddRow(
            new Markup(i == sel ? "[bold deepskyblue1]›[/]" : " "),
            new Markup($"{state} {Markup.Escape(Short(Name(t.Root), 24))}"),
            new Markup(t.IsIsolated ? "[mediumpurple2]aislado[/]" : "[grey]compartido[/]"),
            new Markup(Bar(t.Percent, 18, color)),
            new Markup($"{t.Percent,5:0.0}"),
            new Markup(!t.IsConnected ? "[red]desconectado[/]" : t.IsPaused ? "[grey]pausado[/]" : Speed(t.BytesPerSecond)),
            new Markup(t.Eta is { } eta ? $"{eta:hh\\:mm\\:ss}" : "[grey]—[/]"),
            new Markup($"{t.FilesDone}/{t.FilesTotal}" + (t.FilesFailed > 0 ? $" [red]✕{t.FilesFailed}[/]" : "")
                + (t.FilesSkipped > 0 ? $" [grey]={t.FilesSkipped}[/]" : "")),
            new Markup(current is null ? "" : Markup.Escape(Short(Path.GetFileName(current.Name), 22))));
    }

    var readers = snapshot.Readers.Count == 0
        ? "[grey]ninguno[/]"
        : string.Join(", ", snapshot.Readers.Select(r => $"[mediumpurple2]{Markup.Escape(r.Volume)}[/]"));
    var header = new Markup(
        $"[bold]Xpress Copy Engine[/]  [grey]lectores vivos[/] {readers}   " +
        $"[grey]RAM compartida[/] {Size(snapshot.SharedRamInUse)}/{Size(snapshot.SharedRamCapacity)}   " +
        $"[grey]tiempo[/] {elapsed:hh\\:mm\\:ss}");

    var events = new Rows(log.Select(l => new Markup(l)).DefaultIfEmpty(new Markup("[grey]sin eventos todavía[/]")));
    IRenderable footer;
    if (finished)
        footer = new Markup("[green]Terminado.[/]");
    else if (parsed.Throwing)
    {
        var typed = TypingText();
        footer = new Rows(
            new Panel(new Markup(typed.Length == 0
                    ? "[grey]Arrastra aquí ficheros o carpetas desde el Finder y pulsa [bold]Enter[/]. Puedes seguir tirando mientras copia.[/]"
                    : $"[white]{Markup.Escape(Short(typed, 110))}[/][deepskyblue1]▌[/]  [grey]Enter: tirar · Esc: descartar[/]"))
                .Header("Tirar").BorderColor(typed.Length == 0 ? Color.Grey35 : Color.DeepSkyBlue1).Expand(),
            new Markup("[grey][[↑/↓]] elegir  [[espacio]] pausar  [[c]] cancelar fichero  [[x]] cancelar destino  [[+/-]] prioridad  [[q]] salir[/]"));
    }
    else
        footer = new Markup("[grey][[↑/↓]] elegir  [[espacio]] pausar  [[c]] cancelar fichero  [[x]] cancelar destino  [[+/-]] prioridad  [[q]] salir[/]");

    return new Rows(header, table, new Panel(events).Header("Últimos eventos").BorderColor(Color.Grey35).Expand(), footer);
}

void PrintSummary(EngineSnapshot snapshot, IReadOnlyList<JobResult> results, TimeSpan elapsed)
{
    var table = new Table().Border(TableBorder.Rounded).BorderColor(Color.Grey35);
    table.AddColumn("Destino");
    table.AddColumn("Modo");
    table.AddColumn(new TableColumn("Copiado").RightAligned());
    table.AddColumn(new TableColumn("Terminó").RightAligned());
    table.AddColumn(new TableColumn("Media").RightAligned());
    foreach (var t in snapshot.Targets)
    {
        table.AddRow(
            Markup.Escape(Short(t.Root, 40)),
            t.IsIsolated ? "aislado" : "compartido",
            Size(t.BytesDone),
            finishedAt.TryGetValue(t.Id, out var end) ? $"{end:mm\\:ss\\.f}" : "—",
            Speed(end.TotalSeconds > 0 ? t.BytesDone / end.TotalSeconds : 0));
    }
    AnsiConsole.Write(table);
    AnsiConsole.MarkupLineInterpolated(
        $"[bold]{results.Sum(r => r.Completed)}[/] copiados, {results.Sum(r => r.Skipped)} omitidos, [red]{results.Sum(r => r.Failed)}[/] fallidos, {results.Sum(r => r.Cancelled)} cancelados en {elapsed:hh\\:mm\\:ss\\.f} ({results.Count} tiradas).");
}

static int TargetOf(CopyEvent e) => e switch
{
    FileCompleted c => c.Transfer.TargetId,
    FileFailed f => f.Transfer.TargetId,
    FileCancelled x => x.Transfer.TargetId,
    _ => 0,
};

static string? Describe(CopyEvent e) => e switch
{
    FileCompleted c => $"[green]✓[/] {Markup.Escape(Path.GetFileName(c.Transfer.DestinationPath))} [grey]→ {Markup.Escape(Short(Path.GetDirectoryName(c.Transfer.DestinationPath) ?? "", 40))}[/]",
    FileFailed f => $"[red]✕[/] {Markup.Escape(Path.GetFileName(f.Transfer.DestinationPath))}: {Markup.Escape(f.Reason)}",
    FileRetrying r => $"[yellow]↻[/] {Markup.Escape(Path.GetFileName(r.Transfer.DestinationPath))} reintento {r.Attempt}: {Markup.Escape(r.Reason)}",
    FileRequeued q => $"[mediumpurple2]⇢[/] {Markup.Escape(Path.GetFileName(q.Transfer.DestinationPath))}: {Markup.Escape(q.Reason)}",
    FileCancelled x => $"[grey]⊘ {Markup.Escape(Path.GetFileName(x.Transfer.DestinationPath))} cancelado[/]",
    FileSkipped s => $"[grey]= {Markup.Escape(Path.GetFileName(s.Transfer.DestinationPath))}: {Markup.Escape(s.Reason)}[/]",
    ItemFailed i => $"[red]✕[/] {Markup.Escape(Short(i.Path, 50))}: {Markup.Escape(i.Reason)}",
    TargetDisconnected d => $"[red]⏏[/] destino {d.TargetId} desconectado: su trabajo espera a que vuelva",
    TargetReconnected r => $"[green]⏎[/] destino {r.TargetId} reconectado ({Markup.Escape(r.How)}): continúa",
    ReconnectAmbiguous a => $"[yellow]?[/] un dispositivo podría ser de varias sesiones ({string.Join(", ", a.CandidateTargetIds)}): decide tú",
    DuplicateIdentity d => $"[yellow]![/] el destino {d.NewTargetId} tiene los mismos datos que el {d.ExistingTargetId}",
    _ => null,
};

static string Bar(double percent, int width, string color)
{
    var full = (int)Math.Round(percent / 100 * width);
    return $"[{color}]{new string('█', full)}[/][grey23]{new string('░', width - full)}[/]";
}

static string Size(long bytes) => bytes switch
{
    >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
    >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
    >= 1L << 10 => $"{bytes / (double)(1L << 10):0} KB",
    _ => $"{bytes} B",
};

static string Speed(double bytesPerSecond) => bytesPerSecond <= 0 ? "[grey]—[/]" : $"{Size((long)bytesPerSecond)}/s";

// Carpeta y su padre ("@LEX_1TB/xcopy-prueba"), para distinguir destinos con el mismo nombre.
static string Name(string root)
{
    var name = Path.GetFileName(root);
    if (name.Length == 0) return root;
    var parent = Path.GetFileName(Path.GetDirectoryName(root) ?? "");
    return parent.Length == 0 ? name : $"{parent}/{name}";
}

static string Short(string text, int max) => text.Length <= max ? text : "…" + text[^(max - 1)..];

internal sealed record TargetArg(string Path, bool Isolated);

internal sealed record Arguments(string? Source, List<TargetArg> Targets, int? RamMb, int? ChunkMb, bool Bench, bool Throwing,
    int? Small = null, bool Unbuffered = false, int? Writers = null)
{
    public static Arguments? Parse(string[] args)
    {
        var positional = new List<string>();
        int? ram = null, chunk = null, small = null, writers = null;
        bool bench = false, throwing = false, unbuffered = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--ram" when i + 1 < args.Length && int.TryParse(args[i + 1], out var r): ram = r; i++; break;
                case "--chunk" when i + 1 < args.Length && int.TryParse(args[i + 1], out var c): chunk = c; i++; break;
                case "--bench": bench = true; break;
                case "--small" when i + 1 < args.Length && int.TryParse(args[i + 1], out var n): small = n; i++; break;
                case "--writers" when i + 1 < args.Length && int.TryParse(args[i + 1], out var w): writers = w; i++; break;
                case "--unbuffered": unbuffered = true; break;
                case "--tirar": throwing = true; break;
                default: positional.Add(args[i]); break;
            }
        }

        var targetArgs = throwing ? positional : positional.Skip(1).ToList();
        if (targetArgs.Count == 0 || (!throwing && positional.Count < 2) || (throwing && bench)) return null;
        var targets = targetArgs
            .Select(p => p.StartsWith("iso:", StringComparison.OrdinalIgnoreCase)
                ? new TargetArg(p[4..], true) : new TargetArg(p, false))
            .ToList();
        return new Arguments(throwing ? null : positional[0], targets, ram, chunk, bench, throwing, small, unbuffered, writers);
    }
}

/// <summary>
/// Entiende lo que pega Terminal al arrastrar desde el Finder: una o varias rutas separadas por
/// espacios, con los espacios internos escapados (<c>/Mis\ Series/</c>) o entre comillas.
/// </summary>
internal static class DroppedPaths
{
    public static List<string> Parse(string text)
    {
        var paths = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote is null && c == '\\' && i + 1 < text.Length) { current.Append(text[++i]); continue; }
            if (c is '\'' or '"')
            {
                if (quote is null) { quote = c; continue; }
                if (quote == c) { quote = null; continue; }
            }
            if (quote is null && char.IsWhiteSpace(c))
            {
                Flush();
                continue;
            }
            current.Append(c);
        }
        Flush();
        return paths;

        void Flush()
        {
            if (current.Length == 0) return;
            var path = current.ToString();
            if (path.StartsWith('~'))
                path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..];
            paths.Add(path);
            current.Clear();
        }
    }
}
