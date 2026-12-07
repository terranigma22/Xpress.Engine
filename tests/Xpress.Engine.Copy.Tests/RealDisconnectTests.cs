using System.Diagnostics;

namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Desconexión de verdad: un disco virtual (imagen exFAT en macOS con hdiutil, VHD en Windows con
/// diskpart) se desconecta a la fuerza a mitad de copia y se vuelve a conectar. Todo tiene que
/// quedar copiado, sin fallidos, sin .xpart y sin ningún fichero retenido por el engine.
/// Solo corre con XPRESS_REAL_DISCONNECT=1 (Windows necesita administrador).
/// </summary>
public sealed class RealDisconnectTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(180);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static bool Enabled => Environment.GetEnvironmentVariable("XPRESS_REAL_DISCONNECT") == "1"
        && (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Forced_unplug_in_the_middle_of_a_copy_loses_nothing_and_holds_no_file(bool isolated)
    {
        Assert.SkipUnless(Enabled, "Solo con XPRESS_REAL_DISCONNECT=1 en macOS o Windows.");
        using var src = new TempDir("src");
        for (var i = 0; i < 12; i++) src.File($"Show/e{i:00}.bin", 6 * 1024 * 1024, seed: i);
        var show = Path.Combine(src.Path, "Show");

        Diag.Line($"=== {(isolated ? "aislado" : "compartido")} ===");
        await using var disk = await VirtualDisk.CreateAsync(isolated ? "XPISO" : "XPSHR");
        Diag.Line($"disco en {disk.Root}");
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 1024 * 1024 }, new EngineServices { Io = io });
        await using var log = await EventLog.StartAsync(engine);
        var config = isolated ? new TargetConfig { Read = Read.Isolated(chunk: 1024 * 1024, maxRam: 8 * 1024 * 1024) } : new TargetConfig();
        var target = engine.AddTarget(disk.Root, config);

        // Lento a propósito (unos 7 s en total): el disco virtual escribe al instante y diskpart tarda
        // casi 2 s en desconectarlo; así la desconexión pilla la copia a medias.
        io.BeforeWrite = (_, _) => Task.Delay(100);
        var unplugged = 0;
        io.OnStarted = info =>
        {
            if (info.TargetId == target.Id && Interlocked.Increment(ref unplugged) == 4)
                _ = Task.Run(async () =>
                {
                    Diag.Line($"desconectando (fichero {info.SourcePath})");
                    try { await disk.DetachAsync(); Diag.Line($"desconectado; raíz existe={Directory.Exists(disk.Root)}"); }
                    catch (Exception e) { Diag.Line($"FALLÓ la desconexión: {e}"); }
                });
        };

        var job = engine.Copy([show], [target]);
        try
        {
            await WaitUntilAsync(() => !target.IsConnected, "el engine lo da por desconectado", TimeSpan.FromSeconds(60));
        }
        finally
        {
            Diag.Line(engine.DebugState());
            foreach (var e in log.All()) Diag.Line($"evento: {e}");
        }
        Assert.Empty(log.Of<FileFailed>());

        var root = await disk.AttachAsync();
        Diag.Line($"reconectado en {root}");
        // El cliente registra el dispositivo que aparece, como siempre: la marca lo reconoce.
        if (!target.IsConnected) Assert.Same(target, engine.AddTarget(root));

        try
        {
            await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single() is { FilesDone: 12, FilesFailed: 0 },
                "todo copiado", Timeout);
        }
        finally
        {
            Diag.Line(engine.DebugState());
            foreach (var e in log.All()) Diag.Line($"evento: {e}");
        }
        await job.Completion.WaitAsync(Timeout, Ct);
        // macOS deja sus «._» (atributos extendidos) en exFAT, como al copiar con el Finder: no son de la copia.
        foreach (var dot in Directory.EnumerateFiles(target.Root, "._*", SearchOption.AllDirectories)) File.Delete(dot);
        Assertions.SameTree(show, Path.Combine(target.Root, "Show"));
        Assertions.NoPartials(target.Root);
        Assert.Empty(log.Of<FileFailed>());

        // Ningún fichero retenido: se pueden abrir en exclusiva y borrar.
        foreach (var file in Directory.EnumerateFiles(Path.Combine(target.Root, "Show")))
        {
            using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            File.Delete(file);
        }
    }

    /// <summary>
    /// Traza al momento en un fichero (XPRESS_DIAG_DIR o temp), para saber qué pasó aunque el
    /// proceso se caiga. También recoge excepciones no controladas.
    /// </summary>
    private static class Diag
    {
        private static readonly Lock Sync = new();
        private static readonly string File = Path.Combine(
            Environment.GetEnvironmentVariable("XPRESS_DIAG_DIR") ?? Path.GetTempPath(), "real-disconnect.log");

        static Diag()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Line($"NO CONTROLADA: {e.ExceptionObject}");
            TaskScheduler.UnobservedTaskException += (_, e) => Line($"TAREA NO OBSERVADA: {e.Exception}");
        }

        public static void Line(string text)
        {
            var line = $"{DateTime.Now:HH:mm:ss.fff} {text}";
            lock (Sync) System.IO.File.AppendAllText(File, line + Environment.NewLine);
            try { TestContext.Current.TestOutputHelper?.WriteLine(line); } catch (InvalidOperationException) { }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what, TimeSpan limit)
    {
        var until = DateTime.UtcNow + limit;
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"No se cumplió: {what}");
            await Task.Delay(50, Ct);
        }
    }

    /// <summary>Un disco virtual que se conecta y desconecta de verdad.</summary>
    private sealed class VirtualDisk : IAsyncDisposable
    {
        private readonly string _image;
        private readonly string _label;

        private VirtualDisk(string image, string label)
        {
            _image = image;
            _label = label;
        }

        public string Root { get; private set; } = "";

        public static async Task<VirtualDisk> CreateAsync(string label)
        {
            var dir = Path.Combine(Path.GetTempPath(), "xcopy-disks");
            Directory.CreateDirectory(dir);
            var disk = new VirtualDisk(Path.Combine(dir, $"{label}-{Guid.NewGuid():N}" + (OperatingSystem.IsWindows() ? ".vhdx" : ".dmg")), label);
            if (OperatingSystem.IsMacOS())
                await RunAsync("hdiutil", "create", "-size", "200m", "-fs", "ExFAT", "-volname", label, "-o", disk._image);
            else
                await DiskPartAsync($"create vdisk file=\"{disk._image}\" maximum=200 type=expandable",
                    $"select vdisk file=\"{disk._image}\"", "attach vdisk", "create partition primary",
                    $"format fs=exfat quick label={label}", "assign");
            disk.Root = OperatingSystem.IsMacOS() ? await disk.AttachAsync() : await disk.FindRootAsync();
            return disk;
        }

        public async Task<string> AttachAsync()
        {
            if (OperatingSystem.IsMacOS())
            {
                await RunAsync("hdiutil", "attach", _image, "-nobrowse");
                Root = $"/Volumes/{_label}";
                return Root;
            }
            await DiskPartAsync($"select vdisk file=\"{_image}\"", "attach vdisk");
            return await FindRootAsync();
        }

        /// <summary>Desconexión a la fuerza, con ficheros abiertos, como tirar del cable.</summary>
        public Task DetachAsync() => OperatingSystem.IsMacOS()
            ? RunAsync("hdiutil", "detach", Root, "-force")
            : DiskPartAsync($"select vdisk file=\"{_image}\"", "detach vdisk");

        private async Task<string> FindRootAsync()
        {
            for (var i = 0; i < 100; i++)
            {
                var drive = DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady && d.VolumeLabel == _label);
                if (drive is not null) return Root = drive.RootDirectory.FullName;
                await Task.Delay(100);
            }
            throw new InvalidOperationException($"No apareció la unidad {_label}.");
        }

        public async ValueTask DisposeAsync()
        {
            try { await DetachAsync(); } catch { /* ya estaba desconectado */ }
            try { File.Delete(_image); } catch { /* se queda en temp */ }
        }

        private static Task DiskPartAsync(params string[] commands)
        {
            var script = Path.GetTempFileName();
            File.WriteAllLines(script, commands);
            Diag.Line("diskpart: " + string.Join(" | ", commands));
            return RunAsync("diskpart", "/s", script);
        }

        private static async Task RunAsync(string file, params string[] args)
        {
            var info = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) info.ArgumentList.Add(a);
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Diag.Line($"{file} {string.Join(' ', args)} → {process.ExitCode}\n{(await output).Trim()}\n{(await error).Trim()}");
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"{file} {string.Join(' ', args)} → {process.ExitCode}: {await output} {await error}");
        }
    }
}
