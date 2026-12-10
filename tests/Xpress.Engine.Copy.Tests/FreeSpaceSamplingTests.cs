namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Cuándo se pregunta el espacio libre a un destino: como mucho cada <c>FreeSpaceInterval</c>.
/// Con el destino quieto el valor es exacto; con un parcial abierto solo se acepta si dice más
/// libre (un borrado real), para que la caché no baje el número y un borrado de fuera se vea sin
/// esperar a que termine la tirada.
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
        private int _quietAsks;
        private TaskCompletionSource _quietGate = CompletedHold();
        public TaskCompletionSource Hold { get; set; } = CompletedHold();

        /// <summary>Bloquea <see cref="FreeSpace"/> cuando no hay parcial abierto (medida en el hueco), si está puesto.</summary>
        public TaskCompletionSource QuietGate
        {
            get => Volatile.Read(ref _quietGate);
            set => Volatile.Write(ref _quietGate, value);
        }
        public int Asked => Volatile.Read(ref _asked);
        public int AskedWhileOpen => Volatile.Read(ref _askedWhileOpen);
        public int QuietAsks => Volatile.Read(ref _quietAsks);
        public int Open => Volatile.Read(ref _open);
        public string Root => _inner.Root;
        public TargetDriverCapabilities Capabilities => _inner.Capabilities;
        public bool RootExists() => _inner.RootExists();
        public bool Responds() => _inner.Responds();

        /// <summary>Lo que devolverá <see cref="FreeSpace"/>; null = el libre real. Para simular la caché o la reserva del parcial.</summary>
        public long? Report { get; set; }

        public long? FreeSpace()
        {
            Interlocked.Increment(ref _asked);
            if (Open > 0) Interlocked.Increment(ref _askedWhileOpen);
            else
            {
                Interlocked.Increment(ref _quietAsks);
                QuietGate.Task.GetAwaiter().GetResult();   // en el hueco: se puede retener la medida
            }
            return Report ?? Actual();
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
    public async Task A_low_reading_while_writing_does_not_lower_the_free_space_left()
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
        // El sistema se queda corto mientras hay un parcial abierto (reservó el fichero o no soltó la caché).
        driver.Report = 1;
        var asked = driver.AskedWhileOpen;
        await WaitUntilAsync(() => driver.AskedWhileOpen > asked, "se pregunta con el parcial abierto");
        await Task.Delay(100, Ct);

        var during = engine.GetSnapshot().Targets.Single();
        // La medida baja se ignora: el libre y el libre al terminar no bajan.
        Assert.Equal(before.FreeBytes, during.FreeBytes);
        Assert.Equal(before.FreeAfter, during.FreeAfter);

        driver.Report = null;
        driver.Hold.SetResult();
        await job.Completion.WaitAsync(Timeout, Ct);
        // Al quedar quieto, sí: el libre real con el fichero ya en el disco.
        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single().FreeBytes == driver.Actual(), "al quedar quieto, el libre cuadra con el disco");
    }

    [Fact]
    public async Task Deleting_outside_while_writing_raises_the_free_space_left()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var file = src.File("big.bin", 4_000_000);
        var old = dst.File("old.bin", 6_000_000);   // ya estaba en el destino
        var driver = new CountingDriver(dst.Path, 100_000_000)
        {
            Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        await using var engine = CreateEngine(TimeSpan.FromMilliseconds(20));
        var target = engine.AddTarget(driver);

        var job = engine.Copy([file], [target]);
        await WaitUntilAsync(() => driver.Open > 0, "se abre el parcial");
        var before = engine.GetSnapshot().Targets.Single();
        Assert.NotNull(before.FreeBytes);

        // Se borra un fichero grande desde fuera mientras sigue copiando: el libre real sube y se ve
        // sin esperar a que el destino quede quieto.
        File.Delete(old);
        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single().FreeBytes > before.FreeBytes,
            "el borrado se ve en el libre mientras copia");
        var during = engine.GetSnapshot().Targets.Single();
        Assert.True(during.FreeAfter > before.FreeAfter, "el libre al terminar sube con el borrado");
        Assert.True(driver.AskedWhileOpen > 0, "se preguntó con el parcial abierto");

        driver.Hold.SetResult();
        await job.Completion.WaitAsync(Timeout, Ct);
    }

    [Fact]
    public async Task At_the_file_boundary_free_space_is_measured_with_no_partial_open()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var first = src.File("a.bin", 2_000_000, seed: 1);
        var second = src.File("b.bin", 2_000_000, seed: 2);
        var driver = new CountingDriver(dst.Path, 100_000_000)
        {
            Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        // Sin pulsos de fondo: la única medida posible es la del hueco entre ficheros.
        await using var engine = CopyEngine.Create(new EngineOptions { TelemetryInterval = TimeSpan.FromHours(1) });
        engine.Timings.FreeSpaceInterval = TimeSpan.FromMilliseconds(1);
        var target = engine.AddTarget(driver);

        var job = engine.Copy([first, second], [target]);
        await WaitUntilAsync(() => driver.Open > 0, "se abre el parcial del primero");

        // El primero termina y el segundo tiene que medir antes de abrir su parcial: la medida se retiene.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.QuietGate = gate;
        var quietBefore = driver.QuietAsks;
        driver.Hold.SetResult();

        await WaitUntilAsync(() => driver.QuietAsks > quietBefore, "se mide en el hueco entre ficheros");
        await Task.Delay(200, Ct);
        Assert.Equal(0, driver.Open);   // el segundo no se abre hasta terminar la medida

        // Al soltar la medida, el segundo se abre; se retiene su escritura para poder verlo abierto.
        driver.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gate.SetResult();
        await WaitUntilAsync(() => driver.Open > 0, "se abre el parcial del segundo");
        driver.Hold.SetResult();
        await job.Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(0, driver.Open);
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
