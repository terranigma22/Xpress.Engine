namespace Xpress.Engine.Copy.Tests;

public sealed class CopyTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // La carpeta de prueba lleva un fichero vacío (notas.txt): estos tests lo copian, como antes.
    private static readonly EngineOptions WithEmptyFiles = new() { CopyEmptyFiles = true };

    /// <summary>Origen típico: una carpeta "Show" con subcarpetas, ficheros vacíos, pequeños y grandes.</summary>
    private static string MakeShow(TempDir dir)
    {
        dir.File("Show/T01/E01.mkv", 5 * 1024 * 1024 + 123, seed: 1);
        dir.File("Show/T01/E02.mkv", 3 * 1024 * 1024, seed: 2);
        dir.File("Show/T02/E01.mkv", 700_000, seed: 3);
        dir.File("Show/T02/notas.txt", 0, seed: 4);
        dir.File("Show/poster.jpg", 1, seed: 5);
        return Path.Combine(dir.Path, "Show");
    }

    [Fact]
    public async Task Defaults_copy_a_folder_to_two_targets()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var show = MakeShow(src);

        await using var engine = CopyEngine.Create(WithEmptyFiles);
        var job = engine.Copy(show, to: [a.Path, b.Path]);
        var result = await job.Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(new JobResult(10, 0, 0, 0), result);
        Assert.All(engine.GetSnapshot().Targets, t =>
        {
            Assert.True(t.BytesPerSecond >= 0);
            Assert.True(t.CurrentBytesPerSecond >= 0);
        });
        Assertions.SameTree(show, Path.Combine(a.Path, "Show"));
        Assertions.SameTree(show, Path.Combine(b.Path, "Show"));
        Assertions.NoPartials(a.Path);
        Assertions.NoPartials(b.Path);
    }

    [Fact]
    public async Task Shared_and_isolated_targets_get_identical_files_with_small_chunks()
    {
        using var src = new TempDir("src");
        using var shared1 = new TempDir("s1");
        using var shared2 = new TempDir("s2");
        using var isolated = new TempDir("iso");
        var show = MakeShow(src);

        await using var engine = CopyEngine.Create(new EngineOptions { SharedRam = 1.MB(), SharedChunk = 64.KB(), CopyEmptyFiles = true });
        var t1 = engine.AddTarget(shared1.Path, new TargetConfig { Read = Read.Shared(maxRam: 256.KB()) });
        var t2 = engine.AddTarget(shared2.Path);
        var t3 = engine.AddTarget(isolated.Path, new TargetConfig { Read = Read.Isolated(chunk: 48.KB(), maxRam: 256.KB()) });

        var result = await engine.Copy([show], [t1, t2, t3]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(15, result.Completed);
        foreach (var root in new[] { shared1.Path, shared2.Path, isolated.Path })
        {
            Assertions.SameTree(show, Path.Combine(root, "Show"));
            Assertions.NoPartials(root);
        }
        Assert.Equal(0, engine.GetSnapshot().SharedRamInUse);
    }

    [Fact]
    public async Task Last_write_time_is_preserved()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var file = src.File("a.bin", 10_000);
        var stamp = new DateTime(2020, 5, 17, 10, 30, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, stamp);

        await using var engine = CopyEngine.Create();
        await engine.Copy(file, [dst.Path]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(stamp, File.GetLastWriteTimeUtc(Path.Combine(dst.Path, "a.bin")));
    }

    [Fact]
    public async Task Second_run_skips_identical_files()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = MakeShow(src);

        await using var engine = CopyEngine.Create(WithEmptyFiles);
        await engine.Copy(show, [dst.Path]).Completion.WaitAsync(Timeout, Ct);
        var second = await engine.Copy(show, [dst.Path]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(new JobResult(0, 5, 0, 0), second);
    }

    [Fact]
    public async Task Changed_file_is_copied_again_and_replaced_safely()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var file = src.File("a.bin", 50_000, seed: 1);

        await using var engine = CopyEngine.Create();
        await engine.Copy(file, [dst.Path]).Completion.WaitAsync(Timeout, Ct);
        src.File("a.bin", 80_000, seed: 9);
        var second = await engine.Copy(file, [dst.Path]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(1, second.Completed);
        Assertions.SameFile(file, Path.Combine(dst.Path, "a.bin"));
    }

    [Fact]
    public async Task FilesOnly_flattens_and_skips_name_collisions()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/T01/E01.mkv", 1000, seed: 1);
        src.File("Show/T02/E01.mkv", 2000, seed: 2);
        src.File("Show/T02/E02.mkv", 3000, seed: 3);

        await using var engine = CopyEngine.Create();
        var result = await engine.Copy(Path.Combine(src.Path, "Show"), [dst.Path],
            new CopyOptions { Structure = Structure.OnlyFiles }).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(new JobResult(2, 1, 0, 0), result);
        Assert.Equal(["E01.mkv", "E02.mkv"],
            Directory.GetFiles(dst.Path).Select(f => Path.GetFileName(f)!).Order().ToArray());
    }

    [Fact]
    public async Task Cancelled_file_does_not_affect_other_targets()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var file = src.File("big.bin", 4 * 1024 * 1024);

        await using var engine = CopyEngine.Create();
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        tb.Pause();                                   // b no empieza: su transferencia queda pendiente
        var job = engine.Copy([file], [ta, tb]);
        await job.WhenPlanned.WaitAsync(Timeout, Ct);   // Copy vuelve al instante: se espera a que esté en cola
        var toB = job.GetTransfers().Single(t => t.TargetId == tb.Id);
        job.CancelFile(toB.Id);
        tb.Resume();

        var result = await job.Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(new JobResult(1, 0, 0, 1), result);
        Assertions.SameFile(file, Path.Combine(a.Path, "big.bin"));
        Assert.False(File.Exists(Path.Combine(b.Path, "big.bin")));
        Assertions.NoPartials(b.Path);
    }

    [Fact]
    public async Task Paused_targets_wait_and_finish_after_resume_without_blocking_others()
    {
        using var src = new TempDir("src");
        using var fast = new TempDir("fast");
        using var sharedPaused = new TempDir("sp");
        using var isoPaused = new TempDir("ip");
        var show = MakeShow(src);

        await using var engine = CopyEngine.Create(WithEmptyFiles);
        var tf = engine.AddTarget(fast.Path);
        var ts = engine.AddTarget(sharedPaused.Path);
        var ti = engine.AddTarget(isoPaused.Path, new TargetConfig { Read = Read.Isolated() });
        ts.Pause();
        ti.Pause();

        var job = engine.Copy([show], [tf, ts, ti]);
        // El destino no pausado termina aunque los otros dos estén pausados.
        var limit = DateTime.UtcNow + Timeout;   // nunca esperar sin límite
        while (engine.GetSnapshot().Targets.Single(t => t.Id == tf.Id).FilesDone < 5)
        {
            Assert.True(DateTime.UtcNow < limit, "El destino no pausado no terminó a tiempo.");
            await Task.Delay(20, Ct);
        }
        Assert.False(job.Completion.IsCompleted);
        Assert.Equal(0, engine.GetSnapshot().Targets.Single(t => t.Id == ts.Id).FilesDone);
        Assert.Equal(0, engine.GetSnapshot().Targets.Single(t => t.Id == ti.Id).FilesDone);

        ts.Resume();
        ti.Resume();
        var result = await job.Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(15, result.Completed);
        Assertions.SameTree(show, Path.Combine(sharedPaused.Path, "Show"));
        Assertions.SameTree(show, Path.Combine(isoPaused.Path, "Show"));
    }

    [Fact]
    public async Task Shared_target_paused_mid_file_is_detached_and_others_keep_going()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var file = src.File("movie.bin", 32 * 1024 * 1024);

        await using var engine = CopyEngine.Create(new EngineOptions { SharedRam = 8.MB(), SharedChunk = 1.MB() });
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path, new TargetConfig { Read = Read.Shared(maxRam: 2.MB()) });

        var events = new List<CopyEvent>();
        var startedB = new TaskCompletionSource();
        var listening = new TaskCompletionSource();
        var listener = Task.Run(async () =>
        {
            await foreach (var e in engine.SubscribeEvents(Ct).WithPrologue(listening))
            {
                lock (events) events.Add(e);
                if (e is FileStarted s && s.Transfer.TargetId == tb.Id && startedB.TrySetResult()) tb.Pause();   // solo la primera vez
                if (e is JobFinished) return;
            }
        }, Ct);
        await listening.Task;

        var job = engine.Copy([file], [ta, tb]);
        await startedB.Task.WaitAsync(Timeout, Ct);

        // a termina aunque b esté pausado a mitad del fichero.
        while (engine.GetSnapshot().Targets.Single(t => t.Id == ta.Id).FilesDone < 1)
            await Task.Delay(20, Ct);

        tb.Resume();
        var result = await job.Completion.WaitAsync(Timeout, Ct);
        await listener.WaitAsync(Timeout, Ct);

        Assert.Equal(new JobResult(2, 0, 0, 0), result);
        lock (events) Assert.Contains(events, e => e is FileRequeued r && r.Transfer.TargetId == tb.Id);
        Assertions.SameFile(file, Path.Combine(a.Path, "movie.bin"));
        Assertions.SameFile(file, Path.Combine(b.Path, "movie.bin"));
        Assertions.NoPartials(b.Path);
    }

    [Fact]
    public async Task Tiny_shared_ram_with_many_targets_does_not_deadlock()
    {
        using var src = new TempDir("src");
        var file = src.File("big.bin", 12 * 1024 * 1024);
        var dirs = Enumerable.Range(0, 5).Select(i => new TempDir($"t{i}")).ToList();
        try
        {
            await using var engine = CopyEngine.Create(new EngineOptions { SharedRam = 2.MB(), SharedChunk = 512.KB() });
            var result = await engine.Copy([file], dirs.Select(d => engine.AddTarget(d.Path)))
                .Completion.WaitAsync(Timeout, Ct);

            Assert.Equal(5, result.Completed);
            foreach (var d in dirs) Assertions.SameFile(file, Path.Combine(d.Path, "big.bin"));
        }
        finally
        {
            foreach (var d in dirs) d.Dispose();
        }
    }

    [Fact]
    public async Task Write_error_is_retried_then_reported_and_other_files_continue()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = MakeShow(src);
        // Un directorio con el nombre del fichero final impide renombrar el .xpart.
        dst.Sub("Show/T01/E02.mkv");

        await using var engine = CopyEngine.Create(WithEmptyFiles);
        var events = new List<CopyEvent>();
        var listening = new TaskCompletionSource();
        var listener = Task.Run(async () =>
        {
            await foreach (var e in engine.SubscribeEvents(Ct).WithPrologue(listening))
            {
                lock (events) events.Add(e);
                if (e is JobFinished) return;
            }
        }, Ct);
        await listening.Task;

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var options = new CopyOptions { RetryDelays = [TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(300)] };
        var result = await engine.Copy(show, [dst.Path], options).Completion.WaitAsync(Timeout, Ct);
        clock.Stop();
        await listener.WaitAsync(Timeout, Ct);
        Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(500), $"Los reintentos deben esperar: {clock.Elapsed}");

        Assert.Equal(new JobResult(4, 0, 1, 0), result);
        lock (events)
        {
            Assert.Equal(2, events.Count(e => e is FileRetrying));
            Assert.Single(events.OfType<FileFailed>());
        }
        Assertions.NoPartials(dst.Path);
    }

    [Fact]
    public async Task Files_can_be_added_to_a_running_job()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var first = src.File("first.bin", 2 * 1024 * 1024, seed: 1);
        var second = src.File("second.bin", 1024, seed: 2);

        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        target.Pause();
        var job = engine.Copy([first], [target]);
        job.Add(second);
        target.Resume();

        var result = await job.Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(2, result.Completed);
        Assertions.SameFile(first, Path.Combine(dst.Path, "first.bin"));
        Assertions.SameFile(second, Path.Combine(dst.Path, "second.bin"));
    }

    [Fact]
    public async Task Impossible_configurations_are_rejected_clearly()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var file = src.File("a.bin", 10);

        Assert.Throws<ArgumentException>(() => CopyEngine.Create(new EngineOptions { SharedRam = 4.MB() }));   // 7 MB no cabe en 4 MB
        Assert.Throws<ArgumentException>(() => CopyEngine.Create(new EngineOptions { SharedChunk = 0 }));

        await using var engine = CopyEngine.Create(new EngineOptions { SharedRam = 4.MB(), SharedChunk = 1.MB() });
        Assert.Throws<ArgumentException>(() =>
            engine.AddTarget(b.Path, new TargetConfig { Read = Read.Isolated(chunk: 8.MB(), maxRam: 4.MB()) }));

        var ta = engine.AddTarget(a.Path);
        Assert.Throws<InvalidOperationException>(() =>
            engine.AddTarget(a.Path, new TargetConfig { Read = Read.Isolated() }));
        Assert.Same(ta, engine.AddTarget(a.Path));

        Assert.Throws<DirectoryNotFoundException>(() => engine.AddTarget(Path.Combine(a.Path, "nope")));
    }

    [Fact]
    public void Defaults_match_the_design()
    {
        var engine = new EngineOptions();
        Assert.Equal(1.GB(), engine.SharedRam);               // presupuesto explícito, no medido
        Assert.Equal(MemoryMode.Bounded, engine.MemoryMode);  // como el Copier: cola acotada
        Assert.Equal(1.GB(), engine.KeepFreeRam);

        var target = new TargetConfig();
        Assert.Equal(Read.Shared(), target.Read);            // por defecto, la RAM por proceso
        Assert.Equal(WriteMode.Buffered, target.WriteMode);
        Assert.Equal(VerifyMode.Size, target.Verify);
        Assert.Equal(Read.Isolated(2.MB(), 200.MB()), Read.Isolated());

        Assert.Equal(7.MB(), engine.SharedChunk);

        var copy = new CopyOptions();
        Assert.Equal(Structure.NoStructure, copy.Structure);
        Assert.True(copy.SkipIdentical);
        Assert.Equal(TimeSpan.FromSeconds(100), copy.IdenticalTolerance);
        Assert.Equal(2, copy.Retries);
    }
}

internal static class AsyncEnumerableExtensions
{
    /// <summary>Marca <paramref name="started"/> en cuanto el suscriptor está escuchando.</summary>
    public static async IAsyncEnumerable<T> WithPrologue<T>(this IAsyncEnumerable<T> source, TaskCompletionSource started)
    {
        await using var e = source.GetAsyncEnumerator();
        var first = e.MoveNextAsync();
        started.TrySetResult();
        if (!await first) yield break;
        yield return e.Current;
        while (await e.MoveNextAsync()) yield return e.Current;
    }
}
