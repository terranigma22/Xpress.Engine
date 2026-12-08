namespace Xpress.Engine.Copy.Tests;

/// <summary>Un lector que lee varios ficheros a la vez, y discos que le ayudan.</summary>
public sealed class ReaderHelpTests
{
    // Lo que se prueba es el lector (ayudantes, lecturas a la vez): los pequeños van por él.
    private static readonly TargetConfig SharedSmall = new() { SmallFiles = SmallFileCopy.Shared };

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Tres series distintas en D (y, si se pide, también en G/Copias), una por destino.</summary>
    private static (TempDir D, TempDir G) Disks(int files, bool inG = true)
    {
        var d = new TempDir("D");
        var g = new TempDir("G");
        foreach (var show in new[] { "A", "B", "C" })
            for (var i = 0; i < files; i++)
            {
                d.File($"{show}/e{i}.bin", 200_000, seed: show[0] * 100 + i);
                if (inG) g.File($"Copias/{show}/e{i}.bin", 200_000, seed: show[0] * 100 + i);
            }
        return (d, g);
    }

    private static async Task<JobResult[]> CopyEachShowToItsTargetAsync(CopyEngine engine, TempDir d, TempDir[] dst)
    {
        var shows = new[] { "A", "B", "C" };
        var jobs = shows.Select((s, i) => engine.Copy([Path.Combine(d.Path, s)], [engine.AddTarget(dst[i].Path, SharedSmall)])).ToList();
        return await Task.WhenAll(jobs.Select(j => j.Completion)).WaitAsync(Timeout, Ct);
    }

