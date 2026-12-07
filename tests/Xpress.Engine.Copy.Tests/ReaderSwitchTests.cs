namespace Xpress.Engine.Copy.Tests;

/// <summary>Cambiar de lector: lo pendiente de un disco pasa a leerse de otro con la misma información.</summary>
public sealed class ReaderSwitchTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var limit = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException($"No se cumplió: {what}");
            await Task.Delay(10, Ct);
        }
    }

    /// <summary>Dos «discos»: D con Show/ y G con la misma Show/ dentro de Copias/.</summary>
    private static (TempDir D, TempDir G) Disks(int files, int inG)
    {
        var d = new TempDir("D");
        var g = new TempDir("G");
        for (var i = 0; i < files; i++)
        {
            d.File($"Show/e{i}.bin", 300_000, seed: i);
            if (i < inG) g.File($"Copias/Show/e{i}.bin", 300_000, seed: i);
        }
        return (d, g);
    }

    private static async Task<ReaderSnapshot> PausedReaderAsync(CopyEngine engine, int files)
    {
        ReaderSnapshot? reader = null;
        await WaitUntilAsync(() => (reader = engine.GetSnapshot().Readers.FirstOrDefault(r => r.FilesTotal == files)) is not null,
            "el lector tiene todo en cola");
        return reader!;
    }

    [Fact]
    public async Task Pending_files_are_read_from_the_new_disk_and_the_reader_keeps_its_identity()
    {
        var (d, g) = Disks(6, 6);
        using var _d = d;
        using var _g = g;
        using var dst = new TempDir("dst");

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { VolumeResolver = new FakeVolumes(p => p.StartsWith(d.Path, StringComparison.Ordinal) ? d.Path : g.Path) });
        await using var log = await EventLog.StartAsync(engine);
        var targets = new[] { engine.AddTarget(dst.Sub("a")), engine.AddTarget(dst.Sub("b")) };

        engine.Pause();
        var job = engine.Copy([Path.Combine(d.Path, "Show")], targets);
        var before = await PausedReaderAsync(engine, 6);

        var result = engine.SwitchSource(before.Volume, Path.Combine(g.Path, "Copias"));
        Assert.True(result.Switched, result.Error);
        Assert.Equal(6, result.Files);
        Assert.Equal(Path.TrimEndingDirectorySeparator(d.Path), result.FromFolder);

        // El mismo lector, ahora leyendo de G.
        var after = engine.GetSnapshot().Readers.Single(r => r.Volume == g.Path);
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(d.Path, after.Previous);
        await log.WaitForAsync(e => e is SourceSwitched, Timeout);
        var switched = Assert.Single(log.Of<SourceSwitched>());
        Assert.Equal(before.Id, switched.ReaderId);

        // D ya no hace falta: se puede quitar.
        Directory.Delete(Path.Combine(d.Path, "Show"), recursive: true);
        engine.Resume();

        Assert.Equal(new JobResult(12, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assertions.SameTree(Path.Combine(g.Path, "Copias", "Show"), Path.Combine(dst.Path, "a", "Show"));
        Assertions.SameTree(Path.Combine(g.Path, "Copias", "Show"), Path.Combine(dst.Path, "b", "Show"));
    }

    [Fact]
    public async Task Switching_while_copying_finishes_everything_even_if_the_old_disk_goes_away()
    {
        var (d, g) = Disks(20, 20);
        using var _d = d;
        using var _g = g;
        using var dst = new TempDir("dst");

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 16.KB() }, new EngineServices { VolumeResolver = new FakeVolumes(p => p.StartsWith(d.Path, StringComparison.Ordinal) ? d.Path : g.Path), Io = io });
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(dst.Path);
        // Escritura lenta: la copia sigue en marcha cuando se cambia de lector.
        io.BeforeWrite = (_, _) => Task.Delay(2, Ct);

        var job = engine.Copy([Path.Combine(d.Path, "Show")], [target], new CopyOptions { RetryDelays = [TimeSpan.FromMilliseconds(200)] });
        await log.WaitForAsync(e => e is FileCompleted, Timeout);

        var result = engine.SwitchSource(d.Path, Path.Combine(g.Path, "Copias"));
        Assert.True(result.Switched, result.Error);
        Directory.Delete(Path.Combine(d.Path, "Show"), recursive: true);

        var done = await job.Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(new JobResult(20, 0, 0, 0), done);
        Assertions.SameTree(Path.Combine(g.Path, "Copias", "Show"), Path.Combine(dst.Path, "Show"));
    }

    [Fact]
    public async Task Choosing_the_whole_new_disk_finds_the_same_folder_inside_it()
    {
        var (d, g) = Disks(3, 3);
        using var _d = d;
        using var _g = g;
        using var dst = new TempDir("dst");

        await using var engine = CopyEngine.Create(null, new EngineServices { VolumeResolver = new FakeVolumes(p => p.StartsWith(d.Path, StringComparison.Ordinal) ? d.Path : g.Path) });
        var target = engine.AddTarget(dst.Path);
        engine.Pause();
        var job = engine.Copy([Path.Combine(d.Path, "Show")], [target]);
        var before = await PausedReaderAsync(engine, 3);

        // Se elige G entero; Show está en G/Copias/Show.
        var result = engine.SwitchSource(before.Volume, g.Path);
        Assert.True(result.Switched, result.Error);
        Assert.Equal(Path.Combine(d.Path, "Show"), result.FromFolder);
        Assert.Equal(Path.Combine(g.Path, "Copias", "Show"), result.ToFolder);

        Directory.Delete(Path.Combine(d.Path, "Show"), recursive: true);
        engine.Resume();
        Assert.Equal(new JobResult(3, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
    }

    [Fact]
    public async Task Nothing_changes_if_the_new_disk_is_missing_a_pending_file()
    {
        var (d, g) = Disks(6, 5);
        using var _d = d;
        using var _g = g;
        using var dst = new TempDir("dst");
        // Uno está pero con otro tamaño: tampoco vale.
        g.File("Copias/Show/e2.bin", 1_000, seed: 2);

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { VolumeResolver = new FakeVolumes(p => p.StartsWith(d.Path, StringComparison.Ordinal) ? d.Path : g.Path) });
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(dst.Path);

        engine.Pause();
        var job = engine.Copy([Path.Combine(d.Path, "Show")], [target]);
        var before = await PausedReaderAsync(engine, 6);

        var result = engine.SwitchSource(before.Volume, Path.Combine(g.Path, "Copias"));
        Assert.False(result.Switched);
        Assert.Equal([Path.Combine("Show", "e2.bin"), Path.Combine("Show", "e5.bin")], result.Missing.Order().ToArray());
        Assert.Empty(log.Of<SourceSwitched>());
        Assert.Equal(d.Path, Assert.Single(engine.GetSnapshot().Readers).Volume);

        engine.Resume();
        Assert.Equal(new JobResult(6, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assertions.SameTree(Path.Combine(d.Path, "Show"), Path.Combine(dst.Path, "Show"));
    }

    [Fact]
    public async Task The_new_reader_must_be_another_disk()
    {
        var (d, g) = Disks(2, 2);
        using var _d = d;
        using var _g = g;
        using var dst = new TempDir("dst");

        await using var engine = CopyEngine.Create(null, new EngineServices { VolumeResolver = new FakeVolumes(p => p.StartsWith(d.Path, StringComparison.Ordinal) ? d.Path : g.Path) });
        var target = engine.AddTarget(dst.Path);
        engine.Pause();
        var job = engine.Copy([Path.Combine(d.Path, "Show")], [target]);
        var before = await PausedReaderAsync(engine, 2);

        Assert.False(engine.SwitchSource(before.Volume, d.Path).Switched);
        Assert.False(engine.SwitchSource(before.Volume, Path.Combine(g.Path, "no-existe")).Switched);
        Assert.False(engine.SwitchSource(g.Path, Path.Combine(d.Path)).Switched);   // G no tiene nada pendiente
        engine.Resume();
        await job.Completion.WaitAsync(Timeout, Ct);
    }
}
