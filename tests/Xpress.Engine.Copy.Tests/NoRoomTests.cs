namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Un destino con poco sitio: al encolar se corta en orden (desde el primero que no cabe, ese y lo que
/// lo sigue va a «No caben»), nada de eso es un fallo ni cuenta en el dispositivo, y la lista se
/// re-encola a mano o sola cuando hay sitio, se quita o se vacía. También el orden natural de la tirada.
/// </summary>
public sealed class NoRoomTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Una carpeta del disco con una capacidad de mentira: el libre es la capacidad menos lo que hay
    /// dentro (parciales incluidos). Lo demás, el driver de serie.
    /// </summary>
    private sealed class SpaceDriver(string root, long capacity) : ITargetDriver
    {
        private readonly FileSystemTargetDriver _inner = new(root);
        public long Capacity { get; set; } = capacity;
        public bool Unknown { get; set; }
        public bool Throws { get; set; }
        public string Root => _inner.Root;
        public TargetDriverCapabilities Capabilities => _inner.Capabilities;
        public bool RootExists() => _inner.RootExists();
        public bool Responds() => _inner.Responds();
        public long? FreeSpace()
        {
            if (Throws) throw new IOException("sin respuesta");
            if (Unknown) return null;
            var used = Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
                .Sum(f => { try { return new FileInfo(f).Length; } catch (IOException) { return 0; } });
            return Math.Max(0, Capacity - used);
        }
        public IReadOnlyList<TargetFileStat?> Stat(IReadOnlyList<string> paths) => _inner.Stat(paths);
        public ITargetPart OpenPart(TargetPartRequest request, Action<string>? abandoned = null) => _inner.OpenPart(request, abandoned);
        public bool DeletePart(string path) => _inner.DeletePart(path);
        public Guid? ReadMarker() => _inner.ReadMarker();
        public void WriteMarker(Guid sessionId) => _inner.WriteMarker(sessionId);
        public void DeleteMarker() => _inner.DeleteMarker();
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

    /// <summary>Una carpeta «Show» con ficheros de esos tamaños, en este orden natural: «1 A», «2 B»…</summary>
    private static string MakeShow(TempDir src, params long[] sizes)
    {
        for (var i = 0; i < sizes.Length; i++) src.File($"Show/{i + 1} {(char)('A' + i)}.bin", sizes[i], seed: i);
        return Path.Combine(src.Path, "Show");
    }

    private static string Name(int i) => $"{i + 1} {(char)('A' + i)}.bin";
    private static string Rel(int i) => Path.Combine("Show", Name(i));

    [Fact]
    public void Requeues_by_itself_by_default()
    {
        Assert.True(new TargetConfig().AutoRequeueNoRoom);
    }

    [Fact]
    public async Task A_drop_is_queued_and_copied_in_natural_order()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        foreach (var name in new[] { "Cap 10", "Cap 2", "Cap 1" }) src.File($"Serie/{name}.bin", 10_000, seed: name.Length);
        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(dst.Path, new TargetConfig { Read = Read.Isolated(chunk: 64.KB(), maxRam: 256.KB()) });
        target.Pause();

        var job = engine.Copy([Path.Combine(src.Path, "Serie")], [target]);
        await WaitUntilAsync(() => target.WorkCount == 3, "se encola todo");
        Assert.Equal(["Cap 1.bin", "Cap 2.bin", "Cap 10.bin"], target.GetWork().Select(w => Path.GetFileName(w.Path)));

        target.Resume();
        await job.Completion.WaitAsync(Timeout, Ct);
        // Los eventos viajan por un canal: el último puede llegar después de Completion.
        await log.WaitForAsync(_ => log.Of<FileCompleted>().Count() >= 3);
        Assert.Equal(["Cap 1.bin", "Cap 2.bin", "Cap 10.bin"],
            log.Of<FileCompleted>().Select(e => Path.GetFileName(e.Transfer.DestinationPath)));
    }

    [Fact]
    public async Task No_room_enters_by_itself_when_free_space_grows_without_any_notice()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        // Entra A (100); B (500) y C (200) se quedan en «No caben».
        var show = MakeShow(src, 100_000, 500_000, 200_000);
        var driver = new SpaceDriver(dst.Path, 450_000);
        await using var engine = CopyEngine.Create();
        engine.Timings.FreeSpaceInterval = TimeSpan.FromMilliseconds(50);
        var target = engine.AddTarget(driver);
        Assert.Equal(new JobResult(1, 0, 0, 0, NoRoom: 2), await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct));

        // Sitio nuevo sin aviso: borrado desde fuera sin que el explorador lo vea, o un disco que
        // suelta tarde lo borrado. El libre que se mide de fondo lo nota y lo de «No caben» entra solo.
        driver.Capacity = 2_000_000;
        await WaitUntilAsync(() => target.GetNoRoom().Count == 0
            && File.Exists(Path.Combine(dst.Path, Rel(1))) && File.Exists(Path.Combine(dst.Path, Rel(2))), "«No caben» entra solo");
        await WaitUntilAsync(() => target.GetWork().All(w => w.State == WorkState.Done), "copiados");
        Assertions.NoPartials(dst.Path);
    }

    [Fact]
    public async Task What_does_not_fit_goes_to_no_room_cutting_in_order_and_is_no_failure()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        // 450 KB libres: entra A (100); B (500) no cabe, y C (200) cabría pero va detrás de B.
        var show = MakeShow(src, 100_000, 500_000, 200_000);
        var driver = new SpaceDriver(dst.Path, 450_000);
        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(driver);

        var result = await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(new JobResult(1, 0, 0, 0, NoRoom: 2), result);
        Assert.True(File.Exists(Path.Combine(dst.Path, Rel(0))));
        Assert.False(File.Exists(Path.Combine(dst.Path, Rel(2))));
        Assert.Empty(log.Of<FileFailed>());
        Assert.Equal([Rel(1), Rel(2)], target.GetNoRoom().Select(n => n.Path));
        Assert.Equal([Path.Combine(show, Name(1)), Path.Combine(show, Name(2))], target.GetNoRoom().Select(n => n.Source));

        var summary = Assert.Single(log.Of<FilesNoRoom>());
        Assert.Equal((target.Id, 2, 700_000L), (summary.TargetId, summary.Files, summary.Bytes));

        // Los contadores dicen lo que hay en el dispositivo: solo A. «No caben» va aparte.
        var snap = engine.GetSnapshot().Targets.Single();
        Assert.Equal((1, 1, 100_000L, 0), (snap.FilesDone, snap.FilesTotal, snap.BytesTotal, snap.FilesFailed));
        Assert.Equal((2, 700_000L), (snap.FilesNoRoom, snap.BytesNoRoom));
        Assert.Equal(2, target.GetWork().Count(w => w.State == WorkState.NoRoom));
        Assert.Equal(3, target.WorkCount);

        // Terminar no la re-encola sola: el primero sigue sin caber.
        await Task.Delay(300, Ct);
        Assert.Empty(log.Of<NoRoomRequeued>());
        Assert.Equal(2, target.GetNoRoom().Count);
    }

    [Fact]
    public async Task What_is_already_queued_counts_against_the_free_space()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("One/a.bin", 300_000, seed: 1);
        src.File("Two/b.bin", 200_000, seed: 2);
        var driver = new SpaceDriver(dst.Path, 450_000);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(driver);
        target.Pause();

        var first = engine.Copy([Path.Combine(src.Path, "One")], [target]);
        await WaitUntilAsync(() => target.WorkCount == 1, "la primera tirada se encola");
        var second = engine.Copy([Path.Combine(src.Path, "Two")], [target]);
        await WaitUntilAsync(() => target.GetNoRoom().Count == 1, "la segunda no cabe: la primera ya ocupa su sitio");

        target.Resume();
        await Task.WhenAll(first.Completion, second.Completion).WaitAsync(Timeout, Ct);
        Assert.Equal(Path.Combine("Two", "b.bin"), Assert.Single(target.GetNoRoom()).Path);
    }

    [Fact]
    public async Task Requeue_by_hand_copies_what_now_fits()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = MakeShow(src, 100_000, 500_000, 200_000);
        var driver = new SpaceDriver(dst.Path, 450_000);
        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(driver, new TargetConfig { AutoRequeueNoRoom = false });
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(2, target.GetNoRoom().Count);

        // Sitio para B, no para C: entra B y C vuelve a la lista.
        driver.Capacity = 700_000;
        var job = target.RequeueNoRoom();
        Assert.NotNull(job);
        var result = await job.Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(new JobResult(1, 0, 0, 0, NoRoom: 1), result);
        Assert.Equal(Rel(2), Assert.Single(target.GetNoRoom()).Path);
        var requeued = Assert.Single(log.Of<NoRoomRequeued>());
        Assert.Equal((2, 700_000L, false), (requeued.Files, requeued.Bytes, requeued.Auto));

        driver.Capacity = 10_000_000;
        await target.RequeueNoRoom()!.Completion.WaitAsync(Timeout, Ct);
        Assert.Empty(target.GetNoRoom());
        Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));
        Assertions.NoPartials(dst.Path);
        Assert.Null(target.RequeueNoRoom());   // nada más que re-encolar
        Assert.Equal(3, engine.GetSnapshot().Targets.Single().FilesDone);
    }

    [Fact]
    public async Task Deleting_on_the_target_requeues_by_itself_what_now_fits()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        // Entran A y B (400 de 450); C (200) no.
        var show = MakeShow(src, 100_000, 300_000, 200_000);
        var driver = new SpaceDriver(dst.Path, 450_000);
        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(driver);
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(Rel(2), Assert.Single(target.GetNoRoom()).Path);

        target.Delete([Rel(1)]);   // libera 300: C ya cabe

        await log.WaitForAsync(e => e is NoRoomRequeued { Auto: true }, Timeout);
        await WaitUntilAsync(() => File.Exists(Path.Combine(dst.Path, Rel(2))), "C se copia solo");
        Assert.Empty(target.GetNoRoom());
        Assert.Equal(File.ReadAllBytes(Path.Combine(show, Name(2))), File.ReadAllBytes(Path.Combine(dst.Path, Rel(2))));
    }

    [Fact]
    public async Task Deleting_from_outside_requeues_by_itself_once_the_engine_sees_it()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = MakeShow(src, 100_000, 300_000, 200_000);
        var driver = new SpaceDriver(dst.Path, 450_000);
        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(driver);
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        Assert.Single(target.GetNoRoom());

        target.Browse("Show");   // el explorador conoce la carpeta
        File.Delete(Path.Combine(dst.Path, Rel(1)));
        // Al volver a mirarla ve que falta: se borró desde fuera.
        await WaitUntilAsync(() => target.Browse("Show").Entries.All(e => e.Name != Name(1)), "el explorador ve el borrado");

        await log.WaitForAsync(e => e is NoRoomRequeued { Auto: true }, Timeout);
        await WaitUntilAsync(() => File.Exists(Path.Combine(dst.Path, Rel(2))), "C se copia solo");
        Assert.Empty(target.GetNoRoom());
    }

    [Fact]
    public async Task With_auto_requeue_off_nothing_moves_by_itself()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = MakeShow(src, 100_000, 300_000, 200_000);
        var driver = new SpaceDriver(dst.Path, 450_000);
        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(driver, new TargetConfig { AutoRequeueNoRoom = false });
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);

        target.Delete([Rel(1)]);
        await Task.Delay(500, Ct);

        Assert.Empty(log.Of<NoRoomRequeued>());
        Assert.Single(target.GetNoRoom());
        Assert.False(File.Exists(Path.Combine(dst.Path, Rel(2))));
    }

    [Fact]
    public async Task The_list_can_be_trimmed_and_emptied_and_a_path_is_listed_once()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = MakeShow(src, 100_000, 500_000, 200_000, 50_000);
        var driver = new SpaceDriver(dst.Path, 450_000);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(driver, new TargetConfig { AutoRequeueNoRoom = false });
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        Assert.Equal([Rel(1), Rel(2), Rel(3)], target.GetNoRoom().Select(n => n.Path));

        // Tirar otra vez lo mismo no la duplica: manda la última tirada.
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        Assert.Equal([Rel(1), Rel(2), Rel(3)], target.GetNoRoom().Select(n => n.Path));

        var c = target.GetNoRoom().Single(n => n.Path == Rel(2));
        Assert.Equal(1, target.RemoveFromWork([c.Id]));
        Assert.Equal([Rel(1), Rel(3)], target.GetNoRoom().Select(n => n.Path));
        Assert.Equal(2, target.ClearNoRoom());
        Assert.Empty(target.GetNoRoom());
        Assert.Equal(0, target.ClearNoRoom());
        Assert.Equal((0, 0L), (engine.GetSnapshot().Targets.Single().FilesNoRoom, engine.GetSnapshot().Targets.Single().BytesNoRoom));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_known_free_space_everything_is_queued(bool throws)
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = MakeShow(src, 100_000, 500_000, 200_000);
        var driver = new SpaceDriver(dst.Path, 1) { Unknown = !throws, Throws = throws };
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(driver);

        var result = await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(new JobResult(3, 0, 0, 0), result);
        Assert.Empty(target.GetNoRoom());
        Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));
    }

    [Fact]
    public async Task Moving_keeps_the_source_that_did_not_fit()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = MakeShow(src, 100_000, 500_000);
        var driver = new SpaceDriver(dst.Path, 450_000);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(driver, new TargetConfig { AutoRequeueNoRoom = false });

        var result = await engine.Copy([show], [target], new CopyOptions { Move = new MoveOptions() }).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal((1, 1, 1, 1), (result.Completed, result.NoRoom, result.SourcesRemoved, result.SourcesKept));
        Assert.False(File.Exists(Path.Combine(show, Name(0))));
        Assert.True(File.Exists(Path.Combine(show, Name(1))));
    }

    [Fact]
    public async Task The_snapshot_says_the_free_space_left_when_the_work_ends()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = MakeShow(src, 100_000, 300_000, 200_000);
        var driver = new SpaceDriver(dst.Path, 2_000_000);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(driver);
        target.Pause();

        var job = engine.Copy([show], [target]);
        await WaitUntilAsync(() => target.WorkCount == 3, "se encola todo");
        var waiting = engine.GetSnapshot().Targets.Single();
        // Mientras espera: falta todo, y al terminar quedará el libre de ahora menos eso.
        Assert.Equal(600_000, waiting.BytesRemaining);
        Assert.NotNull(waiting.FreeBytes);
        Assert.Equal(waiting.FreeBytes - 600_000, waiting.FreeAfter);

        target.Resume();
        await job.Completion.WaitAsync(Timeout, Ct);
        var done = engine.GetSnapshot().Targets.Single();
        // Al terminar es el libre real (lo escrito ya salió de él): los dos cuadran con lo que hay en el disco.
        Assert.Equal(0, done.BytesRemaining);
        Assert.Equal(done.FreeBytes, done.FreeAfter);
        Assert.InRange(done.FreeAfter!.Value, driver.FreeSpace()!.Value - 4_096, driver.FreeSpace()!.Value + 4_096);
        Assert.InRange(done.FreeAfter.Value, waiting.FreeAfter!.Value - 4_096, waiting.FreeAfter.Value + 4_096);
    }

    [Fact]
    public async Task Without_known_free_space_there_is_no_free_after()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = MakeShow(src, 100_000);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(new SpaceDriver(dst.Path, 1) { Unknown = true });
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);

        var snap = engine.GetSnapshot().Targets.Single();
        Assert.Null(snap.FreeBytes);
        Assert.Null(snap.FreeAfter);
    }

    [Fact]
    public async Task The_list_survives_the_journal()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = MakeShow(src, 100_000, 500_000, 200_000);
        JournalSession saved;
        await using (var engine = CopyEngine.Create())
        {
            var target = engine.AddTarget(new SpaceDriver(dst.Path, 450_000), new TargetConfig { AutoRequeueNoRoom = false });
            await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
            saved = engine.GetJournal()!;
        }
        Assert.NotNull(saved);
        Assert.Equal(2, saved.Files);
        Assert.False(saved.Targets.Single().Config.AutoRequeueNoRoom);

        await using var again = CopyEngine.Create();
        again.Restore(saved);
        var restored = again.Targets.Single();
        Assert.Equal([Rel(1), Rel(2)], restored.GetNoRoom().Select(n => n.Path));
        Assert.False(restored.Config.AutoRequeueNoRoom);
    }
}
