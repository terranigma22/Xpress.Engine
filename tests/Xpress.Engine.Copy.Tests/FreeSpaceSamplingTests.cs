namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Cuándo se pregunta el espacio libre a un destino: como la suite, no en continuo. Solo con el
/// destino quieto (ningún parcial abierto: con uno abierto el sistema da un libre falso), como mucho
/// cada <c>FreeSpaceInterval</c>, y antes si un suceso (borrado, fin del trabajo) deja vieja la muestra.
/// </summary>
public sealed class FreeSpaceSamplingTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Una carpeta con capacidad de mentira (libre = capacidad − lo que hay dentro) que cuenta cuántas
    /// veces se le pregunta el libre y si alguna fue con un parcial abierto. Sus escrituras esperan a
    /// <see cref="Hold"/> mientras esté puesto.
    /// </summary>
    private sealed class CountingDriver(string root, long capacity) : ITargetDriver
    {
        private readonly FileSystemTargetDriver _inner = new(root);
        private int _open;
        private int _asked;
        private int _askedWhileOpen;
        public TaskCompletionSource Hold { get; set; } = CompletedHold();
        public int Asked => Volatile.Read(ref _asked);
        public int AskedWhileOpen => Volatile.Read(ref _askedWhileOpen);
        public int Open => Volatile.Read(ref _open);
        public string Root => _inner.Root;
        public TargetDriverCapabilities Capabilities => _inner.Capabilities;
        public bool RootExists() => _inner.RootExists();
        public bool Responds() => _inner.Responds();

        public long? FreeSpace()
        {
            Interlocked.Increment(ref _asked);
            if (Open > 0) Interlocked.Increment(ref _askedWhileOpen);
            return Actual();
        }

        /// <summary>El libre de verdad, sin contar como pregunta del engine.</summary>
        public long Actual()
        {
            var used = Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
                .Sum(f => { try { return new FileInfo(f).Length; } catch (IOException) { return 0; } });
            return Math.Max(0, capacity - used);
        }

        public IReadOnlyList<TargetFileStat?> Stat(IReadOnlyList<string> paths) => _inner.Stat(paths);
        public ITargetPart OpenPart(TargetPartRequest request, Action<string>? abandoned = null)
        {
            var part = _inner.OpenPart(request, abandoned);
            Interlocked.Increment(ref _open);
            return new Part(this, part);
        }
        public bool DeletePart(string path) => _inner.DeletePart(path);
        public Guid? ReadMarker() => _inner.ReadMarker();
        public void WriteMarker(Guid sessionId) => _inner.WriteMarker(sessionId);
        public void DeleteMarker() => _inner.DeleteMarker();

        private static TaskCompletionSource CompletedHold()
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            done.SetResult();
            return done;
        }

        private sealed class Part(CountingDriver owner, ITargetPart inner) : ITargetPart
        {
            private int _closed;
            public string Path => inner.Path;
            public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, long offset, CancellationToken cancellationToken)
            {
                await owner.Hold.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                await inner.WriteAsync(data, offset, cancellationToken).ConfigureAwait(false);
            }
            public async ValueTask CompleteAsync(CancellationToken cancellationToken)
            {
                try { await inner.CompleteAsync(cancellationToken).ConfigureAwait(false); }
                finally { Close(); }
            }
            public async ValueTask<bool> AbortAsync()
            {
                try { return await inner.AbortAsync().ConfigureAwait(false); }
                finally { Close(); }
            }
            private void Close()
            {
                if (Interlocked.Exchange(ref _closed, 1) == 0) Interlocked.Decrement(ref owner._open);
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var limit = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException($"No se cumplió: {what}");
            await Task.Delay(20, Ct);
        }
    }

    private static CopyEngine CreateEngine(TimeSpan interval)
    {
        var engine = CopyEngine.Create(new EngineOptions { TelemetryInterval = TimeSpan.FromMilliseconds(20) });
        engine.Timings.FreeSpaceInterval = interval;
        return engine;
    }

    [Fact]
    public void By_default_free_space_is_asked_at_most_every_five_seconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), new Xpress.Engine.Copy.Internal.EngineTimings().FreeSpaceInterval);
    }

    [Fact]
    public async Task Free_space_is_never_asked_while_a_file_is_being_written()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var file = src.File("big.bin", 4_000_000);
        var driver = new CountingDriver(dst.Path, 100_000_000)
        {
            Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        await using var engine = CreateEngine(TimeSpan.FromMilliseconds(20));
        var target = engine.AddTarget(driver);

        var job = engine.Copy([file], [target]);
        await WaitUntilAsync(() => driver.Open > 0, "se abre el parcial");
        var before = engine.GetSnapshot().Targets.Single();
        // Muchos pulsos con el parcial abierto: ninguno pregunta.
        await Task.Delay(400, Ct);
        Assert.Equal(0, driver.AskedWhileOpen);
        var during = engine.GetSnapshot().Targets.Single();
        // Sin muestras nuevas, el libre al terminar no baila.
        Assert.Equal(before.FreeAfter, during.FreeAfter);

        var askedBefore = driver.Asked;
        driver.Hold.SetResult();
        await job.Completion.WaitAsync(Timeout, Ct);
        // Al quedar quieto, sí: el libre real con el fichero ya en el disco.
        await WaitUntilAsync(() => driver.Asked > askedBefore, "se pregunta al terminar");
        Assert.Equal(0, driver.AskedWhileOpen);
        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single().FreeBytes == driver.Actual(), "el libre cuadra con el disco");
    }

    [Fact]
    public async Task A_quiet_target_is_asked_at_most_once_per_interval()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var file = src.File("a.bin", 2_000_000);
        var driver = new CountingDriver(dst.Path, 100_000_000);
        await using var engine = CreateEngine(TimeSpan.FromHours(1));
        var target = engine.AddTarget(driver);

        await engine.Copy([file], [target]).Completion.WaitAsync(Timeout, Ct);
        // Una al encolar y otra por terminar el trabajo; luego nada más: el intervalo no ha pasado.
        await WaitUntilAsync(() => driver.Asked >= 2, "muestra al terminar");
        await Task.Delay(400, Ct);
        Assert.Equal(2, driver.Asked);
    }

    [Fact]
    public async Task Deleting_from_the_app_asks_free_space_again_without_waiting_for_the_interval()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/a.bin", 2_000_000, seed: 1);
        src.File("Show/b.bin", 3_000_000, seed: 2);
        var driver = new CountingDriver(dst.Path, 100_000_000);
        await using var engine = CreateEngine(TimeSpan.FromHours(1));
        var target = engine.AddTarget(driver);

        await engine.Copy([Path.Combine(src.Path, "Show")], [target]).Completion.WaitAsync(Timeout, Ct);
        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single().FreeBytes == driver.Actual(), "muestra al terminar");
        var freeBefore = engine.GetSnapshot().Targets.Single().FreeBytes!.Value;

        target.Delete([Path.Combine("Show", "b.bin")]);

        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single().FreeBytes == freeBefore + 3_000_000, "el borrado se ve en el libre");
    }
}
