using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Los dos modos de memoria y la devolución de RAM. Lo que fija el diseño de <c>docs/memoria.md</c>:
/// <see cref="MemoryMode.Bounded"/> acota al lento (como el Copier), <see cref="MemoryMode.Throughput"/>
/// deja adelantar a los rápidos, y los búferes finales/pequeños se reutilizan en vez de crear basura.
/// </summary>
public sealed class MemoryModeTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const int Chunk = 64 * 1024;
    private const int SlowWriteMs = 5;

    [Fact]
    public void The_pool_reuses_final_and_small_buffers_by_size_class()
    {
        var pool = new BlockPool(Chunk);

        // La clase de tamaño es la potencia de dos siguiente (sin pasar del trozo).
        Assert.Equal(4096, pool.CapacityFor(3000));
        Assert.Equal(4096, pool.CapacityFor(4096));
        Assert.Equal(8192, pool.CapacityFor(4097));
        Assert.Equal(Chunk, pool.CapacityFor(Chunk));
        // Lo que no cabe en el trozo se alquila a su tamaño (el lector nunca lo pide).
        Assert.Equal(Chunk + 1, pool.CapacityFor(Chunk + 1));

        // Un trozo final (o un fichero pequeño) vuelve al pool y se reutiliza: no crea LOH por fichero.
        var final = pool.Rent(3000);
        Assert.Equal(4096, final.Length);
        pool.Return(final);
        Assert.Equal(1, pool.Retained);
        Assert.Equal(4096, pool.RetainedBytes);
        Assert.Same(final, pool.Rent(3000));
        Assert.Equal(0, pool.Allocated);           // no gastó un búfer de trozo completo

        // El trozo completo también se reutiliza.
        var whole = pool.Rent(Chunk);
        Assert.Equal(Chunk, whole.Length);
        pool.Return(whole);
        Assert.Same(whole, pool.Rent(Chunk));
    }

    [Fact]
    public void Clearing_the_pool_releases_every_buffer()
    {
        var pool = new BlockPool(Chunk);
        pool.Return(pool.Rent(Chunk));
        pool.Return(pool.Rent(1000));
        Assert.Equal(2, pool.Retained);
        Assert.True(pool.Used);

        pool.Clear();

        Assert.Equal(0, pool.Retained);
        Assert.Equal(0, pool.RetainedBytes);
        Assert.False(pool.Used);
    }

    [Fact]
    public async Task Bounded_stops_the_reader_at_the_slow_targets_ram()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var file = src.File("grande.bin", 32 * Chunk, seed: 1);
        var size = 32L * Chunk;
        var cap = 4L * Chunk;

        // Sonda a 0 y sin reserva: el fichero no cabe en la RAM libre, así que la cola se acota a
        // ProcessRam + ExtraRam. KeepFreeRam = 0 para que la espera por RAM libre no frene la lectura.
        var probe = new FixedProbe();
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions
        {
            SharedRam = 8L * Chunk,
            SharedChunk = Chunk,
            ProcessRam = cap,
            ExtraRam = 0,
            KeepFreeRam = 0,
            MemoryProbe = probe,
            MemoryMode = MemoryMode.Bounded,
        }, new EngineServices { Io = io });
        var target = engine.AddTarget(dst.Path);
        long worst = 0;
        io.BeforeWrite = async (t, _) =>
        {
            worst = Math.Max(worst, t.Work.SharedQueued);
            await Task.Delay(SlowWriteMs, Ct);
        };

        await engine.Copy([file], [target]).Completion.WaitAsync(Timeout, Ct);

        // La cola más el bloque que se está escribiendo; nunca el fichero entero adelantado.
        Assert.InRange(worst, 0, cap + Chunk);
        Assert.True(worst < size / 2, $"Bounded no debería adelantar medio fichero: {worst} de {size}.");
        Assertions.SameFile(file, Path.Combine(dst.Path, "grande.bin"));
        Assert.Equal(0, engine.GetSnapshot().SharedRamInUse);
    }

    [Fact]
    public async Task Throughput_lets_the_reader_run_past_the_targets_ram()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var file = src.File("grande.bin", 32 * Chunk, seed: 2);
        var cap = 4L * Chunk;

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions
        {
            SharedRam = 8L * Chunk,
            SharedChunk = Chunk,
            ProcessRam = cap,
            ExtraRam = 0,
            MemoryMode = MemoryMode.Throughput,
        }, new EngineServices { Io = io });
        var target = engine.AddTarget(dst.Path);
        long worst = 0;
        io.BeforeWrite = async (t, _) =>
        {
            worst = Math.Max(worst, t.Work.SharedQueued);
            // Con el lector adelantándose, el destino llega a tener casi el fichero entero esperando.
            await Task.Delay(20, Ct);
        };

        await engine.Copy([file], [target]).Completion.WaitAsync(Timeout, Ct);

        Assert.True(worst > cap, $"Throughput debería pasarse de {cap} bytes: {worst}.");
        Assertions.SameFile(file, Path.Combine(dst.Path, "grande.bin"));
        Assert.Equal(0, engine.GetSnapshot().SharedRamInUse);
    }

    [Fact]
    public async Task Maintenance_returns_retained_buffers_while_a_target_is_still_copying()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var file = src.File("grande.bin", 20 * Chunk, seed: 3);
        var readerHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdReader = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var startWriter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdWriter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writerHolding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var writes = 0;

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedRam = 8L * Chunk, SharedChunk = Chunk }, new EngineServices { Io = io });
        engine.Timings.MaintainMinRetained = 0;   // en el test los búferes son pequeños; no esperamos a 64 MB
        // Solo el mantenimiento que llama el test: el de fondo podría vaciar el pool antes de mirarlo.
        engine.Timings.MaintenanceInterval = TimeSpan.FromHours(1);
        var target = engine.AddTarget(dst.Path);
        io.BeforeRead = async (_, _) =>
        {
            // Tras seis bloques el lector se para: sin leer más, no reutiliza los búferes que el
            // escritor devuelve y el reparto retenido/en uso deja de moverse.
            if (Interlocked.Increment(ref reads) == 7)
            {
                readerHeld.TrySetResult();
                await holdReader.Task;
            }
        };
        io.BeforeWrite = async (_, _) =>
        {
            // Nada se escribe hasta que el lector está parado (6 bloques publicados): así los búferes
            // del pool no se reutilizan a mitad de la prueba.
            await startWriter.Task;
            // El sexto bloque se queda en el escritor: hay RAM en uso mientras los cinco anteriores volvieron.
            if (Interlocked.Increment(ref writes) == 6)
            {
                writerHolding.TrySetResult();
                await holdWriter.Task;
            }
        };

        var job = engine.Copy([file], [target]);
        try
        {
            await readerHeld.Task.WaitAsync(Timeout, Ct);   // lector parado con 6 bloques publicados
            startWriter.TrySetResult();                     // el escritor escribe 1..5 y se para en el 6
            await writerHolding.Task.WaitAsync(Timeout, Ct);

            // 5 búferes devueltos y no reutilizados; 2 trozos en uso: el bloque 6 (lo retiene el
            // escritor) y la reserva del 7 (el lector está parado antes de leerlo).
            Assert.True(
                engine.Memory.Shared.Pool.RetainedBytes > engine.Memory.Shared.InUse,
                $"el pool retiene más de lo que está en uso (retenido={engine.Memory.Shared.Pool.RetainedBytes}, en uso={engine.Memory.Shared.InUse})");
            Assert.True(engine.Memory.Shared.InUse > 0, "hay trabajo en curso");
            Assert.False(job.Completion.IsCompleted, "la copia sigue viva");

            engine.Memory.Maintain(engine.Memory.Shared.InUse);

            // Se vacía lo que ya no se usa, aunque el engine no esté ocioso…
            Assert.Equal(0, engine.Memory.Shared.Pool.RetainedBytes);
            // …y no se toca lo que se está escribiendo.
            Assert.True(engine.Memory.Shared.InUse > 0);
        }
        finally
        {
            startWriter.TrySetResult();
            holdWriter.TrySetResult();
            holdReader.TrySetResult();
        }

        await job.Completion.WaitAsync(Timeout, Ct);
        Assertions.SameFile(file, Path.Combine(dst.Path, "grande.bin"));
    }

    /// <summary>RAM libre fija: 0 bytes (el fichero nunca «cabe» en la libre).</summary>
    private sealed class FixedProbe : IMemoryProbe
    {
        public long? AvailableBytes() => 0;
    }
}
