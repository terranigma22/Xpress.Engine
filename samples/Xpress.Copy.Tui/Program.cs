using System.Collections.Concurrent;
using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Rendering;
using Xpress.Copy;

// xcopy-tui <origen> <destino> [iso:<destino> ...] [--ram MB] [--chunk MB] [--bench]
//   iso:<destino>  ese destino lee aislado (memorias USB, teléfonos)
//   --ram MB       RAM para el reparto compartido (por defecto 512)
//   --chunk MB     trozo del lector compartido (por defecto 7)
//   --bench        sin interfaz: copia y muestra tiempos y velocidades

var parsed = Arguments.Parse(args);
if (parsed is null)
{
    AnsiConsole.MarkupLine("[bold]Uso:[/] xcopy-tui <origen> <destino> [[iso:<destino> ...]] [[--ram MB]] [[--chunk MB]] [[--bench]]");
    return 1;
}

var engineOptions = parsed.RamMb is int ram ? new EngineOptions { SharedRam = ram.MB() } : new EngineOptions();
await using var engine = CopyEngine.Create(engineOptions);

List<Target> targets;
try
{
    targets = [.. parsed.Targets.Select(t => t.Isolated
        ? engine.AddTarget(t.Path, new TargetConfig { Read = Read.Isolated() })
        : engine.AddTarget(t.Path))];
}
catch (Exception e) when (e is ArgumentException or DirectoryNotFoundException or InvalidOperationException)
{
    AnsiConsole.MarkupLineInterpolated($"[red]{e.Message}[/]");
    return 1;
}

var source = Source.Paths(parsed.Source);
if (parsed.ChunkMb is int chunk) source = source with { Chunk = chunk.MB() };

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
            if (Describe(events.Current) is { } line)
            {
                log.Enqueue(line);
                while (log.Count > 8) log.TryDequeue(out _);
            }
            next = events.MoveNextAsync();
        }
    }
    catch (OperationCanceledException) { /* salir */ }
    finally { await events.DisposeAsync(); }
});
await listening.Task;

clock.Start();
CopyJob job;
try
{
    job = engine.Copy(source, targets);
}
catch (Exception e) when (e is ArgumentException or FileNotFoundException)
{
    AnsiConsole.MarkupLineInterpolated($"[red]{e.Message}[/]");
    return 1;
}

if (parsed.Bench)
{
    var result = await job.Completion;
    clock.Stop();
    PrintSummary(engine.GetSnapshot(), result, clock.Elapsed);
    await quit.CancelAsync();
    await listener;
    return result.Failed == 0 ? 0 : 2;
}

var selected = 0;
var input = Console.IsInputRedirected ? Task.CompletedTask : Task.Run(async () =>
{
    while (!quit.IsCancellationRequested && !job.Completion.IsCompleted)
    {
        if (!Console.KeyAvailable) { await Task.Delay(30); continue; }
        var key = Console.ReadKey(intercept: true);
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
                if (running is not null) job.CancelFile(running.TransferId);
                break;
            case ConsoleKey.OemPlus or ConsoleKey.Add: target.Priority++; break;
            case ConsoleKey.OemMinus or ConsoleKey.Subtract: target.Priority--; break;
            case ConsoleKey.Q or ConsoleKey.Escape:
                job.Cancel();
                await quit.CancelAsync();
                return;
        }
    }
});

await AnsiConsole.Live(Render(engine.GetSnapshot(), selected, clock.Elapsed, finished: false))
    .AutoClear(false)
    .StartAsync(async ctx =>
    {
        while (!job.Completion.IsCompleted && !quit.IsCancellationRequested)
        {
            ctx.UpdateTarget(Render(engine.GetSnapshot(), selected, clock.Elapsed, finished: false));
            try { await Task.Delay(250, quit.Token); }
            catch (OperationCanceledException) { break; }
        }
        ctx.UpdateTarget(Render(engine.GetSnapshot(), selected, clock.Elapsed, finished: true));
    });

if (quit.IsCancellationRequested && !job.Completion.IsCompleted) job.Cancel();
var final = await job.Completion;
clock.Stop();
await quit.CancelAsync();
await Task.WhenAll(listener, input);
PrintSummary(engine.GetSnapshot(), final, clock.Elapsed);
return final.Failed == 0 ? 0 : 2;

// ───────────────────────── pintado ─────────────────────────

