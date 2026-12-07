namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Mover a varios destinos: el origen se quita solo cuando todos lo tienen completo y nadie más lo va
/// a leer. Los destinos se comparan con una copia de referencia del origen (el origen desaparece).
/// </summary>
public sealed class MoveTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly CopyOptions Move = new() { Move = new MoveOptions() };

    /// <summary>Una carpeta «Show» en el origen y la misma en <paramref name="reference"/>, para comparar al final.</summary>
    private static string MakeShow(TempDir src, TempDir reference, int files = 6, int size = 300_000)
    {
        for (var i = 0; i < files; i++)
        {
            var folder = i % 2 == 0 ? "Show/T1" : "Show/T2";
            src.File($"{folder}/e{i}.bin", size, seed: i);
            reference.File($"{folder}/e{i}.bin", size, seed: i);
        }
        var show = Path.Combine(src.Path, "Show");
        // Misma fecha en la referencia: así se compara también lo que el engine pone en el destino.
        foreach (var f in Directory.EnumerateFiles(show, "*", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(Path.Combine(reference.Path, Path.GetRelativePath(src.Path, f)), File.GetLastWriteTimeUtc(f));
        return show;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var limit = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException($"No se cumplió: {what}");
            await Task.Delay(20, Ct);
        }
    }

    [Fact]
    public async Task Moving_to_one_target_removes_the_source_and_its_empty_folders()
    {
        using var src = new TempDir("src");
        using var reference = new TempDir("ref");
        using var a = new TempDir("a");
        var show = MakeShow(src, reference);

        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var result = await engine.Copy(show, to: [a.Path], Move).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(new JobResult(6, 0, 0, 0, SourcesRemoved: 6, SourcesKept: 0), result);
        Assertions.SameTree(Path.Combine(reference.Path, "Show"), Path.Combine(a.Path, "Show"));
        Assert.False(Directory.Exists(show));            // la carpeta tirada, vacía, también se va
        Assert.True(Directory.Exists(src.Path));          // nunca más arriba
        await log.WaitForAsync(e => log.Of<SourceRemoved>().Count() == 6);
    }

    [Fact]
    public async Task Moving_to_three_targets_with_an_isolated_one_waits_for_all()
    {
        using var src = new TempDir("src");
        using var reference = new TempDir("ref");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        using var iso = new TempDir("iso");
        var show = MakeShow(src, reference);

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(null, new EngineServices { Io = io });
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        var ti = engine.AddTarget(iso.Path, new TargetConfig { Read = Read.Isolated() });
        // El aislado es lento y va a su hora: el compartido ya leyó y cerró cada origen mucho antes.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        io.BeforeWrite = (t, _) => t == ti ? release.Task : Task.CompletedTask;

        var job = engine.Copy([show], [ta, tb, ti], Move);
        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Where(t => t.Id != ti.Id).All(t => t.FilesDone == 6), "los compartidos terminan");
        await Task.Delay(300, Ct);
        Assert.Equal(6, Directory.EnumerateFiles(show, "*", SearchOption.AllDirectories).Count());   // ninguno se quita aún

        release.SetResult();
        var result = await job.Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(6, result.SourcesRemoved);
        Assert.False(Directory.Exists(show));
        foreach (var root in new[] { a.Path, b.Path, iso.Path })
        {
            Assertions.SameTree(Path.Combine(reference.Path, "Show"), Path.Combine(root, "Show"));
            Assertions.NoPartials(root);
        }
    }

    [Fact]
    public async Task A_paused_target_keeps_the_source_until_it_finishes()
    {
        using var src = new TempDir("src");
        using var reference = new TempDir("ref");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var show = MakeShow(src, reference);

        await using var engine = CopyEngine.Create();
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        tb.Pause();
        var job = engine.Copy([show], [ta, tb], Move);
        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single(t => t.Id == ta.Id).FilesDone == 6, "A termina");
        await Task.Delay(300, Ct);
        Assert.Equal(6, Directory.EnumerateFiles(show, "*", SearchOption.AllDirectories).Count());

        tb.Resume();
        var result = await job.Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(6, result.SourcesRemoved);
        Assertions.SameTree(Path.Combine(reference.Path, "Show"), Path.Combine(b.Path, "Show"));
    }

    [Fact]
    public async Task An_unplugged_target_keeps_the_source_and_cancelling_that_target_releases_it()
    {
        using var src = new TempDir("src");
        using var reference = new TempDir("ref");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var show = MakeShow(src, reference, files: 4);

        var probe = new FakeDeviceProbe();
        await using var engine = CopyEngine.Create(null, new EngineServices { DeviceProbe = probe });
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        probe.Unplug(tb, () => true);
        await WaitUntilAsync(() => !tb.IsConnected, "B se da por desconectado");

        var job = engine.Copy([show], [ta, tb], Move);
        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single(t => t.Id == ta.Id).FilesDone == 4, "A termina");
        await Task.Delay(300, Ct);
        Assert.Equal(4, Directory.EnumerateFiles(show, "*", SearchOption.AllDirectories).Count());

        // Quitar B (cancelarlo entero): deja de contar, y A ya lo tiene todo.
        tb.Cancel();
        var result = await job.Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(4, result.SourcesRemoved);
        Assert.False(Directory.Exists(show));
        Assertions.SameTree(Path.Combine(reference.Path, "Show"), Path.Combine(a.Path, "Show"));
    }

    [Fact]
    public async Task An_unplugged_target_that_comes_back_completes_and_then_the_source_goes()
    {
        using var src = new TempDir("src");
        using var reference = new TempDir("ref");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var show = MakeShow(src, reference, files: 4);

        var probe = new FakeDeviceProbe();
        var away = 1;
        await using var engine = CopyEngine.Create(null, new EngineServices { DeviceProbe = probe });
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        probe.Unplug(tb, () => Volatile.Read(ref away) == 1);
        await WaitUntilAsync(() => !tb.IsConnected, "B se da por desconectado");

        var job = engine.Copy([show], [ta, tb], Move);
        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single(t => t.Id == ta.Id).FilesDone == 4, "A termina");
        Assert.Equal(4, Directory.EnumerateFiles(show, "*", SearchOption.AllDirectories).Count());

        Volatile.Write(ref away, 0);
        tb.Reconnect();   // el cliente lo vuelve a ver (como al registrarlo otra vez)
        var result = await job.Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(4, result.SourcesRemoved);
        Assertions.SameTree(Path.Combine(reference.Path, "Show"), Path.Combine(b.Path, "Show"));
    }

    [Fact]
    public async Task Cancelling_a_file_on_one_target_keeps_its_source()
    {
        using var src = new TempDir("src");
        using var reference = new TempDir("ref");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var show = MakeShow(src, reference, files: 3);

        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        tb.Pause();
        var job = engine.Copy([show], [ta, tb], Move);
        await job.WhenPlanned.WaitAsync(Timeout, Ct);
        var victim = job.GetTransfers().First(t => t.TargetId == tb.Id);
        job.CancelFile(victim.Id);
        tb.Resume();
        var result = await job.Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(2, result.SourcesRemoved);
        Assert.Equal(1, result.SourcesKept);
        Assert.True(File.Exists(victim.SourcePath));
        await log.WaitForAsync(e => e is SourceKept k && k.Code == ReasonCode.MoveCancelled && k.Path == victim.SourcePath);
    }

    [Fact]
    public async Task A_copy_of_the_same_file_still_running_holds_the_source()
    {
        using var src = new TempDir("src");
        using var reference = new TempDir("ref");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var show = MakeShow(src, reference, files: 3);

        await using var engine = CopyEngine.Create();
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        tb.Pause();
        var copy = engine.Copy([show], [tb]);                // otra tirada, solo copiar, a B (en pausa)
        await copy.WhenPlanned.WaitAsync(Timeout, Ct);
        var move = engine.Copy([show], [ta], Move);
        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single(t => t.Id == ta.Id).FilesDone == 3, "A termina");
        await Task.Delay(300, Ct);
        Assert.Equal(3, Directory.EnumerateFiles(show, "*", SearchOption.AllDirectories).Count());   // B aún lo va a leer

        tb.Resume();
        await copy.Completion.WaitAsync(Timeout, Ct);
        var result = await move.Completion.WaitAsync(Timeout, Ct);
        await WaitUntilAsync(() => !Directory.Exists(show), "el origen se quita al terminar B");

        Assertions.SameTree(Path.Combine(reference.Path, "Show"), Path.Combine(b.Path, "Show"));
        Assert.True(result.SourcesRemoved + result.SourcesKept == 3);
    }

    [Fact]
    public async Task A_source_changed_after_being_read_stays()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var file = src.File("uno.bin", 200_000, seed: 1);

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(null, new EngineServices { Io = io });
        await using var log = await EventLog.StartAsync(engine);
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        tb.Pause();
        var job = engine.Copy([file], [ta, tb], Move);
        await WaitUntilAsync(() => File.Exists(Path.Combine(a.Path, "uno.bin")), "A lo tiene");
        File.AppendAllText(file, "cambio");   // cambia antes de que B lo lea
        tb.Resume();
        var result = await job.Completion.WaitAsync(Timeout, Ct);

        Assert.True(File.Exists(file));
        Assert.Equal(1, result.SourcesKept);
        // El registro lee los eventos aparte: puede ir un poco por detrás de Completion.
        await WaitUntilAsync(() => log.Of<SourceKept>().Any(), "el aviso de que se queda");
        Assert.Contains(log.Of<SourceKept>(), k => k.Code is ReasonCode.SourceChangedBeforeRemoval or ReasonCode.MoveIncomplete);
    }

    [Fact]
    public async Task A_file_already_identical_on_the_target_counts_as_delivered()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        var file = src.File("uno.bin", 100_000, seed: 1);
        File.Copy(file, Path.Combine(a.Path, "uno.bin"));
        File.SetLastWriteTimeUtc(Path.Combine(a.Path, "uno.bin"), File.GetLastWriteTimeUtc(file));

        await using var engine = CopyEngine.Create();
        var result = await engine.Copy(file, to: [a.Path], Move).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(1, result.Skipped);
        Assert.Equal(1, result.SourcesRemoved);
        Assert.False(File.Exists(file));
        Assert.True(Directory.Exists(src.Path));   // se tiró un fichero suelto: su carpeta no se toca
    }

    [Fact]
    public async Task A_power_loss_never_removes_the_source_early_and_restoring_finishes_the_move()
    {
        using var src = new TempDir("src");
        using var reference = new TempDir("ref");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        using var data = new TempDir("data");
        var show = MakeShow(src, reference, files: 4);
        var journal = Path.Combine(data.Path, "session.json");

        JournalSession? saved = null;
        {
            await using var engine = CopyEngine.Create(new EngineOptions { JournalPath = journal });
            engine.Timings.JournalDelay = TimeSpan.Zero;
            var ta = engine.AddTarget(a.Path);
            var tb = engine.AddTarget(b.Path);
            tb.Pause();   // B no llega a copiar nada antes del «apagón»
            engine.Copy([show], [ta, tb], Move);
            await WaitUntilAsync(() => (saved = JournalSession.Read(journal)) is { Moves: { Count: 4 } m }
                && m.All(x => x.Legs.Count(l => l.Done) == 1), "el diario recoge lo movido a medias");
        }
        Assert.Equal(4, Directory.EnumerateFiles(show, "*", SearchOption.AllDirectories).Count());

        await using var again = CopyEngine.Create();
        var job = again.Restore(saved!)!;
        // B no llegó a escribir nada (ni su marca): el operador lo reengancha a mano.
        foreach (var t in again.Targets.Where(t => !t.IsConnected)) t.Reconnect();
        var result = await job.Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(4, result.SourcesRemoved);
        Assert.False(Directory.Exists(show));
        Assertions.SameTree(Path.Combine(reference.Path, "Show"), Path.Combine(b.Path, "Show"));
    }

    [Fact]
    public async Task Cloning_what_was_moved_fails_as_moved()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var file = src.File("uno.bin", 50_000, seed: 1);

        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var ta = engine.AddTarget(a.Path);
        await engine.Copy([file], [ta], Move).Completion.WaitAsync(Timeout, Ct);

        var clone = engine.Clone(ta, [engine.AddTarget(b.Path)]);
        var result = await clone.Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(1, result.Failed);
        await log.WaitForAsync(e => e is ItemFailed f && f.Code == ReasonCode.SourceMoved);
        Assert.Throws<ArgumentException>(() => engine.Clone(ta, [engine.AddTarget(b.Path)], Move));
    }

    [Fact]
    public async Task Moving_is_validated_when_calling_copy()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        await using var engine = CopyEngine.Create();
        var ta = engine.AddTarget(a.Path);

        Assert.Throws<ArgumentException>(() => engine.Copy([src.Path], [ta], new CopyOptions { Mode = CopyMode.Mirror, Move = new MoveOptions() }));
        Assert.Throws<ArgumentException>(() => engine.Copy([src.Path], [ta], new CopyOptions { Move = new MoveOptions { Removal = SourceRemoval.Recycle } }));
    }

    [Fact]
    public async Task Recycling_sends_the_source_to_the_recycle_bin()
    {
        using var src = new TempDir("src");
        using var reference = new TempDir("ref");
        using var a = new TempDir("a");
        var show = MakeShow(src, reference, files: 2);
        var bin = new FakeRecycleBin();

        await using var engine = CopyEngine.Create(null, new EngineServices { RecycleBin = bin });
        var options = new CopyOptions { Move = new MoveOptions { Removal = SourceRemoval.Recycle } };
        var result = await engine.Copy(show, to: [a.Path], options).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(2, result.SourcesRemoved);
        Assert.Equal(2, bin.Recycled.Count(p => p.EndsWith(".bin", StringComparison.Ordinal)));
        Assert.Contains(bin.Recycled, p => Path.GetFileName(p) == "Show");   // y las carpetas que quedaron vacías
        Assert.False(Directory.Exists(show));
    }

    [Fact]
    public async Task A_recycle_bin_that_fails_keeps_the_source()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        var file = src.File("uno.bin", 50_000, seed: 1);

        await using var engine = CopyEngine.Create(null, new EngineServices { RecycleBin = new FakeRecycleBin { Fail = true } });
        await using var log = await EventLog.StartAsync(engine);
        var options = new CopyOptions { Move = new MoveOptions { Removal = SourceRemoval.Recycle } };
        var result = await engine.Copy(file, to: [a.Path], options).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(1, result.SourcesKept);
        Assert.True(File.Exists(file));
        await log.WaitForAsync(e => e is SourceKept { Code: ReasonCode.RemoveFailed });
    }

    /// <summary>Papelera de mentira: borra de verdad (o falla) y apunta lo que recibió.</summary>
    private sealed class FakeRecycleBin : IRecycleBin
    {
        private readonly List<string> _recycled = [];
        public bool Fail { get; init; }

        public IReadOnlyList<string> Recycled
        {
            get { lock (_recycled) return [.. _recycled]; }
        }

        public void Recycle(string path)
        {
            if (Fail) throw new InvalidOperationException("papelera rota");
            if (Directory.Exists(path)) Directory.Delete(path); else File.Delete(path);
            lock (_recycled) _recycled.Add(path);
        }
    }
}
