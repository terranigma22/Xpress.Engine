using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy.Tests;

/// <summary>Un test por cada fisura cerrada: ninguna debe volver a abrirse.</summary>
public sealed class HardeningTests
{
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

    [Fact]
    public async Task Same_file_to_same_target_twice_is_copied_once()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var file = src.File("a.bin", 300_000);

        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(dst.Path);
        target.Pause();                                   // que no empiece: queda en cola

        var first = engine.Copy([file], [target]);
        first.Add(file);                                  // otra vez, al mismo trabajo
        var second = engine.Copy([file], [target]);       // y otra, en un trabajo nuevo

        Assert.Equal(new JobResult(0, 1, 0, 0), await second.Completion.WaitAsync(Timeout, Ct));
        target.Resume();
        Assert.Equal(new JobResult(1, 1, 0, 0), await first.Completion.WaitAsync(Timeout, Ct));

        Assert.Equal(2, log.Of<FileSkipped>().Count(s => s.Code == ReasonCode.AlreadyQueued));
        Assertions.SameFile(file, Path.Combine(dst.Path, "a.bin"));
        Assert.Equal(0, engine.ActiveDestinationCount);
        Assert.Equal(0, engine.ActiveTransferCount);
    }

    [Fact]
    public async Task Many_copies_from_the_same_origin_never_read_at_the_same_time()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var files = Enumerable.Range(1, 6).Select(i => src.File($"f{i}.bin", 1_500_000, seed: i)).ToList();

        await using var engine = CopyEngine.Create(new EngineOptions { SharedRam = 8.MB(), SharedChunk = 128.KB() });
        var targets = new[] { engine.AddTarget(a.Path), engine.AddTarget(b.Path) };

        // Se tiran 7 copias seguidas desde el mismo disco, sin esperar a ninguna.
        var jobs = files.Select(f => engine.Copy([f], targets)).ToList();
        jobs.Add(engine.Copy([files[0]], targets));
        await Task.WhenAll(jobs.Select(j => j.Completion)).WaitAsync(Timeout, Ct);

        var reads = Assert.Single(engine.MaxReadsByVolume);   // un solo volumen de origen...
        Assert.Equal(1, reads.Value);                         // ...y nunca dos lecturas a la vez
        foreach (var f in files)
        {
            Assertions.SameFile(f, Path.Combine(a.Path, Path.GetFileName(f)));
            Assertions.SameFile(f, Path.Combine(b.Path, Path.GetFileName(f)));
        }
    }

    [Fact]
    public async Task Paused_shared_target_never_blocks_the_others_even_with_small_files()
    {
        using var src = new TempDir("src");
        using var fast = new TempDir("fast");
        using var paused = new TempDir("paused");
        for (var i = 1; i <= 6; i++) src.File($"Show/e{i}.bin", 200_000, seed: i);
        var show = Path.Combine(src.Path, "Show");

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { Io = io });
        var tf = engine.AddTarget(fast.Path);
        var tp = engine.AddTarget(paused.Path);           // MaxLag por defecto (64 MB): su cola nunca se llena

        // Se pausa justo al empezar su primer fichero: el escritor se queda esperando con un bloque.
        var pausedOnce = 0;
        io.OnStarted = info =>
        {
            if (info.TargetId == tp.Id && Interlocked.Exchange(ref pausedOnce, 1) == 0) tp.Pause();
        };

        var job = engine.Copy([show], [tf, tp]);

        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single(t => t.Id == tf.Id).FilesDone == 6,
            "el destino no pausado termina sus 6 ficheros");
        Assert.True(tp.IsPaused);
        Assert.False(job.Completion.IsCompleted);

        tp.Resume();
        Assert.Equal(new JobResult(12, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assertions.SameTree(show, Path.Combine(paused.Path, "Show"));
        Assertions.NoPartials(paused.Path);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Source_changed_during_copy_is_detected_and_copied_again(bool isolated)
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var file = src.File("growing.bin", 2_000_000, seed: 1);

        // Limitar RAM: el lector compartido no se adelanta más de 128 KB al escritor, así el cambio
        // llega seguro con el fichero a medio leer (si no, podría haberlo leído entero antes).
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB(), LimitRam = true, ExtraRam = 0 }, new EngineServices { Io = io });
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(dst.Path, isolated
            ? new TargetConfig { Read = Read.Isolated(chunk: 64.KB(), maxRam: 128.KB()) }
            : new TargetConfig { Read = Read.Shared(maxRam: 128.KB()) });

        // Primer intento: el fichero cambia justo después de empezar a copiarlo.
        var changed = 0;
        io.OnStarted = _ =>
        {
            if (Interlocked.Exchange(ref changed, 1) != 0) return;
            using var stream = new FileStream(file, FileMode.Append);
            stream.Write(new byte[50_000]);
        };

        var options = new CopyOptions { RetryDelays = [TimeSpan.Zero] };
        var result = await engine.Copy([file], [target], options).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(new JobResult(1, 0, 0, 0), result);
        await log.WaitForAsync(e => e is JobFinished);
        Assert.Contains(log.Of<FileRetrying>(), r => r.Code == ReasonCode.SourceChanged);
        Assertions.SameFile(file, Path.Combine(dst.Path, "growing.bin"));   // la versión nueva, entera
    }

    public static TheoryData<int> DisposeSeeds => [.. Enumerable.Range(1, 40)];

    [Theory]
    [MemberData(nameof(DisposeSeeds))]
    public async Task Closing_the_engine_in_the_middle_of_anything_never_hangs(int seed)
    {
        var random = new Random(seed);
        using var src = new TempDir("src");
        for (var i = 0; i < 6; i++) src.File($"Show/f{i}.bin", random.Next(0, 3_000_000), seed: seed * 10 + i);
        var dirs = Enumerable.Range(0, 3).Select(i => new TempDir($"t{i}")).ToList();
        try
        {
            var engine = CopyEngine.Create(new EngineOptions { SharedRam = 1.MB(), SharedChunk = 64.KB() });
            var targets = new[]
            {
                engine.AddTarget(dirs[0].Path, new TargetConfig { Read = Read.Shared(maxRam: 128.KB()) }),
                engine.AddTarget(dirs[1].Path),
                engine.AddTarget(dirs[2].Path, new TargetConfig { Read = Read.Isolated(chunk: 32.KB(), maxRam: 64.KB()) }),
            };
            var job = engine.Copy([Path.Combine(src.Path, "Show")], targets,
                new CopyOptions { RetryDelays = [TimeSpan.FromSeconds(30)] });
            if (random.Next(2) == 0) targets[random.Next(3)].Pause();
            await Task.Delay(random.Next(0, 40), Ct);

            try { await engine.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct); }
            catch (TimeoutException) { Assert.Fail("Se colgó al cerrar el engine."); }
            try { await job.Completion.WaitAsync(TimeSpan.FromSeconds(10), Ct); }   // el trabajo también se cierra
            catch (TimeoutException) { Assert.Fail("El trabajo no terminó tras cerrar el engine."); }
            foreach (var d in dirs) Assertions.NoPartials(d.Path);
        }
        finally
        {
            foreach (var d in dirs) d.Dispose();
        }
    }

    [Fact]
    public void Permanent_errors_are_recognised_by_their_code()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(ReasonCode.DiskFull, Errors.Permanent(new IOException("x", unchecked((int)0x80070070))));
            Assert.Equal(ReasonCode.FileTooLarge, Errors.Permanent(new IOException("x", unchecked((int)0x800700DF))));
            Assert.Null(Errors.Permanent(new IOException("x", unchecked((int)0x80070020))));   // fichero en uso
        }
        else
        {
            Assert.Equal(ReasonCode.DiskFull, Errors.Permanent(new IOException("x", 28)));       // ENOSPC
            Assert.Equal(ReasonCode.FileTooLarge, Errors.Permanent(new IOException("x", 27)));       // EFBIG
            Assert.Null(Errors.Permanent(new IOException("x", 5)));                          // EIO: se reintenta
        }
        Assert.NotNull(Errors.Permanent(new PathTooLongException()));
        Assert.Null(Errors.Permanent(new InvalidOperationException()));
    }

    [Fact]
    public async Task Cancel_while_waiting_for_a_retry_closes_the_job_at_once()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var file = src.File("a.bin", 10_000);
        dst.Sub("a.bin");                                 // un directorio con ese nombre impide terminar

        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var job = engine.Copy([file], [engine.AddTarget(dst.Path)],
            new CopyOptions { RetryDelays = [TimeSpan.FromMinutes(5)] });

        await log.WaitForAsync(e => e is FileRetrying);
        job.Cancel();

        Assert.Equal(new JobResult(0, 0, 0, 1), await job.Completion.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        Assertions.NoPartials(dst.Path);
        Assert.Equal(0, engine.ActiveTransferCount);
    }

    [Fact]
    public async Task Source_and_destination_being_the_same_file_is_skipped()
    {
        using var src = new TempDir("src");
        var file = src.File("Show/a.bin", 10_000, seed: 3);
        var before = File.ReadAllBytes(file);

        await using var engine = CopyEngine.Create();
        // Destino = la carpeta que contiene "Show": el destino calculado es el propio origen.
        var result = await engine.Copy(Path.Combine(src.Path, "Show"), [src.Path],
            new CopyOptions { SkipIdentical = false }).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(new JobResult(0, 1, 0, 0), result);
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task Copy_returns_at_once_and_a_missing_path_does_not_stop_the_rest()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var good = src.File("ok.bin", 50_000);
        var missing = Path.Combine(src.Path, "no-existe");

        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var job = engine.Copy([missing, good], [engine.AddTarget(dst.Path)]);

        Assert.Equal(new JobResult(1, 0, 1, 0), await job.Completion.WaitAsync(Timeout, Ct));
        await log.WaitForAsync(e => e is ItemFailed f && f.Path == missing);
        Assertions.SameFile(good, Path.Combine(dst.Path, "ok.bin"));
    }

    [Fact]
    public async Task Readers_and_writers_exist_only_while_there_is_work()
    {
        using var src = new TempDir("src");
        using var shared = new TempDir("shared");
        using var isolated = new TempDir("isolated");
        var first = src.File("first.bin", 800_000, seed: 1);
        var second = src.File("second.bin", 800_000, seed: 2);

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        var targets = new[]
        {
            engine.AddTarget(shared.Path),
            engine.AddTarget(isolated.Path, new TargetConfig { Read = Read.Isolated() }),
        };
        Assert.Equal(0, engine.ActiveReaderCount);
        Assert.Equal(0, engine.ActiveIsolatedWriterCount);

        await engine.Copy([first], targets).Completion.WaitAsync(Timeout, Ct);
        await WaitUntilAsync(() => engine.ActiveReaderCount == 0 && engine.ActiveIsolatedWriterCount == 0,
            "lector y escritor desaparecen al terminar");

        // Llega trabajo nuevo: se crean otra vez, solos.
        await engine.Copy([second], targets).Completion.WaitAsync(Timeout, Ct);
        await WaitUntilAsync(() => engine.ActiveReaderCount == 0 && engine.ActiveIsolatedWriterCount == 0,
            "y vuelven a desaparecer");

        foreach (var dir in new[] { shared.Path, isolated.Path })
        {
            Assertions.SameFile(first, Path.Combine(dir, "first.bin"));
            Assertions.SameFile(second, Path.Combine(dir, "second.bin"));
        }
    }

    [Fact]
    public async Task Each_source_volume_gets_its_own_reader_and_never_two()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        for (var i = 0; i < 4; i++)
        {
            src.File($"volA/a{i}.bin", 700_000, seed: i);
            src.File($"volB/b{i}.bin", 700_000, seed: 10 + i);
        }

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { VolumeResolver = new FakeVolumes(path => path.Contains("volA", StringComparison.Ordinal) ? "A" : "B") });
        // Simula dos discos: lo que está bajo "volA" es un volumen y lo demás otro.
        var target = engine.AddTarget(dst.Path);

        var jobs = new[]
        {
            engine.Copy([Path.Combine(src.Path, "volA"), Path.Combine(src.Path, "volB")], [target]),
            engine.Copy([Path.Combine(src.Path, "volA")], [target]),   // otra vez desde A: se omite, va a la misma cola
        };
        await Task.WhenAll(jobs.Select(j => j.Completion)).WaitAsync(Timeout, Ct);

        var reads = engine.MaxReadsByVolume;
        Assert.Equal(["A", "B"], reads.Keys.Order().ToArray());
        Assert.All(reads.Values, max => Assert.Equal(1, max));
        Assertions.SameTree(Path.Combine(src.Path, "volA"), Path.Combine(dst.Path, "volA"));
        Assertions.SameTree(Path.Combine(src.Path, "volB"), Path.Combine(dst.Path, "volB"));
    }

    [Fact]
    public async Task Failed_files_are_read_again_by_a_new_reader_after_the_old_one_is_gone()
    {
        using var src = new TempDir("src");
        using var good = new TempDir("good");
        using var bad = new TempDir("bad");
        for (var i = 0; i < 5; i++) src.File($"Show/e{i}.bin", 400_000, seed: i);
        var show = Path.Combine(src.Path, "Show");
        // En "bad", 3 ficheros no se pueden terminar: hay un directorio con su nombre final.
        foreach (var i in new[] { 1, 2, 4 }) bad.Sub($"Show/e{i}.bin");

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        await using var log = await EventLog.StartAsync(engine);
        var targets = new[] { engine.AddTarget(good.Path), engine.AddTarget(bad.Path) };

        var job = engine.Copy([show], targets, new CopyOptions { RetryDelays = [TimeSpan.FromSeconds(1)] });

        // Los 3 fallan, el lector termina su cola y desaparece mientras esperan el reintento.
        await log.WaitForAsync(e => e is FileRetrying, TimeSpan.FromSeconds(20));
        await WaitUntilAsync(() => engine.ActiveReaderCount == 0 && log.Of<FileRetrying>().Count() == 3,
            "el lector desaparece con los 3 reintentos pendientes");
        Assert.False(job.Completion.IsCompleted);

        // Se arregla el destino antes del reintento: un lector nuevo vuelve a leer solo esos 3.
        foreach (var i in new[] { 1, 2, 4 }) Directory.Delete(Path.Combine(bad.Path, "Show", $"e{i}.bin"));

        Assert.Equal(new JobResult(10, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assertions.SameTree(show, Path.Combine(good.Path, "Show"));
        Assertions.SameTree(show, Path.Combine(bad.Path, "Show"));
        var started = log.Of<FileStarted>().ToList();
        Assert.Equal(5, started.Count(s => s.Transfer.TargetId == targets[0].Id));   // el bueno no se repite
        Assert.Equal(8, started.Count(s => s.Transfer.TargetId == targets[1].Id));   // 5 + 3 reintentos
        await WaitUntilAsync(() => engine.ActiveReaderCount == 0, "y el lector nuevo también desaparece");
    }
}