IRenderable Render(EngineSnapshot snapshot, int sel, TimeSpan elapsed, bool finished)
{
    var table = new Table().Border(TableBorder.Rounded).BorderColor(Color.Grey35).Expand();
    table.AddColumn(new TableColumn(" ").Width(1));
    table.AddColumn(new TableColumn("Destino").NoWrap());
    table.AddColumn(new TableColumn("Modo").NoWrap());
    table.AddColumn(new TableColumn("Progreso").NoWrap());
    table.AddColumn(new TableColumn("%").RightAligned().NoWrap());
    table.AddColumn(new TableColumn("Velocidad").RightAligned().NoWrap());
    table.AddColumn(new TableColumn("ETA").RightAligned().NoWrap());
    table.AddColumn(new TableColumn("Ficheros").RightAligned().NoWrap());
    table.AddColumn(new TableColumn("Ahora").NoWrap());

    for (var i = 0; i < snapshot.Targets.Count; i++)
    {
        var t = snapshot.Targets[i];
        var done = t.Running.Count == 0 && t.FilesDone == t.FilesTotal && t.FilesTotal + t.FilesSkipped + t.FilesFailed > 0;
        var color = t.IsPaused ? "grey" : t.FilesFailed > 0 ? "yellow" : done ? "green" : "deepskyblue1";
        var state = t.IsPaused ? "[grey]‖[/]" : done ? "[green]✓[/]" : $"[{color}]●[/]";
        var current = t.Running.FirstOrDefault();
        table.AddRow(
            new Markup(i == sel ? "[bold deepskyblue1]›[/]" : " "),
            new Markup($"{state} {Markup.Escape(Short(Name(t.Root), 24))}"),
            new Markup(t.IsIsolated ? "[mediumpurple2]aislado[/]" : "[grey]compartido[/]"),
            new Markup(Bar(t.Percent, 18, color)),
            new Markup($"{t.Percent,5:0.0}"),
            new Markup(t.IsPaused ? "[grey]pausado[/]" : Speed(t.BytesPerSecond)),
            new Markup(t.Eta is { } eta ? $"{eta:hh\\:mm\\:ss}" : "[grey]—[/]"),
            new Markup($"{t.FilesDone}/{t.FilesTotal}" + (t.FilesFailed > 0 ? $" [red]✕{t.FilesFailed}[/]" : "")
                + (t.FilesSkipped > 0 ? $" [grey]={t.FilesSkipped}[/]" : "")),
            new Markup(current is null ? "" : Markup.Escape(Short(Path.GetFileName(current.Name), 22))));
    }

    var header = new Markup(
        $"[bold]Xpress Copy Engine[/]  [grey]origen[/] [mediumpurple2]{Markup.Escape(Short(parsed.Source, 50))}[/]   " +
        $"[grey]RAM compartida[/] {Size(snapshot.SharedRamInUse)}/{Size(snapshot.SharedRamCapacity)}   " +
        $"[grey]tiempo[/] {elapsed:hh\\:mm\\:ss}");

    var events = new Rows(log.Select(l => new Markup(l)).DefaultIfEmpty(new Markup("[grey]sin eventos todavía[/]")));
    var keys = finished
        ? new Markup("[green]Terminado.[/]")
        : new Markup("[grey][[↑/↓]] elegir  [[espacio]] pausar  [[c]] cancelar fichero  [[+/-]] prioridad  [[q]] salir[/]");

    return new Rows(header, table, new Panel(events).Header("Últimos eventos").BorderColor(Color.Grey35).Expand(), keys);
}

void PrintSummary(EngineSnapshot snapshot, JobResult result, TimeSpan elapsed)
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
        $"[bold]{result.Completed}[/] copiados, {result.Skipped} omitidos, [red]{result.Failed}[/] fallidos, {result.Cancelled} cancelados en {elapsed:hh\\:mm\\:ss\\.f}.");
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

internal sealed record Arguments(string Source, List<TargetArg> Targets, int? RamMb, int? ChunkMb, bool Bench)
{
    public static Arguments? Parse(string[] args)
    {
        var positional = new List<string>();
        int? ram = null, chunk = null;
        var bench = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--ram" when i + 1 < args.Length && int.TryParse(args[i + 1], out var r): ram = r; i++; break;
                case "--chunk" when i + 1 < args.Length && int.TryParse(args[i + 1], out var c): chunk = c; i++; break;
                case "--bench": bench = true; break;
                default: positional.Add(args[i]); break;
            }
        }
        if (positional.Count < 2) return null;
        var targets = positional.Skip(1)
            .Select(p => p.StartsWith("iso:", StringComparison.OrdinalIgnoreCase)
                ? new TargetArg(p[4..], true) : new TargetArg(p, false))
            .ToList();
        return new Arguments(positional[0], targets, ram, chunk, bench);
    }
}
