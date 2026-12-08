namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// El progreso que se ve tras fallos y desconexiones: mientras queda algo por copiar nunca puede
/// parecer terminado (100 %, o lo copiado igual o por encima del total), y al terminar cuadra.
/// </summary>
public sealed class ProgressAfterFailureTests
{
    // Fallan y se desconectan a mitad de fichero (por trozos): los pequeños van por el lector.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var limit = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!condition())
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException($"No se cumplió: {what}");
            await Task.Delay(10, Ct);
        }
    }

    /// <summary>Mira la foto cada pocos ms y apunta cualquier momento en que lo pendiente parezca terminado.</summary>
    private sealed class Watcher : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        public List<string> Problems { get; } = [];

        public Watcher(CopyEngine engine)
        {
            _loop = Task.Run(async () =>
            {
                while (!_stop.IsCancellationRequested)
                {
                    foreach (var t in engine.GetSnapshot().Targets)
                    {
                        var open = t.FilesDone < t.FilesTotal || t.FilesRecopying > 0 || t.Running.Count > 0;
                        var where = $"hechos {t.FilesDone}/{t.FilesTotal} fallidos {t.FilesFailed} en curso {t.Running.Count} " +
                                    $"bytes {t.BytesDone}/{t.BytesTotal} progreso {t.ProgressDone}/{t.ProgressTotal}";
                        if (t.BytesDone > t.BytesTotal) Add($"entregado por encima del total: {where}");
                        if (t.ProgressDone > t.ProgressTotal) Add($"progreso por encima del total: {where}");
                        // Escrito entero y aún cerrándose (volcado y renombrado): las cifras llegan al total, el % no.
                        var finishing = t.Running.Any(r => r.BytesWritten == r.Length);
                        if (open && t.Percent >= 100) Add($"100 % con trabajo: {where}");
                        if (open && !finishing && t.ProgressTotal > 0 && t.ProgressDone >= t.ProgressTotal) Add($"parece terminado con trabajo: {where}");
                        if (t.Running.Any(r => r.BytesWritten > r.Length)) Add($"fichero por encima de su tamaño: {where}");
                    }
                    try { await Task.Delay(3, _stop.Token); } catch (OperationCanceledException) { }
                }
            });
        }

        private void Add(string problem)
        {
            lock (Problems) if (Problems.Count < 20) Problems.Add(problem);
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _loop;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unplugging_mid_copy_never_looks_finished_while_there_is_work(bool isolated)
    {
        using var src = new TempDir("src");
        using var b = new TempDir("b");
        for (var i = 0; i < 6; i++) src.File($"Show/e{i}.bin", 1024 * 1024, seed: i);
        var show = Path.Combine(src.Path, "Show");

        var probe = new FakeDeviceProbe();
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { DeviceProbe = probe, Io = io });
        var tb = engine.AddTarget(b.Path, new TargetConfig { Read = isolated ? Read.Isolated(chunk: 64.KB(), maxRam: 1.MB()) : Read.Shared(), SmallFiles = SmallFileCopy.Shared });
        var unplugged = new bool[1];
        probe.Unplug(tb, () => Volatile.Read(ref unplugged[0]));
        var writes = 0;
        io.BeforeWrite = async (_, _) =>
        {
            await Task.Delay(5);
            if (Interlocked.Increment(ref writes) == 40) Volatile.Write(ref unplugged[0], true);   // a mitad del 3.º
            if (Volatile.Read(ref unplugged[0])) throw new IOException("El dispositivo no está listo.");
        };
        await using var watcher = new Watcher(engine);

        var job = engine.Copy([show], [tb]);
        await WaitUntilAsync(() => !tb.IsConnected, "desconectado");
        await Task.Delay(300, Ct);
        Volatile.Write(ref unplugged[0], false);
        await job.Completion.WaitAsync(Timeout, Ct);
        await Task.Delay(50, Ct);

        Assert.Empty(watcher.Problems);
        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal((6, 6, 0), (t.FilesDone, t.FilesTotal, t.FilesFailed));
        Assert.Equal(t.BytesTotal, t.BytesDone);
        Assert.Equal(t.ProgressTotal, t.ProgressDone);
        Assert.Equal(100, t.Percent);
        Assertions.SameTree(show, Path.Combine(b.Path, "Show"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_files_copied_again_never_look_finished_while_they_copy(bool isolated)
    {
        using var src = new TempDir("src");
        using var b = new TempDir("b");
        for (var i = 0; i < 5; i++) src.File($"Show/e{i}.bin", 1024 * 1024, seed: i);
        var show = Path.Combine(src.Path, "Show");

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { Io = io });
        engine.Timings.DeviceProbeWindow = TimeSpan.FromMilliseconds(50);
        var tb = engine.AddTarget(b.Path, new TargetConfig { Read = isolated ? Read.Isolated(chunk: 64.KB(), maxRam: 1.MB()) : Read.Shared(), SmallFiles = SmallFileCopy.Shared });
        var failing = new bool[] { true };
        var writes = 0;
        io.BeforeWrite = async (_, _) =>
        {
            await Task.Delay(3);
            // Fallan a medias dos ficheros (escrituras 10 y 50).
            var n = Interlocked.Increment(ref writes);
            if (Volatile.Read(ref failing[0]) && n is 10 or 50) throw new IOException("Error de E/S.");
        };
        await using var watcher = new Watcher(engine);

        var job = engine.Copy([show], [tb], new CopyOptions { Retries = 0 });
        var first = await job.Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(2, first.Failed);
        var s = engine.GetSnapshot().Targets.Single();
        Assert.True(s.ProgressDone <= s.ProgressTotal);

        Volatile.Write(ref failing[0], false);
        tb.RetryFailed();   // «Copiar ficheros con errores»
        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single() is { FilesDone: 5, FilesFailed: 0, Running.Count: 0 }, "se copian los fallidos");
        await Task.Delay(50, Ct);

        Assert.Empty(watcher.Problems);
        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal(t.BytesTotal, t.BytesDone);
        Assert.Equal(t.ProgressTotal, t.ProgressDone);
        Assertions.SameTree(show, Path.Combine(b.Path, "Show"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Copy_delete_on_the_device_and_copy_again_ends_clean(bool isolated, bool unplug)
    {
        using var src = new TempDir("src");
        using var b = new TempDir("b");
        for (var i = 0; i < 6; i++) src.File($"Show/e{i}.bin", 1024 * 1024, seed: i);
        var show = Path.Combine(src.Path, "Show");

        var probe = new FakeDeviceProbe();
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { DeviceProbe = probe, Io = io });
        engine.Timings.DeviceProbeWindow = TimeSpan.FromMilliseconds(50);
        var tb = engine.AddTarget(b.Path, new TargetConfig { Read = isolated ? Read.Isolated(chunk: 64.KB(), maxRam: 1.MB()) : Read.Shared(), SmallFiles = SmallFileCopy.Shared });
        await engine.Copy([show], [tb]).Completion.WaitAsync(Timeout, Ct);

        // Se borra todo en el dispositivo y se vuelve a tirar.
        Directory.Delete(Path.Combine(b.Path, "Show"), recursive: true);
        var unplugged = new bool[1];
        probe.Unplug(tb, () => Volatile.Read(ref unplugged[0]));
        var writes = 0;
        io.BeforeWrite = async (_, _) =>
        {
            await Task.Delay(3);
            if (unplug && Interlocked.Increment(ref writes) == 40) Volatile.Write(ref unplugged[0], true);
            if (Volatile.Read(ref unplugged[0])) throw new IOException("El dispositivo no está listo.");
        };
        await using var watcher = new Watcher(engine);
        var job = engine.Copy([show], [tb]);
        await job.WhenPlanned.WaitAsync(Timeout, Ct);
        // Se ve como una copia nueva de los mismos 6: el total se sabe desde el principio (no crece) y
        // lo hecho vuelve a empezar. No están en el dispositivo: no hay nada que reemplazar.
        var start = engine.GetSnapshot().Targets.Single();
        Assert.Equal(6 * 1024 * 1024, start.ProgressTotal);
        Assert.Equal(6, start.FilesTotal);
        Assert.True(start.ProgressDone < 2 * 1024 * 1024, $"empieza casi en 0: {start.ProgressDone}");
        Assert.Equal(0, start.FilesRecopying);
        if (unplug)
        {
            await WaitUntilAsync(() => !tb.IsConnected, "desconectado");
            await Task.Delay(200, Ct);
            Volatile.Write(ref unplugged[0], false);
        }
        var result = await job.Completion.WaitAsync(Timeout, Ct);
        await Task.Delay(50, Ct);

        Assert.Equal(6, result.Completed);
        Assert.Empty(watcher.Problems);
        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal((6, 6, 6, 0, 0), (t.FilesDone, t.FilesTotal, t.FilesRecopied, t.FilesRecopying, t.Running.Count));
        Assert.Equal(t.ProgressTotal, t.ProgressDone);
        Assert.Equal(100, t.Percent);
        Assertions.SameTree(show, Path.Combine(b.Path, "Show"));
    }
}
