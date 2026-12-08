namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Los ficheros pequeños, como la suite: cada destino copia él mismo los suyos, enteros, de uno en uno y
/// en orden, sin pasar por el lector (<see cref="SmallFileCopy.Direct"/>). Con <see cref="SmallFileCopy.Shared"/>,
/// por el lector como los grandes. Solo en discos compartidos: los teléfonos y las memorias aisladas leen y
/// escriben siempre por su cuenta.
/// </summary>
public sealed class SmallFileCopyTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Show(TempDir src, int files, int size = 40_000)
    {
        for (var i = 0; i < files; i++) src.File($"Show/f{i:D2}.bin", size + i * 100, seed: i + 1);
        return Path.Combine(src.Path, "Show");
    }

    private static List<string> InOrder(int files) => [.. Enumerable.Range(0, files).Select(i => $"f{i:D2}.bin")];

    private static void InterlockedMax(ref int location, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref location)) < value && Interlocked.CompareExchange(ref location, value, seen) != seen) { }
    }

    /// <summary>Copia a dos destinos y cuenta lecturas del origen y escrituras a la vez por destino.</summary>
    private static async Task<(int Reads, int MaxAtOnce, List<string> Completed)> CopyAsync(TargetConfig config, int files, int size = 40_000)
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var show = Show(src, files, size);
        var reads = 0;
        var max = 0;
        var atOnce = new Dictionary<int, int>();
        var io = new FakeEngineIo
        {
            BeforeRead = (_, _) => { Interlocked.Increment(ref reads); return Task.CompletedTask; },
            BeforeWrite = async (target, _) =>
            {
                int now;
                lock (atOnce) now = atOnce[target.Id] = atOnce.GetValueOrDefault(target.Id) + 1;
                InterlockedMax(ref max, now);
                try { await Task.Delay(5, Ct); }
                finally { lock (atOnce) atOnce[target.Id]--; }
            },
        };
        await using var engine = CopyEngine.Create(null, new EngineServices { Io = io });
        await using var log = await EventLog.StartAsync(engine);
        var ta = engine.AddTarget(a.Path, config);
        var tb = engine.AddTarget(b.Path, config);
        var job = engine.Copy([show], [ta, tb], new CopyOptions { Structure = Structure.KeepFolder });
        Assert.Equal(new JobResult(files * 2, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        await log.WaitForAsync(e => log.Of<FileCompleted>().Count() == files * 2);

        foreach (var dst in new[] { a, b })
        {
            Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));
            Assert.Empty(Directory.EnumerateFiles(dst.Path, "*.xpart", SearchOption.AllDirectories));
            // La fecha del origen, también en los copiados enteros.
            foreach (var file in Directory.EnumerateFiles(show))
                Assert.Equal(File.GetLastWriteTimeUtc(file), File.GetLastWriteTimeUtc(Path.Combine(dst.Path, "Show", Path.GetFileName(file))));
        }
        var completed = log.Of<FileCompleted>().Where(e => e.Transfer.TargetId == ta.Id)
            .Select(e => Path.GetFileName(e.Transfer.DestinationPath)).ToList();
        return (reads, max, completed);
    }

    [Fact]
    public async Task By_default_each_target_copies_its_small_files_whole_one_after_another_in_order()
    {
        var (reads, max, completed) = await CopyAsync(new TargetConfig(), 10);
        // Cada destino lee su copia: una lectura entera por fichero y destino, ninguna a trozos.
        Assert.Equal(20, reads);
        Assert.Equal(1, max);
        Assert.Equal(InOrder(10), completed);
    }

    [Fact]
    public async Task Shared_small_files_are_read_once_for_every_target()
    {
        var (reads, max, completed) = await CopyAsync(new TargetConfig { SmallFiles = SmallFileCopy.Shared }, 10);
        Assert.Equal(10, reads);
        Assert.Equal(1, max);
        Assert.Equal(InOrder(10), completed);
    }

    [Fact]
    public async Task Files_above_the_limit_go_through_the_reader_even_with_direct_copy()
    {
        var (reads, _, completed) = await CopyAsync(new TargetConfig { SmallFileLimit = 1_000 }, 6);
        Assert.Equal(6, reads);   // trozo de 1 MB: una lectura por fichero, para los dos destinos
        Assert.Equal(InOrder(6), completed);
    }

    /// <summary>Envuelve un driver y cuenta las copias enteras que le piden.</summary>
    private sealed class CountingDriver(ITargetDriver inner) : ITargetDriver
    {
        private int _copies;
        public int Copies => Volatile.Read(ref _copies);
        public string Root => inner.Root;
        public TargetDriverCapabilities Capabilities => inner.Capabilities;
        public bool RootExists() => inner.RootExists();
        public bool Responds() => inner.Responds();
        public long? FreeSpace() => inner.FreeSpace();
        public IReadOnlyList<TargetFileStat?> Stat(IReadOnlyList<string> paths) => inner.Stat(paths);
        public ITargetPart OpenPart(TargetPartRequest request, Action<string>? abandoned = null) => inner.OpenPart(request, abandoned);
        public ValueTask<ITargetPart> CopyPartAsync(TargetPartRequest request, string sourcePath, Action<string>? abandoned, CancellationToken ct)
        {
            Interlocked.Increment(ref _copies);
            return inner.CopyPartAsync(request, sourcePath, abandoned, ct);
        }
        public bool DeletePart(string path) => inner.DeletePart(path);
        public Guid? ReadMarker() => inner.ReadMarker();
        public void WriteMarker(Guid sessionId) => inner.WriteMarker(sessionId);
        public void DeleteMarker() => inner.DeleteMarker();
    }

    private static async Task<int> CountCopiesAsync(ITargetDriver inner, TargetConfig config, int files)
    {
        using var src = new TempDir("src");
        var show = Show(src, files);
        await using var engine = CopyEngine.Create();
        var driver = new CountingDriver(inner);
        var target = engine.AddTarget(driver, config);
        var job = engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder });
        Assert.Equal(new JobResult(files, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        return driver.Copies;
    }

    [Fact]
    public async Task Direct_copy_works_on_unbuffered_targets()
    {
        var (_, max, unbuffered) = await CopyAsync(new TargetConfig { WriteMode = WriteMode.Unbuffered }, 8);
        Assert.Equal(1, max);
        Assert.Equal(InOrder(8), unbuffered);
    }

    [Fact]
    public async Task Isolated_targets_keep_their_own_reading_and_writing()
    {
        using var dst = new TempDir("dst");
        Assert.Equal(6, await CountCopiesAsync(new FileSystemTargetDriver(dst.Path), new TargetConfig(), 6));
        using var iso = new TempDir("iso");
        Assert.Equal(0, await CountCopiesAsync(new FileSystemTargetDriver(iso.Path), new TargetConfig { Read = Read.Isolated() }, 6));
        Assertions.SameTree(Path.Combine(dst.Path, "Show"), Path.Combine(iso.Path, "Show"));
    }

    [Fact]
    public async Task Phones_never_use_direct_copy()
    {
        var phone = new FakeMtpDriver();
        Assert.Equal(0, await CountCopiesAsync(phone, new TargetConfig { WriteMode = WriteMode.Buffered }, 5));
        Assert.Equal(5, phone.Files.Count(f => !f.Key.EndsWith(".xpart", StringComparison.Ordinal)));
        Assert.Empty(phone.Violations);
    }

    [Fact]
    public async Task Files_already_read_and_waiting_for_their_turn_are_not_shown_as_copying()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src, 12);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var io = new FakeEngineIo { BeforeWrite = (_, _) => release.Task };
        await using var engine = CopyEngine.Create(null, new EngineServices { Io = io });
        var target = engine.AddTarget(dst.Path, new TargetConfig { SmallFiles = SmallFileCopy.Shared });
        var job = engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder });
        // El lector se adelanta (cabe todo en RAM) mientras el primero no puede escribir.
        var deadline = DateTime.UtcNow + Timeout;
        while (target.GetWork().Count(w => w.State == WorkState.Copying) == 0 && DateTime.UtcNow < deadline) await Task.Delay(10, Ct);
        await Task.Delay(200, Ct);
        Assert.Equal(1, target.GetWork().Count(w => w.State == WorkState.Copying));
        release.SetResult();
        Assert.Equal(new JobResult(12, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
    }

    [Fact]
    public async Task A_failed_direct_copy_is_retried_and_leaves_no_partial()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src, 8);
        var writes = 0;
        var io = new FakeEngineIo
        {
            BeforeWrite = (_, _) => Interlocked.Increment(ref writes) is 3 or 6 ? throw new IOException("Error de E/S.") : Task.CompletedTask,
        };
        await using var engine = CopyEngine.Create(null, new EngineServices { Io = io });
        var target = engine.AddTarget(dst.Path);
        var job = engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder });
        Assert.Equal(new JobResult(8, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));
        Assertions.NoPartials(dst.Path);
    }

    [Fact]
    public async Task Unplugging_while_copying_small_files_keeps_the_session_and_finishes_on_return()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src, 20);
        var probe = new FakeDeviceProbe();
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(null, new EngineServices { DeviceProbe = probe, Io = io });
        var target = engine.AddTarget(dst.Path);
        var unplugged = new bool[1];
        probe.Unplug(target, () => Volatile.Read(ref unplugged[0]));
        var writes = 0;
        io.BeforeWrite = async (_, _) =>
        {
            await Task.Delay(2, Ct);
            if (Interlocked.Increment(ref writes) == 6) Volatile.Write(ref unplugged[0], true);
            if (Volatile.Read(ref unplugged[0])) throw new IOException("El dispositivo no está listo.");
        };
        var job = engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder });
        var limit = DateTime.UtcNow + Timeout;
        while (target.IsConnected && DateTime.UtcNow < limit) await Task.Delay(10, Ct);
        Assert.False(target.IsConnected);
        Volatile.Write(ref unplugged[0], false);
        Assert.Equal(new JobResult(20, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));
        Assertions.NoPartials(dst.Path);
    }

    [Fact]
    public async Task Cancelling_while_copying_small_files_ends_clean()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src, 30);
        var io = new FakeEngineIo { BeforeWrite = (_, _) => Task.Delay(10, Ct) };
        await using var engine = CopyEngine.Create(null, new EngineServices { Io = io });
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(dst.Path);
        var job = engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder });
        await log.WaitForAsync(e => log.Of<FileCompleted>().Count() >= 3);
        job.Cancel();
        var result = await job.Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(30, result.Completed + result.Cancelled);
        Assert.True(result.Cancelled > 0);
        Assertions.NoPartials(dst.Path);
        // Lo que tiene su nombre final está entero.
        foreach (var file in Directory.EnumerateFiles(Path.Combine(dst.Path, "Show")))
            Assertions.SameFile(Path.Combine(show, Path.GetFileName(file)), file);
    }

    [Fact]
    public async Task Defaults_and_impossible_settings()
    {
        using var dst = new TempDir("dst");
        await using var engine = CopyEngine.Create();
        Assert.Throws<ArgumentException>(() => engine.AddTarget(dst.Path, new TargetConfig { SmallFileLimit = 0 }));
        Assert.Empty(engine.Targets);
        Assert.Equal(SmallFileCopy.Direct, new TargetConfig().SmallFiles);
        Assert.Equal(1.MB(), new TargetConfig().SmallFileLimit);
    }
}