    [Fact]
    public async Task With_several_unattended_targets_the_reader_reads_several_files_at_once()
    {
        var (d, g) = Disks(4, inG: false);
        using var _d = d;
        using var _g = g;
        var dst = new[] { new TempDir("a"), new TempDir("b"), new TempDir("c") };
        try
        {
            var io = new FakeEngineIo();
            await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { VolumeResolver = new FakeVolumes(p => p.StartsWith(d.Path, StringComparison.Ordinal) ? d.Path : g.Path), Io = io });
            io.OnRead = _ => Thread.Sleep(60);   // disco lento al abrir cada fichero
            Assert.Equal(3, engine.SetReaderParallel(d.Path, 3));

            var results = await CopyEachShowToItsTargetAsync(engine, d, dst);
            Assert.All(results, r => Assert.Equal(new JobResult(4, 0, 0, 0), r));
            Assert.True(engine.MaxReadsByVolume[d.Path] > 1, $"lecturas a la vez: {engine.MaxReadsByVolume[d.Path]}");
            Assert.True(engine.MaxReadsByVolume[d.Path] <= 3);
            foreach (var (show, i) in new[] { "A", "B", "C" }.Select((s, i) => (s, i)))
                Assertions.SameTree(Path.Combine(d.Path, show), Path.Combine(dst[i].Path, show));
        }
        finally { foreach (var x in dst) x.Dispose(); }
    }

    [Fact]
    public async Task With_one_target_it_never_reads_twice_at_once_even_if_allowed()
    {
        var (d, g) = Disks(4, inG: false);
        using var _d = d;
        using var _g = g;
        using var dst = new TempDir("dst");

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { VolumeResolver = new FakeVolumes(p => p.StartsWith(d.Path, StringComparison.Ordinal) ? d.Path : g.Path), Io = io });
        io.OnRead = _ => Thread.Sleep(30);
        // De 1 a 5 trabajadores.
        Assert.Equal(5, engine.SetReaderParallel(d.Path, 9));
        Assert.Equal(1, engine.SetReaderParallel(d.Path, 0));
        engine.SetReaderParallel(d.Path, 4);

        var job = engine.Copy([Path.Combine(d.Path, "A"), Path.Combine(d.Path, "B")], [engine.AddTarget(dst.Path, SharedSmall)]);
        Assert.Equal(new JobResult(8, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        // Su único destino ya está atendido: leer doble no sirve.
        Assert.Equal(1, engine.MaxReadsByVolume[d.Path]);
    }

    [Fact]
    public async Task A_helper_disk_reads_part_of_the_pending_work()
    {
        var (d, g) = Disks(6);
        using var _d = d;
        using var _g = g;
        var dst = new[] { new TempDir("a"), new TempDir("b"), new TempDir("c") };
        try
        {
            var io = new FakeEngineIo();
            await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { VolumeResolver = new FakeVolumes(p => p.StartsWith(d.Path, StringComparison.Ordinal) ? d.Path : g.Path), Io = io });
            // D es lento; G, no.
            io.OnRead = p => { if (p.StartsWith(d.Path, StringComparison.Ordinal)) Thread.Sleep(80); };

            engine.Pause();
            var shows = new[] { "A", "B", "C" };
            var jobs = shows.Select((s, i) => engine.Copy([Path.Combine(d.Path, s)], [engine.AddTarget(dst[i].Path, SharedSmall)])).ToList();
            await WaitUntilAsync(() => engine.GetSnapshot().Readers.Any(r => r.FilesTotal == 18), "todo en cola");

            var added = engine.AddReaderHelper(d.Path, g.Path);
            Assert.True(added.Added, added.Error);
            Assert.Equal(18, added.Files);
            Assert.Equal(Path.Combine(g.Path, "Copias"), added.Folder);
            Assert.False(engine.AddReaderHelper(d.Path, g.Path).Added);   // ya ayuda

            engine.Resume();
            var results = await Task.WhenAll(jobs.Select(j => j.Completion)).WaitAsync(Timeout, Ct);
            Assert.All(results, r => Assert.Equal(new JobResult(6, 0, 0, 0), r));
            Assert.True(engine.MaxReadsByVolume.ContainsKey(g.Path), "el ayudante leyó algo");
            foreach (var (show, i) in shows.Select((s, i) => (s, i)))
                Assertions.SameTree(Path.Combine(d.Path, show), Path.Combine(dst[i].Path, show));
        }
        finally { foreach (var x in dst) x.Dispose(); }
    }

    [Fact]
    public async Task A_helper_only_reads_what_it_has_exactly()
    {
        var (d, g) = Disks(4);
        using var _d = d;
        using var _g = g;
        // A G le falta un fichero y otro mide distinto: esos los lee D.
        File.Delete(Path.Combine(g.Path, "Copias", "A", "e1.bin"));
        g.File("Copias/B/e2.bin", 1_000, seed: 7);
        var dst = new[] { new TempDir("a"), new TempDir("b"), new TempDir("c") };
        try
        {
            var io = new FakeEngineIo();
            await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { VolumeResolver = new FakeVolumes(p => p.StartsWith(d.Path, StringComparison.Ordinal) ? d.Path : g.Path), Io = io });
            io.OnRead = p => { if (p.StartsWith(d.Path, StringComparison.Ordinal)) Thread.Sleep(40); };

            engine.Pause();
            var shows = new[] { "A", "B", "C" };
            var jobs = shows.Select((s, i) => engine.Copy([Path.Combine(d.Path, s)], [engine.AddTarget(dst[i].Path, SharedSmall)])).ToList();
            await WaitUntilAsync(() => engine.GetSnapshot().Readers.Any(r => r.FilesTotal == 12), "todo en cola");
            var added = engine.AddReaderHelper(d.Path, Path.Combine(g.Path, "Copias"));
            Assert.True(added.Added, added.Error);
            Assert.Equal(10, added.Files);
            engine.Resume();

            var results = await Task.WhenAll(jobs.Select(j => j.Completion)).WaitAsync(Timeout, Ct);
            Assert.All(results, r => Assert.Equal(new JobResult(4, 0, 0, 0), r));
            foreach (var (show, i) in shows.Select((s, i) => (s, i)))
                Assertions.SameTree(Path.Combine(d.Path, show), Path.Combine(dst[i].Path, show));
        }
        finally { foreach (var x in dst) x.Dispose(); }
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
