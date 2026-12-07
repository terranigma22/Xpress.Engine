namespace Xpress.Engine.Copy.Tests;

/// <summary>Pausar, continuar y cancelar un lector: solo afecta a lo que se lee de su disco.</summary>
public sealed class ReaderControlTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Dos discos de origen, D y E, con una serie cada uno (y, si se pide, G con copia de D).</summary>
    private static (TempDir D, TempDir E, TempDir G) Disks(int files)
    {
        var d = new TempDir("D");
        var e = new TempDir("E");
        var g = new TempDir("G");
        for (var i = 0; i < files; i++)
        {
            d.File($"A/e{i}.bin", 200_000, seed: 100 + i);
            g.File($"A/e{i}.bin", 200_000, seed: 100 + i);
            e.File($"B/e{i}.bin", 200_000, seed: 200 + i);
        }
        return (d, e, g);
    }

    private static CopyEngine NewEngine(TempDir d, TempDir e, TempDir g) => NewEngine(d, e, g, out _);

    private static CopyEngine NewEngine(TempDir d, TempDir e, TempDir g, out FakeEngineIo io)
    {
        io = new FakeEngineIo();
        var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { Io = io, VolumeResolver = new FakeVolumes(p => p.StartsWith(d.Path, StringComparison.Ordinal) ? d.Path
            : p.StartsWith(e.Path, StringComparison.Ordinal) ? e.Path : g.Path) });
        return engine;
    }

    [Fact]
    public async Task Cancelling_a_reader_cancels_only_its_files()
    {
        var (d, e, g) = Disks(5);
        using var _d = d;
        using var _e = e;
        using var _g = g;
        using var dst = new TempDir("dst");

        await using var engine = NewEngine(d, e, g);
        engine.Pause();
        var target = engine.AddTarget(dst.Path);
        var fromD = engine.Copy([Path.Combine(d.Path, "A")], [target]);
        var fromE = engine.Copy([Path.Combine(e.Path, "B")], [target]);
        await WaitUntilAsync(() => engine.GetSnapshot().Readers.Count(r => r.FilesTotal == 5) == 2, "todo en cola");

        Assert.Equal(5, engine.CancelReader(d.Path));
        Assert.Equal(0, engine.CancelReader(d.Path));   // ya no le queda nada
        engine.Resume();

        Assert.Equal(new JobResult(0, 0, 0, 5), await fromD.Completion.WaitAsync(Timeout, Ct));
        Assert.Equal(new JobResult(5, 0, 0, 0), await fromE.Completion.WaitAsync(Timeout, Ct));
        Assertions.SameTree(Path.Combine(e.Path, "B"), Path.Combine(dst.Path, "B"));
        Assert.False(Directory.Exists(Path.Combine(dst.Path, "A")) && Directory.EnumerateFiles(Path.Combine(dst.Path, "A")).Any());
        Assert.Empty(Directory.EnumerateFiles(dst.Path, "*.xpart", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Cancelling_a_reader_while_it_reads_stops_its_file()
    {
        var (d, e, g) = Disks(4);
        using var _d = d;
        using var _e = e;
        using var _g = g;
        using var dst = new TempDir("dst");

        await using var engine = NewEngine(d, e, g, out var io);
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        io.OnRead = p =>
        {
            if (!p.StartsWith(d.Path, StringComparison.Ordinal)) return;
            reading.TrySetResult();
            Thread.Sleep(100);
        };
        var target = engine.AddTarget(dst.Path);
        var fromD = engine.Copy([Path.Combine(d.Path, "A")], [target]);
        var fromE = engine.Copy([Path.Combine(e.Path, "B")], [target]);
        await reading.Task.WaitAsync(Timeout, Ct);

        Assert.True(engine.CancelReader(d.Path) > 0);

        var rd = await fromD.Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(4, rd.Completed + rd.Cancelled);
        Assert.True(rd.Cancelled > 0);
        Assert.Equal(new JobResult(4, 0, 0, 0), await fromE.Completion.WaitAsync(Timeout, Ct));
        Assertions.SameTree(Path.Combine(e.Path, "B"), Path.Combine(dst.Path, "B"));
        // Lo que llegó a copiarse de D está completo. Si se canceló antes de copiar nada, ni hay carpeta.
        var copiedA = Path.Combine(dst.Path, "A");
        foreach (var file in Directory.Exists(copiedA) ? Directory.EnumerateFiles(copiedA) : [])
            Assert.Equal(File.ReadAllBytes(Path.Combine(d.Path, "A", Path.GetFileName(file))), File.ReadAllBytes(file));
        Assert.Empty(Directory.EnumerateFiles(dst.Path, "*.xpart", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_paused_reader_starts_no_file_while_another_reader_keeps_going()
    {
        var (d, e, g) = Disks(4);
        using var _d = d;
        using var _e = e;
        using var _g = g;
        using var dstD = new TempDir("dd");
        using var dstE = new TempDir("de");

        await using var engine = NewEngine(d, e, g, out var io);
        var opensD = 0;
        io.OnRead = p =>
        {
            if (!p.StartsWith(d.Path, StringComparison.Ordinal)) return;
            // Se pausa mientras lee el primero: ese termina, pero no empieza ninguno más.
            if (Interlocked.Increment(ref opensD) == 1) engine.PauseReader(d.Path);
            Thread.Sleep(50);
        };
        var fromD = engine.Copy([Path.Combine(d.Path, "A")], [engine.AddTarget(dstD.Path)]);
        var fromE = engine.Copy([Path.Combine(e.Path, "B")], [engine.AddTarget(dstE.Path)]);

        Assert.Equal(new JobResult(4, 0, 0, 0), await fromE.Completion.WaitAsync(Timeout, Ct));
        await WaitUntilAsync(() => engine.GetSnapshot().Readers.Any(r => r.Volume == d.Path && r.Paused && r.State == ReaderState.Paused),
            "el lector de D en pausa");
        await Task.Delay(300, Ct);
        Assert.Equal(1, Volatile.Read(ref opensD));
        Assert.False(fromD.Completion.IsCompleted);
        // Lo que leyó antes de la pausa se escribió entero.
        Assert.Single(Directory.EnumerateFiles(Path.Combine(dstD.Path, "A")));

        engine.ResumeReader(d.Path);
        Assert.Equal(new JobResult(4, 0, 0, 0), await fromD.Completion.WaitAsync(Timeout, Ct));
        Assert.Equal(4, Volatile.Read(ref opensD));
        Assertions.SameTree(Path.Combine(d.Path, "A"), Path.Combine(dstD.Path, "A"));
        Assertions.SameTree(Path.Combine(e.Path, "B"), Path.Combine(dstE.Path, "B"));
    }

    [Fact]
    public async Task The_pause_follows_the_reader_when_it_switches_disk()
    {
        var (d, e, g) = Disks(3);
        using var _d = d;
        using var _e = e;
        using var _g = g;
        using var dst = new TempDir("dst");

        await using var engine = NewEngine(d, e, g, out var io);
        var reads = 0;
        io.OnRead = _ => Interlocked.Increment(ref reads);
        engine.Pause();
        var job = engine.Copy([Path.Combine(d.Path, "A")], [engine.AddTarget(dst.Path)]);
        await WaitUntilAsync(() => engine.GetSnapshot().Readers.Any(r => r.FilesTotal == 3), "todo en cola");

        engine.PauseReader(d.Path);
        var switched = engine.SwitchSource(d.Path, g.Path);
        Assert.True(switched.Switched, switched.Error);
        engine.Resume();

        await WaitUntilAsync(() => engine.GetSnapshot().Readers.Any(r => r.Volume == g.Path && r.Paused), "el nuevo lector sigue en pausa");
        await Task.Delay(300, Ct);
        Assert.Equal(0, Volatile.Read(ref reads));

        engine.ResumeReader(g.Path);
        Assert.Equal(new JobResult(3, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assertions.SameTree(Path.Combine(d.Path, "A"), Path.Combine(dst.Path, "A"));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var limit = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException($"No se cumplió: {what}");
            await Task.Delay(10, Ct);
        }
    }
}
