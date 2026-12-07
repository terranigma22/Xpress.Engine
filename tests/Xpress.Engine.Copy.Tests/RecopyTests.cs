namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Volver a tirar lo mismo a un dispositivo (porque lo borraron allí) se copia, pero no cuenta:
/// las estadísticas y los cobros ven cada fichero una sola vez por destino.
/// </summary>
public sealed class RecopyTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Same_files_thrown_again_after_deleting_them_are_copied_but_not_counted_twice()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 2 * 1024 * 1024, seed: 1);
        src.File("Show/E02.mkv", 700_000, seed: 2);
        var show = Path.Combine(src.Path, "Show");

        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(dst.Path);

        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        var first = engine.GetSnapshot().Targets.Single();

        // El operador borra lo copiado en el dispositivo y vuelve a tirar lo mismo.
        Directory.Delete(Path.Combine(dst.Path, "Show"), recursive: true);
        var again = await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(2, again.Completed);                       // se copió de verdad
        Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));
        var second = engine.GetSnapshot().Targets.Single();
        Assert.Equal(first.FilesDone, second.FilesDone);        // pero no cuenta otra vez
        Assert.Equal(first.FilesTotal, second.FilesTotal);
        Assert.Equal(first.BytesDone, second.BytesDone);
        Assert.Equal(first.BytesTotal, second.BytesTotal);
        Assert.Equal(2, second.FilesRecopied);
        Assert.Equal(100, second.Percent);

        var delivered = target.GetDelivered();
        Assert.Equal(2, delivered.Count);                       // una entrada por fichero, nunca repetida
        Assert.All(delivered, d => Assert.Equal(2, d.Copies));

        // Los eventos llegan por su canal: se espera a tener los dos de la recopia.
        var limit = DateTime.UtcNow + Timeout;
        while (log.Of<FileCompleted>().Count(c => c.Repeat) < 2 && DateTime.UtcNow < limit) await Task.Delay(20, Ct);
        var completed = log.Of<FileCompleted>().ToList();
        Assert.Equal(2, completed.Count(c => !c.Repeat));       // lo que se cobra
        Assert.Equal(2, completed.Count(c => c.Repeat));
    }

    [Fact]
    public async Task Deleting_updates_the_device_stats_and_copying_again_counts_once()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 1_000_000, seed: 1);
        src.File("Show/E02.mkv", 2_000_000, seed: 2);
        src.File("Show/E03.mkv", 3_000_000, seed: 3);
        var show = Path.Combine(src.Path, "Show");

        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        var first = engine.GetSnapshot().Targets.Single();
        Assert.Equal((3, 6_000_000L), (first.FilesDone, first.BytesDone));

        // Se borra uno desde la app: las estadísticas dicen lo que hay ahora, no lo que hubo.
        var deleted = target.Delete([Path.Combine("Show", "E02.mkv")]);
        Assert.Equal(1, deleted.Files);
        Assert.Equal(2, target.GetDelivered().Count);
        var afterDelete = engine.GetSnapshot().Targets.Single();
        Assert.Equal((2, 4_000_000L), (afterDelete.FilesDone, afterDelete.BytesDone));
        Assert.Equal((2, 4_000_000L), (afterDelete.FilesTotal, afterDelete.BytesTotal));

        // Se vuelve a tirar: se copia solo el que falta y las estadísticas vuelven a 3 y 6 MB.
        var again = await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(1, again.Completed);
        Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));

        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal((3, 6_000_000L), (t.FilesDone, t.BytesDone));
        Assert.Equal((3, 6_000_000L), (t.FilesTotal, t.BytesTotal));
        Assert.Equal(1, t.FilesRecopied);                       // es una recopia: se borró y volvió, no se cobra otra vez
        Assert.Equal(100, t.Percent);
        Assert.Equal(2, target.GetDelivered().Single(d => d.RelativePath.EndsWith("E02.mkv")).Copies);

        // Y así todas las veces: nunca se cuentan 6 ficheros.
        target.Delete([Path.Combine("Show", "E02.mkv")]);
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        var thrice = engine.GetSnapshot().Targets.Single();
        Assert.Equal((3, 6_000_000L), (thrice.FilesDone, thrice.BytesDone));
    }

    [Fact]
    public async Task Replacing_a_delivered_file_with_other_content_still_counts_once()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var file = src.File("E01.mkv", 500_000, seed: 1);

        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([file], [target]).Completion.WaitAsync(Timeout, Ct);

        src.File("E01.mkv", 600_000, seed: 9);                  // otro contenido con el mismo nombre
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(5));
        await engine.Copy([file], [target]).Completion.WaitAsync(Timeout, Ct);

        // Se reemplaza en el dispositivo, pero es la misma ruta: una sola entrega, un solo cobro.
        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal(1, t.FilesDone);
        Assert.Equal(1, t.FilesRecopied);
        Assert.Equal(600_000, new FileInfo(Path.Combine(dst.Path, "E01.mkv")).Length);
        var d = Assert.Single(target.GetDelivered());
        Assert.Equal(600_000, d.Length);                       // el registro dice cómo es ahora
        Assert.Equal(2, d.Copies);
    }

    // El mismo fichero en dos orígenes distintos (disco A y disco B) es el mismo fichero.
    [Theory]
    [InlineData(1000)]          // mismo tamaño, fecha muy distinta → se reemplaza
    [InlineData(2000)]          // otro tamaño → se reemplaza
    public async Task The_same_file_from_another_origin_is_never_charged_twice(int sizeInB)
    {
        using var a = new TempDir("A");
        using var b = new TempDir("B");
        using var dst = new TempDir("dst");
        var fromA = a.File("E01.mkv", 1000, seed: 1);
        var fromB = b.File("E01.mkv", sizeInB, seed: 2);
        File.SetLastWriteTimeUtc(fromB, File.GetLastWriteTimeUtc(fromA).AddHours(3));

        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([fromA], [target]).Completion.WaitAsync(Timeout, Ct);
        await engine.Copy([fromB], [target]).Completion.WaitAsync(Timeout, Ct);

        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal(1, t.FilesDone);
        Assert.Equal(1, t.FilesRecopied);
        Assert.Equal(sizeInB, t.BytesDone);                     // el tamaño que hay ahora en el dispositivo
        var d = Assert.Single(target.GetDelivered());
        Assert.Equal(fromB, d.SourcePath);                      // el registro sabe de dónde vino la última copia
        Assert.Equal(2, d.Copies);
        await log.WaitForAsync(e => e is FileCompleted { Repeat: true }, Timeout);
        Assert.Equal(1, log.Of<FileCompleted>().Count(c => !c.Repeat));   // lo que se cobra
    }

    [Fact]
    public async Task The_same_file_from_another_origin_that_is_identical_is_skipped()
    {
        using var a = new TempDir("A");
        using var b = new TempDir("B");
        using var dst = new TempDir("dst");
        var fromA = a.File("E01.mkv", 1000, seed: 1);
        var fromB = b.File("E01.mkv", 1000, seed: 1);
        File.SetLastWriteTimeUtc(fromB, File.GetLastWriteTimeUtc(fromA).AddSeconds(30));   // dentro de ±100 s

        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([fromA], [target]).Completion.WaitAsync(Timeout, Ct);
        var again = await engine.Copy([fromB], [target]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(1, again.Skipped);                         // «ya estaba»: ni se copia ni cuenta
        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal(1, t.FilesDone);
        Assert.Equal(0, t.FilesRecopied);
        Assert.Equal(1, Assert.Single(target.GetDelivered()).Copies);
    }

    [Fact]
    public async Task The_same_file_from_another_origin_while_the_first_is_queued_is_skipped()
    {
        using var a = new TempDir("A");
        using var b = new TempDir("B");
        using var dst = new TempDir("dst");
        var fromA = a.File("E01.mkv", 1000, seed: 1);
        var fromB = b.File("E01.mkv", 2000, seed: 2);

        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        target.Pause();
        var first = engine.Copy([fromA], [target]);
        await first.WhenPlanned.WaitAsync(Timeout, Ct);
        var second = await engine.Copy([fromB], [target]).Completion.WaitAsync(Timeout, Ct);
        target.Resume();
        await first.Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(1, second.Skipped);                        // «ya está en cola hacia este destino»
        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal(1, t.FilesDone);
        Assert.Equal(1, Assert.Single(target.GetDelivered()).Copies);
    }

    [Fact]
    public async Task The_same_files_to_another_device_do_count()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var file = src.File("E01.mkv", 400_000, seed: 1);

        await using var engine = CopyEngine.Create();
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        await engine.Copy([file], [ta]).Completion.WaitAsync(Timeout, Ct);
        await engine.Copy([file], [tb]).Completion.WaitAsync(Timeout, Ct);

        Assert.All(engine.GetSnapshot().Targets, t => Assert.Equal(1, t.FilesDone));
    }

    [Fact]
    public async Task Throwing_again_lowers_the_visible_progress_and_brings_it_back_to_100()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 1024 * 1024, seed: 1);
        src.File("Show/E02.mkv", 1024 * 1024, seed: 2);
        var show = Path.Combine(src.Path, "Show");

        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        Directory.Delete(Path.Combine(dst.Path, "Show"), recursive: true);

        // En pausa: la recopia queda planificada sin escribir nada, para mirar el progreso con calma.
        target.Pause();
        var job = engine.Copy([show], [target]);
        await job.WhenPlanned.WaitAsync(Timeout, Ct);

        var waiting = engine.GetSnapshot().Targets.Single();
        // Borrados y tirados otra vez: se ve como una copia nueva de esos 2 (0 % y 0 de 2 MB). Los
        // contadores dicen lo que hay en el dispositivo: 0 de 2, sabido antes de escribir nada.
        Assert.Equal(0, waiting.Percent, precision: 1);
        Assert.Equal((0L, 2L * 1024 * 1024), (waiting.ProgressDone, waiting.ProgressTotal));
        Assert.Equal((0, 2), (waiting.FilesDone, waiting.FilesTotal));
        Assert.Equal(0, waiting.FilesRecopying);               // no hay nada que reemplazar
        Assert.Equal(2 * 1024 * 1024, waiting.BytesTotal);

        target.Resume();
        await job.Completion.WaitAsync(Timeout, Ct);
        var done = engine.GetSnapshot().Targets.Single();
        Assert.Equal(100, done.Percent);
        Assert.Equal(0, done.FilesRecopying);
        Assert.Equal(2, done.FilesDone);
        Assert.Equal(2 * 1024 * 1024, done.BytesDone);
        Assert.Equal(2, done.FilesRecopied);                   // ya se entregaron: no se cobran otra vez
    }

    [Fact]
    public async Task Cancelling_does_not_look_like_everything_was_copied()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var a = src.File("a.bin", 1024 * 1024, seed: 1);
        var b = src.File("b.bin", 1024 * 1024, seed: 2);
        var c = src.File("c.bin", 1024 * 1024, seed: 3);
        var d = src.File("d.bin", 1024 * 1024, seed: 4);

        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([a, b], [target]).Completion.WaitAsync(Timeout, Ct);

        // Se tiran dos más con el destino en pausa y se cancelan sin que se copien.
        target.Pause();
        var job = engine.Copy([c, d], [target]);
        await job.WhenPlanned.WaitAsync(Timeout, Ct);
        target.Cancel();
        await job.Completion.WaitAsync(Timeout, Ct);

        var cancelled = engine.GetSnapshot().Targets.Single();
        Assert.Equal(50, cancelled.Percent, precision: 1);     // no «100 %»: la mitad se canceló
        Assert.Equal(2, cancelled.FilesCancelledRecent);
        Assert.Equal(2, cancelled.FilesCancelled);
        Assert.Equal(2, cancelled.FilesDone);                  // lo entregado no cambia
        Assert.Equal(2, cancelled.FilesTotal);

        // Una tirada nueva: lo cancelado deja de pesar y el progreso vuelve a llegar a 100.
        target.Resume();
        var e = src.File("e.bin", 1024 * 1024, seed: 5);
        await engine.Copy([e], [target]).Completion.WaitAsync(Timeout, Ct);
        var after = engine.GetSnapshot().Targets.Single();
        Assert.Equal(100, after.Percent);
        Assert.Equal(0, after.FilesCancelledRecent);
        Assert.Equal(2, after.FilesCancelled);                 // el histórico de la sesión se mantiene
        Assert.Equal(3, after.FilesDone);
    }

    [Fact]
    public async Task Copying_while_a_delete_is_still_running_never_loses_a_file()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        for (var i = 0; i < 20; i++) src.File($"Lote/f{i:00}.bin", 10_000 + i, seed: i);
        var lote = Path.Combine(src.Path, "Lote");

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(null, new EngineServices { Io = io });
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([lote], [target], new CopyOptions { SkipIdentical = true }).Completion.WaitAsync(Timeout, Ct);

        // El borrado se queda parado en su primer fichero, como en un dispositivo lento.
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        io.OnDelete = _ => { started.Set(); release.Wait(Timeout); };
        var victims = Enumerable.Range(0, 5).Select(i => Path.Combine("Lote", $"f{i:00}.bin")).ToList();
        var deleting = Task.Run(() => target.Delete(victims), Ct);
        Assert.True(started.Wait(Timeout, Ct));

        // Se vuelve a tirar el lote mientras se borra: el plan espera al borrado.
        var job = engine.Copy([lote], [target], new CopyOptions { SkipIdentical = true });
        await Task.Delay(200, Ct);
        io.OnDelete = null;
        release.Set();
        Assert.Equal(5, (await deleting.WaitAsync(Timeout, Ct)).Files);
        var result = await job.Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(5, result.Completed);                     // lo borrado vuelve; lo demás es idéntico
        Assertions.SameTree(lote, Path.Combine(dst.Path, "Lote"));
        var t = engine.GetSnapshot().Targets.Single();
        var bytes = Directory.EnumerateFiles(lote).Sum(f => new FileInfo(f).Length);
        Assert.Equal((20, 20), (t.FilesDone, t.FilesTotal));
        Assert.Equal((bytes, bytes), (t.BytesDone, t.BytesTotal));
    }

    [Fact]
    public async Task Thrown_again_after_deleting_some_outside_the_totals_match_the_disk()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        for (var i = 0; i < 30; i++) src.File($"Lote/f{i:00}.bin", 5_000 + i, seed: i);
        var lote = Path.Combine(src.Path, "Lote");
        var bytes = Directory.EnumerateFiles(lote).Sum(f => new FileInfo(f).Length);

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(null, new EngineServices { Io = io });
        var target = engine.AddTarget(dst.Path);
        var options = new CopyOptions { SkipIdentical = true };
        await engine.Copy([lote], [target], options).Completion.WaitAsync(Timeout, Ct);

        // Se borran 10 desde fuera (Finder, Explorador) y se vuelve a tirar enseguida, quizá antes
        // del aviso del sistema: el total se sabe al planificar, no crece según terminan.
        for (var i = 0; i < 10; i++) File.Delete(Path.Combine(dst.Path, "Lote", $"f{i:00}.bin"));
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        io.BeforeWrite = (_, _) => hold.Task;
        var job = engine.Copy([lote], [target], options);
        var until = DateTime.UtcNow.AddSeconds(20);
        while (engine.GetSnapshot().Targets.Single().Running.Count == 0)
        {
            Assert.True(DateTime.UtcNow < until, "La copia no empezó.");
            await Task.Delay(20, Ct);
        }
        var planned = engine.GetSnapshot().Targets.Single();
        Assert.Equal((20, 30), (planned.FilesDone, planned.FilesTotal));
        Assert.Equal(bytes, planned.BytesTotal);
        hold.SetResult();
        var again = await job.Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(10, again.Completed);
        Assertions.SameTree(lote, Path.Combine(dst.Path, "Lote"));
        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal((30, 30), (t.FilesDone, t.FilesTotal));
        Assert.Equal((bytes, bytes), (t.BytesDone, t.BytesTotal));
        Assert.Equal(10, t.FilesRecopied);                     // ya se entregaron: no se cobran otra vez
    }

    [Fact]
    public async Task Thrown_again_after_deleting_the_totals_are_known_before_copying()
    {
        // El usuario ve desde el principio cuánto va a haber: los borrados que vuelven no se suman
        // uno a uno según terminan.
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        for (var i = 0; i < 20; i++) src.File($"Lote/f{i:00}.bin", 5_000 + i, seed: i);
        var lote = Path.Combine(src.Path, "Lote");
        var bytes = Directory.EnumerateFiles(lote).Sum(f => new FileInfo(f).Length);

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(null, new EngineServices { Io = io });
        var target = engine.AddTarget(dst.Path);
        var options = new CopyOptions { SkipIdentical = true };
        await engine.Copy([lote], [target], options).Completion.WaitAsync(Timeout, Ct);

        // Se borran 8 y el engine ya lo sabe (borrado desde la app, o el aviso del sistema).
        for (var i = 0; i < 8; i++)
        {
            File.Delete(Path.Combine(dst.Path, "Lote", $"f{i:00}.bin"));
            lock (engine.Sync) target.Work.Deliveries.Forget(Path.Combine("Lote", $"f{i:00}.bin"));
        }
        var gone = engine.GetSnapshot().Targets.Single();
        Assert.Equal((12, 12), (gone.FilesDone, gone.FilesTotal));

        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        io.BeforeWrite = (_, _) => hold.Task;
        var again = engine.Copy([lote], [target], options);
        var until = DateTime.UtcNow.AddSeconds(20);
        while (engine.GetSnapshot().Targets.Single().Running.Count == 0)
        {
            Assert.True(DateTime.UtcNow < until, "La copia no empezó.");
            await Task.Delay(20, Ct);
        }

        // Nada escrito aún: el total ya es el de todo el lote.
        var planned = engine.GetSnapshot().Targets.Single();
        Assert.Equal((12, 20), (planned.FilesDone, planned.FilesTotal));
        Assert.Equal(bytes, planned.BytesTotal);
        Assert.Equal(0, planned.FilesRecopying);        // no hay nada que reemplazar: vuelven a estar

        hold.SetResult();
        var result = await again.Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(8, result.Completed);
        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal((20, 20), (t.FilesDone, t.FilesTotal));
        Assert.Equal((bytes, bytes), (t.BytesDone, t.BytesTotal));
        Assert.Equal(8, t.FilesRecopied);                // ya se entregaron: no se cobran otra vez
        Assert.Equal(100, t.Percent);
    }

    [Fact]
    public async Task A_delete_noticed_during_a_recopy_does_not_lose_the_counters()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var file = src.File("Show/E01.mkv", 3 * 1024 * 1024, seed: 1);
        src.File("Show/E02.mkv", 1_000_000, seed: 2);
        var show = Path.Combine(src.Path, "Show");

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(null, new EngineServices { Io = io });
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        var first = engine.GetSnapshot().Targets.Single();

        // Se borra fuera y se vuelve a tirar. A mitad de la recopia llega el aviso del borrado.
        File.Delete(Path.Combine(dst.Path, "Show", "E01.mkv"));
        var noticed = 0;
        io.BeforeWrite = (_, _) =>
        {
            if (Interlocked.Exchange(ref noticed, 1) == 0)
                lock (engine.Sync) target.Work.Deliveries.Forget(Path.Combine("Show", "E01.mkv"));
            return Task.CompletedTask;
        };
        await engine.Copy([file], [target], new CopyOptions { Structure = Structure.KeepFolder }).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(1, noticed);
        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal((first.FilesDone, first.BytesDone), (t.FilesDone, t.BytesDone));
        Assert.Equal((first.FilesTotal, first.BytesTotal), (t.FilesTotal, t.BytesTotal));
        Assert.Equal(1, t.FilesRecopied);
        Assert.Equal(2, target.GetDelivered().Count);
    }
}
