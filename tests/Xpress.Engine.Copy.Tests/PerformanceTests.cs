using System.Diagnostics;

namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Con <see cref="MemoryMode.Throughput"/> un destino rápido nunca va al paso de uno lento: el lector
/// no espera a nadie al terminar un fichero y cada destino escribe su cola a su ritmo (el usuario lo
/// midió en Windows: el Copier tardaba 44 s y 1:21 en dos discos; el engine, 1:20 en los dos). El
/// defecto es <see cref="MemoryMode.Bounded"/> (disciplina del Copier), que se prueba en
/// <c>MemoryModeTests</c>.
/// </summary>
public sealed class PerformanceTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const int Files = 16;
    private const int FileSize = 512 * 1024;
    private const int Chunk = 64 * 1024;                     // 8 bloques por fichero
    private static readonly TimeSpan SlowPerBlock = TimeSpan.FromMilliseconds(20);   // lento: ~2,6 s en total

    [Theory]
    [InlineData(64)]   // RAM de sobra: el rápido va todo lo rápido que puede
    [InlineData(16)]   // RAM suficiente para el trabajo entero (8 MB): el rápido se adelanta igual
    public async Task A_fast_target_does_not_wait_for_a_slow_one(int sharedRamMb)
    {
        using var src = new TempDir("src");
        using var fastDir = new TempDir("fast");
        using var slowDir = new TempDir("slow");
        for (var i = 0; i < Files; i++) src.File($"Show/E{i:00}.mkv", FileSize, seed: i + 1);
        var show = Path.Combine(src.Path, "Show");

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedRam = sharedRamMb * 1024L * 1024, SharedChunk = Chunk, MemoryMode = MemoryMode.Throughput }, new EngineServices { Io = io });
        var fast = engine.AddTarget(fastDir.Path);
        var slow = engine.AddTarget(slowDir.Path);
        io.BeforeWrite = (target, _) => target == slow ? Task.Delay(SlowPerBlock) : Task.CompletedTask;

        var clock = Stopwatch.StartNew();
        var job = engine.Copy([show], [fast, slow]);
        var limit = DateTime.UtcNow + Timeout;
        while (engine.GetSnapshot().Targets.Single(t => t.Id == fast.Id).FilesDone < Files)
        {
            Assert.True(DateTime.UtcNow < limit, "El destino rápido no terminó a tiempo.");
            await Task.Delay(5, Ct);
        }
        var fastTime = clock.Elapsed;
        var slowDoneWhenFastFinished = engine.GetSnapshot().Targets.Single(t => t.Id == slow.Id).FilesDone;
        await job.Completion.WaitAsync(Timeout, Ct);
        var slowTime = clock.Elapsed;

        // El rápido termina mucho antes que el lento, que aún iba por la mitad o menos.
        Assert.True(fastTime < slowTime * 0.5, $"Rápido {fastTime.TotalSeconds:0.00} s, lento {slowTime.TotalSeconds:0.00} s.");
        Assert.True(slowDoneWhenFastFinished < Files, "El lento no debería haber terminado a la vez que el rápido.");
        Assertions.SameTree(show, Path.Combine(fastDir.Path, "Show"));
        Assertions.SameTree(show, Path.Combine(slowDir.Path, "Show"));
        Assert.Equal(0, engine.GetSnapshot().SharedRamInUse);
    }

    [Fact]
    public async Task Shared_ram_is_auto_by_default_and_explicit_when_set()
    {
        await using var engine = CopyEngine.Create();
        var auto = Math.Max(7.MB(), GC.GetGCMemoryInfo().TotalAvailableMemoryBytes - 1.GB());
        Assert.Equal(auto, engine.SharedRam);
        Assert.Equal(MemoryMode.Bounded, engine.MemoryMode);

        await using var other = CopyEngine.Create(new EngineOptions { SharedRam = 2L * 1024 * 1024 * 1024 });
        Assert.Equal(2L * 1024 * 1024 * 1024, other.SharedRam);
        Assert.Equal(MemoryMode.Bounded, other.MemoryMode);

        // Sin tope de 4 GB: un equipo grande puede fijar un techo mucho mayor.
        await using var huge = CopyEngine.Create(new EngineOptions { SharedRam = 64L * 1024 * 1024 * 1024 });
        Assert.Equal(64L * 1024 * 1024 * 1024, huge.SharedRam);
    }

    [Fact]
    public async Task Limit_ram_never_lets_a_target_pass_its_cap_and_still_finishes()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        for (var i = 0; i < 6; i++) src.File($"Show/E{i}.mkv", 3 * FileSize, seed: i + 1);
        var show = Path.Combine(src.Path, "Show");

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedRam = 4L * 1024 * 1024, SharedChunk = Chunk, LimitRam = true, ExtraRam = 0 }, new EngineServices { Io = io });
        var cap = 256 * 1024;
        var ta = engine.AddTarget(a.Path, new TargetConfig { Read = Read.Shared(maxRam: cap) });
        var tb = engine.AddTarget(b.Path, new TargetConfig { Read = Read.Shared(maxRam: cap) });
        long worst = 0;
        io.BeforeWrite = async (target, _) =>
        {
            worst = Math.Max(worst, target.Work.SharedQueued);
            if (target == tb) await Task.Delay(5);
        };

        await engine.Copy([show], [ta, tb]).Completion.WaitAsync(Timeout, Ct);

        Assert.InRange(worst, 0, cap);
        Assertions.SameTree(show, Path.Combine(a.Path, "Show"));
        Assertions.SameTree(show, Path.Combine(b.Path, "Show"));
    }

    [Fact]
    public async Task Limit_ram_uses_the_global_cap_when_targets_have_none()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        for (var i = 0; i < 4; i++) src.File($"Show/E{i}.mkv", 3 * FileSize, seed: i + 1);
        var show = Path.Combine(src.Path, "Show");

        var cap = 256 * 1024;
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedRam = 8L * 1024 * 1024, SharedChunk = Chunk, LimitRam = true, ProcessRam = cap, ExtraRam = 0 }, new EngineServices { Io = io });
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        long worst = 0;
        io.BeforeWrite = async (target, _) =>
        {
            worst = Math.Max(worst, target.Work.SharedQueued);
            if (target == tb) await Task.Delay(5);
        };

        await engine.Copy([show], [ta, tb]).Completion.WaitAsync(Timeout, Ct);

        Assert.InRange(worst, 0, cap);
        Assertions.SameTree(show, Path.Combine(b.Path, "Show"));
    }

    [Fact]
    public async Task A_target_within_the_extra_margin_joins_the_read_instead_of_reading_again()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        for (var i = 0; i < 8; i++) src.File($"Show/E{i}.mkv", 2 * FileSize, seed: i + 1);
        var show = Path.Combine(src.Path, "Show");

        // b va lento y se pasa de su RAM por proceso; con margen extra se suma igual a cada lectura.
        var reads = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions
        {
            SharedRam = 64L * 1024 * 1024,
            SharedChunk = Chunk,
            ProcessRam = 256 * 1024,
            ExtraRam = 64L * 1024 * 1024,
        }, new EngineServices { Io = io });
        var ta = engine.AddTarget(a.Path, new TargetConfig { SmallFiles = SmallFileCopy.Shared });
        var tb = engine.AddTarget(b.Path, new TargetConfig { SmallFiles = SmallFileCopy.Shared });
        io.OnRead = path => reads.AddOrUpdate(path, 1, (_, n) => n + 1);
        io.BeforeWrite = async (target, _) => { if (target == tb) await Task.Delay(2); };

        await engine.Copy([show], [ta, tb]).Completion.WaitAsync(Timeout, Ct);

        Assert.All(reads.Values, n => Assert.Equal(1, n));
        Assertions.SameTree(show, Path.Combine(b.Path, "Show"));
    }

    [Fact]
    public async Task The_reader_stops_while_free_ram_is_below_the_reserve()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        var file = src.File("x.bin", 4 * FileSize, seed: 3);

        var probe = new FakeProbe { Free = 4L * 1024 * 1024 * 1024 };
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = Chunk, MemoryProbe = probe, KeepFreeRam = 1L * 1024 * 1024 * 1024 }, new EngineServices { Io = io });
        var ta = engine.AddTarget(a.Path);
        var writes = 0;
        var gate = new TaskCompletionSource();
        io.BeforeWrite = async (_, _) =>
        {
            if (Interlocked.Increment(ref writes) == 1)
            {
                probe.Free = 100L * 1024 * 1024;   // el sistema se queda sin RAM libre
                await gate.Task;                    // el primer bloque se retiene: el engine tiene RAM ocupada
            }
        };

        var job = engine.Copy([file], [ta]);
        while (Volatile.Read(ref writes) == 0) await Task.Delay(5, Ct);
        await Task.Delay(300, Ct);
        var queued = ta.Work.SharedQueued;
        await Task.Delay(300, Ct);
        Assert.Equal(queued, ta.Work.SharedQueued);      // el lector no lee más mientras falte RAM libre

        probe.Free = 4L * 1024 * 1024 * 1024;
        gate.SetResult();
        await job.Completion.WaitAsync(Timeout, Ct);
        Assertions.SameFile(file, Path.Combine(a.Path, "x.bin"));
    }

    private sealed class FakeProbe : IMemoryProbe
    {
        private long _free;
        public long Free { get => Volatile.Read(ref _free); set => Volatile.Write(ref _free, value); }
        public long? AvailableBytes() => Free;
    }

    [Fact]
    public async Task Block_buffers_are_reused_during_the_copy_and_released_when_idle()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        for (var i = 0; i < 6; i++) src.File($"Show/E{i}.mkv", 3 * FileSize + 100, seed: i + 1);
        var show = Path.Combine(src.Path, "Show");

        await using var engine = CopyEngine.Create(new EngineOptions { SharedRam = 2L * 1024 * 1024, SharedChunk = Chunk });
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        var pool = engine.Memory.Shared.Pool;
        await engine.Copy([show], [ta, tb]).Completion.WaitAsync(Timeout, Ct);

        // Se reutilizan: nunca se crearon más búferes de los que caben en el presupuesto.
        Assert.InRange((long)pool.Allocated * Chunk, Chunk, engine.Memory.Shared.Capacity);
        var limit = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (pool.Used && DateTime.UtcNow < limit) await Task.Delay(50, Ct);
        Assert.False(pool.Used, "en reposo se sueltan los búferes");
        Assert.Equal(0, pool.Retained);
    }

    [Fact]
    public async Task A_finished_writer_releases_its_ram_while_another_keeps_copying()
    {
        using var src = new TempDir("src");
        using var fastDir = new TempDir("fast");
        using var slowDir = new TempDir("slow");
        var fastFile = src.File("rapido.bin", 3 * Chunk, seed: 1);
        var slowFile = src.File("lento.bin", 40 * Chunk, seed: 2);

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = Chunk }, new EngineServices { Io = io });
        var fast = engine.AddTarget(fastDir.Path, new TargetConfig { Read = Read.Isolated(chunk: Chunk, maxRam: 8 * Chunk) });
        var slow = engine.AddTarget(slowDir.Path, new TargetConfig { Read = Read.Isolated(chunk: Chunk, maxRam: 8 * Chunk) });
        io.BeforeWrite = (target, _) => target == slow ? Task.Delay(30, Ct) : Task.CompletedTask;

        // Primero el lento, para que siga copiando cuando el rápido termine.
        var slowJob = engine.Copy([slowFile], [slow]);
        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single(t => t.Id == slow.Id).Running.Count > 0, "el lento empieza");
        var fastJob = engine.Copy([fastFile], [fast]);
        await fastJob.Completion.WaitAsync(Timeout, Ct);
        await WaitUntilAsync(() => fast.Work.Isolated is null, "el escritor rápido termina");

        Assert.False(slowJob.Completion.IsCompleted, "el lento sigue copiando");
        // El rápido ya soltó sus búferes; antes se quedaban retenidos hasta que el engine entero parase.
        Assert.Equal(0, fast.IsolatedBudget!.Pool.Retained);
        Assert.False(fast.IsolatedBudget.Pool.Used);

        await slowJob.Completion.WaitAsync(Timeout, Ct);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var until = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, what);
            await Task.Delay(10, Ct);
        }
    }

    [Fact]
    public async Task The_snapshot_shows_what_each_reader_is_doing()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        for (var i = 0; i < 4; i++) src.File($"Show/E{i}.mkv", 4 * FileSize, seed: i + 1);
        var show = Path.Combine(src.Path, "Show");

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedRam = 1L * 1024 * 1024, SharedChunk = Chunk }, new EngineServices { Io = io });
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        io.BeforeWrite = async (_, _) => await Task.Delay(3);

        var job = engine.Copy([show], [ta, tb]);
        ReaderSnapshot? reading = null;
        var sawWaiting = false;
        while (!job.Completion.IsCompleted)
        {
            foreach (var r in engine.GetSnapshot().Readers)
            {
                if (r is { File: not null, FileRead: > 0 }) reading ??= r;
                if (r.State == ReaderState.WaitingWriters) sawWaiting = true;
            }
            await Task.Delay(2, Ct);
        }
        await job.Completion.WaitAsync(Timeout, Ct);

        Assert.NotNull(reading);
        Assert.False(reading.IsIsolated);
        Assert.Equal(4 * FileSize, reading.FileLength);
        Assert.Equal([ta.Id, tb.Id], reading.TargetIds.Order());
        Assert.True(sawWaiting, "con poca RAM y destinos lentos, el lector espera a que escriban");

        var total = engine.ReaderStatsFor(reading.Volume, null).Snapshot();
        // Al menos una lectura por fichero; con poca RAM, un fichero puede leerse otra vez para un destino rezagado.
        Assert.InRange(total.FilesRead, 4, 8);
        Assert.InRange(total.BytesRead, 4L * 4 * FileSize, 8L * 4 * FileSize);
        Assert.Null(total.File);
        Assert.Empty(engine.GetSnapshot().Readers);         // sin trabajo, no queda ningún lector
    }
}
