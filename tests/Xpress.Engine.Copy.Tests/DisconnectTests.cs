using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Desconectar un dispositivo a mitad de copia es una pausa forzada: su sesión sigue viva, no gasta
/// reintentos y continúa al volver, solo si es seguro que es el mismo dispositivo.
/// Se simula con un gancho que hace que la raíz «no esté» y, ya desconectado (sin ficheros abiertos,
/// porque Windows no deja moverla con uno abierto), moviendo la carpeta; después se devuelve.
/// </summary>
public sealed class DisconnectTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var limit = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!condition())
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException($"No se cumplió: {what}");
            await Task.Delay(20, Ct);
        }
    }

    private static string MakeShow(TempDir src, int files = 6)
    {
        for (var i = 0; i < files; i++) src.File($"Show/e{i}.bin", 300_000, seed: i);
        return Path.Combine(src.Path, "Show");
    }

    /// <summary>
    /// Desconecta el destino cuando empieza su fichero número <paramref name="nth"/> (1, 2, ...): desde
    /// ahí la raíz «no está»; cuando el engine lo da por desconectado, la carpeta se mueve de verdad a
    /// <paramref name="movedTo"/>.
    /// </summary>
    private static void UnplugOnNthFile(FakeEngineIo io, FakeDeviceProbe probe, Target target, int nth, string movedTo)
    {
        var started = 0;
        var unplugged = new bool[1];
        probe.Unplug(target, () => Volatile.Read(ref unplugged[0]));
        io.OnStarted = info =>
        {
            if (info.TargetId != target.Id || Interlocked.Increment(ref started) != nth) return;
            Volatile.Write(ref unplugged[0], true);
            _ = Task.Run(async () =>
            {
                while (target.IsConnected) await Task.Delay(10);
                for (var attempt = 0; ; attempt++)
                {
                    try { Directory.Move(target.Root, movedTo); break; }
                    catch (IOException) when (attempt < 200) { await Task.Delay(25); }   // un fichero aún cerrándose
                }
                Volatile.Write(ref unplugged[0], false);
            });
        };
    }

    [Fact]
    public async Task An_idle_target_that_disappears_is_marked_disconnected_and_registering_it_again_reattaches()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = MakeShow(src, files: 2);
        var probe = new FakeDeviceProbe();
        await using var engine = CopyEngine.Create(null, new EngineServices { DeviceProbe = probe });
        var identity = DeviceIdentity.Of(("SerialNumber", "IDLE"), ("VolumeSerial", "1234"));
        var target = engine.AddTarget(dst.Path, null, identity);
        Assert.Equal(new JobResult(2, 0, 0, 0), await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct));

        // Sin trabajo, la raíz deja de estar: el engine lo nota solo.
        var unplugged = true;
        probe.Unplug(target, () => Volatile.Read(ref unplugged));
        await WaitUntilAsync(() => !target.IsConnected, "desconectado sin trabajo");
        Assert.Equal(2, target.GetDelivered().Count);   // su sesión sigue

        // Vuelve: sin trabajo ya no tenía marca, así que lo reengancha el cliente al registrarlo otra vez
        // (identidad igual y sus ficheros presentes). Es el mismo destino, con sus contadores.
        Volatile.Write(ref unplugged, false);
        var again = engine.AddTarget(dst.Path, null, identity);
        Assert.Same(target, again);
        Assert.True(target.IsConnected);
        Assert.Equal(2, target.GetDelivered().Count);
    }

    [Fact]
    public async Task Unplugged_target_waits_without_spending_retries_and_resumes_when_it_comes_back()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var show = MakeShow(src);
        var away = b.Path + ".fuera";

        var probe = new FakeDeviceProbe();
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { DeviceProbe = probe, Io = io });
        await using var log = await EventLog.StartAsync(engine);
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        UnplugOnNthFile(io, probe, tb, 3, away);

        var job = engine.Copy([show], [ta, tb]);

        await WaitUntilAsync(() => !tb.IsConnected && !Directory.Exists(tb.Root), "b queda desconectado");
        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single(t => t.Id == ta.Id).FilesDone == 6,
            "a termina sin esperar a b");
        Assert.False(job.Completion.IsCompleted);
        Assert.Empty(log.Of<FileRetrying>());               // la desconexión no gasta reintentos
        Assert.Contains(log.Of<TargetDisconnected>(), d => d.TargetId == tb.Id);

        Directory.Move(away, b.Path);                       // vuelve en la misma ruta, con su marca

        Assert.Equal(new JobResult(12, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assert.Contains(log.Of<TargetReconnected>(), r => r.TargetId == tb.Id && r.How == "marca");
        Assertions.SameTree(show, Path.Combine(b.Path, "Show"));
        Assertions.NoPartials(b.Path);
        Assert.Empty(log.Of<FileRetrying>());
        Assert.False(File.Exists(SessionMarker.PathIn(b.Path)), "la marca se borra al terminar");
    }

    /// <summary>
    /// Como en Windows de verdad: la escritura falla ANTES de que la unidad desaparezca (y aún se ve
    /// un momento). No puede contar como un fallo del fichero: es una desconexión.
    /// </summary>
    [Fact]
    public async Task A_write_error_that_comes_before_the_device_vanishes_is_a_disconnection()
    {
        using var src = new TempDir("src");
        using var b = new TempDir("b");
        var show = MakeShow(src);

        var probe = new FakeDeviceProbe();
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { DeviceProbe = probe, Io = io });
        await using var log = await EventLog.StartAsync(engine);
        var tb = engine.AddTarget(b.Path);
        var unplugged = new bool[1];
        var failed = 0;
        probe.Unplug(tb, () => Volatile.Read(ref unplugged[0]));
        io.BeforeWrite = (target, size) =>
        {
            if (target != tb || Volatile.Read(ref unplugged[0]) || Interlocked.Increment(ref failed) != 6) return Task.CompletedTask;
            // El error llega ya; la unidad «desaparece» medio segundo después.
            _ = Task.Run(async () => { await Task.Delay(500); Volatile.Write(ref unplugged[0], true); });
            throw new IOException("El dispositivo no está listo.");
        };

        var job = engine.Copy([show], [tb]);
        await WaitUntilAsync(() => !tb.IsConnected, "b queda desconectado");
        Assert.Empty(log.Of<FileFailed>());
        Assert.Empty(log.Of<FileRetrying>());

        Volatile.Write(ref unplugged[0], false);            // vuelve, con su marca

        Assert.Equal(new JobResult(6, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assertions.SameTree(show, Path.Combine(b.Path, "Show"));
        Assertions.NoPartials(b.Path);
    }

    /// <summary>
    /// Red de seguridad: aunque un fichero llegue a fallar (el dispositivo seguía respondiendo), si
    /// después ese dispositivo se desconecta y vuelve, se copia otra vez. Nada se pierde.
    /// </summary>
    [Fact]
    public async Task A_file_that_failed_on_a_device_is_copied_again_when_the_device_comes_back()
    {
        using var src = new TempDir("src");
        using var b = new TempDir("b");
        var show = MakeShow(src, files: 3);

        var probe = new FakeDeviceProbe();
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { DeviceProbe = probe, Io = io });
        engine.Timings.DeviceProbeWindow = TimeSpan.FromMilliseconds(100);
        await using var log = await EventLog.StartAsync(engine);
        var tb = engine.AddTarget(b.Path);
        var unplugged = new bool[1];
        var failed = 0;
        probe.Unplug(tb, () => Volatile.Read(ref unplugged[0]));
        io.BeforeWrite = (target, _) =>
            target == tb && Interlocked.Increment(ref failed) == 2 ? throw new IOException("Error de E/S.") : Task.CompletedTask;

        var job = engine.Copy([show], [tb], new CopyOptions { Retries = 0 });
        Assert.Equal(new JobResult(2, 0, 1, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assert.Equal(1, engine.GetSnapshot().Targets.Single().FilesFailed);

        Volatile.Write(ref unplugged[0], true);              // se desconecta...
        await WaitUntilAsync(() => !tb.IsConnected, "b queda desconectado");
        Volatile.Write(ref unplugged[0], false);             // ...y vuelve

        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single() is { FilesDone: 3, FilesFailed: 0 }, "se copia lo que falló");
        Assertions.SameTree(show, Path.Combine(b.Path, "Show"));
        Assertions.NoPartials(b.Path);
        Assert.Contains(log.Of<FileRequeued>(), r => r.Reason.Contains("vuelve a copiar"));
    }

    /// <summary>
    /// Al sacar un dispositivo mientras se escribe, el .xpart puede quedar dañado («dañado o
    /// ilegible») y no se puede volver a abrir. La copia no puede depender de él: usa otro parcial.
    /// </summary>
    [Fact]
    public async Task A_damaged_partial_from_an_earlier_attempt_does_not_block_the_copy()
    {
        using var src = new TempDir("src");
        using var b = new TempDir("b");
        var show = MakeShow(src, files: 3);
        // Un «parcial» que no se puede abrir para escribir (aquí, un directorio con su nombre).
        b.Sub("Show/e1.bin.xpart");

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        await using var log = await EventLog.StartAsync(engine);
        var tb = engine.AddTarget(b.Path);

        Assert.Equal(new JobResult(3, 0, 0, 0), await engine.Copy([show], [tb]).Completion.WaitAsync(Timeout, Ct));
        Assertions.SameFile(Path.Combine(show, "e1.bin"), Path.Combine(b.Path, "Show", "e1.bin"));
        Assertions.NoPartials(b.Path);
        Assert.Empty(log.Of<FileRetrying>());
    }

    /// <summary>«Copiar ficheros con errores», como el Copier: lo fallido vuelve a la cola a mano.</summary>
    [Fact]
    public async Task Failed_files_can_be_copied_again_by_hand()
    {
        using var src = new TempDir("src");
        using var b = new TempDir("b");
        var show = MakeShow(src, files: 3);
        b.Sub("Show/e1.bin");                                // un directorio con su nombre final: no se puede terminar

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        engine.Timings.DeviceProbeWindow = TimeSpan.FromMilliseconds(50);
        var tb = engine.AddTarget(b.Path);
        Assert.Equal(new JobResult(2, 0, 1, 0), await engine.Copy([show], [tb], new CopyOptions { Retries = 0 }).Completion.WaitAsync(Timeout, Ct));
        Assert.Equal(1, engine.GetSnapshot().Targets.Single().FilesFailed);

        Directory.Delete(Path.Combine(b.Path, "Show", "e1.bin"));   // se arregla
        tb.RetryFailed();

        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single() is { FilesDone: 3, FilesFailed: 0 }, "se copia lo que falló");
        Assertions.SameTree(show, Path.Combine(b.Path, "Show"));
    }

    [Fact]
    public async Task A_definitive_error_is_not_retried_when_the_device_comes_back()
    {
        using var src = new TempDir("src");
        using var b = new TempDir("b");
        var show = MakeShow(src, files: 2);

        var probe = new FakeDeviceProbe();
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { DeviceProbe = probe, Io = io });
        var tb = engine.AddTarget(b.Path);
        var unplugged = new bool[1];
        var failed = 0;
        probe.Unplug(tb, () => Volatile.Read(ref unplugged[0]));
        var diskFull = OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28;
        io.BeforeWrite = (target, _) =>
            target == tb && Interlocked.Increment(ref failed) == 1 ? throw new IOException("Disco lleno.", diskFull) : Task.CompletedTask;

        var job = engine.Copy([show], [tb]);
        Assert.Equal(new JobResult(1, 0, 1, 0), await job.Completion.WaitAsync(Timeout, Ct));

        Volatile.Write(ref unplugged[0], true);
        await Task.Delay(1500, Ct);
        Volatile.Write(ref unplugged[0], false);
        await Task.Delay(1500, Ct);
        Assert.Equal(1, engine.GetSnapshot().Targets.Single().FilesFailed);
    }

    [Fact]
    public async Task Same_device_coming_back_with_another_path_is_recognised_by_its_marker()
    {
        using var src = new TempDir("src");
        using var b = new TempDir("b");
        using var other = new TempDir("mnt");
        var show = MakeShow(src);
        var newRoot = Path.Combine(other.Path, "H");        // otra letra / otro punto de montaje

        var probe = new FakeDeviceProbe();
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { DeviceProbe = probe, Io = io });
        await using var log = await EventLog.StartAsync(engine);
        var tb = engine.AddTarget(b.Path);
        UnplugOnNthFile(io, probe, tb, 2, newRoot);

        var job = engine.Copy([show], [tb]);
        await WaitUntilAsync(() => !tb.IsConnected && !Directory.Exists(tb.Root), "b queda desconectado");

        // El cliente detecta un dispositivo y lo registra, como haría con cualquiera.
        var again = engine.AddTarget(newRoot);

        Assert.Same(tb, again);                              // misma sesión, no un destino nuevo
        Assert.Equal(Path.GetFullPath(newRoot), tb.Root);
        Assert.Equal(new JobResult(6, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assertions.SameTree(show, Path.Combine(newRoot, "Show"));
        Assertions.NoPartials(newRoot);
        Assert.Contains(log.Of<TargetReconnected>(), r => r.How == "marca");
    }

    [Fact]
    public async Task Another_device_taking_the_same_path_is_never_used_for_the_old_session()
    {
        using var src = new TempDir("src");
        using var b = new TempDir("b");
        var show = MakeShow(src);
        var away = b.Path + ".fuera";

        var probe = new FakeDeviceProbe();
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { DeviceProbe = probe, Io = io });
        var tb = engine.AddTarget(b.Path);
        UnplugOnNthFile(io, probe, tb, 2, away);

        var job = engine.Copy([show], [tb]);
        await WaitUntilAsync(() => !tb.IsConnected && !Directory.Exists(tb.Root), "b queda desconectado");

        Directory.CreateDirectory(b.Path);                   // otra memoria coge la misma ruta (sin marca)
        await Task.Delay(2500, Ct);                          // la vigilancia mira cada segundo
        Assert.False(tb.IsConnected);
        Assert.False(Directory.Exists(Path.Combine(b.Path, "Show")), "no se escribe lo de otro en esta memoria");

        var newcomer = engine.AddTarget(b.Path);
        Assert.NotSame(tb, newcomer);

        tb.Cancel();                                         // la sesión vieja se cancela a mano
        var result = await job.Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(0, result.Failed);
        Assert.True(result.Cancelled > 0);
        Assert.Equal(6, result.Completed + result.Cancelled);
        Directory.Delete(away, recursive: true);
    }

    [Fact]
    public async Task Without_marker_identity_needs_every_common_key_and_files_already_there()
    {
        using var src = new TempDir("src");
        using var b = new TempDir("b");
        using var other = new TempDir("mnt");
        var show = MakeShow(src);
        var newRoot = Path.Combine(other.Path, "H");
        var noMarker = new TargetConfig { SessionMarker = false };
        var identity = DeviceIdentity.Of(("SerialNumber", "AAA"), ("VolumeSerial", "1111"));

        var probe = new FakeDeviceProbe();
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { DeviceProbe = probe, Io = io });
        await using var log = await EventLog.StartAsync(engine);
        var tb = engine.AddTarget(b.Path, noMarker, identity);
        UnplugOnNthFile(io, probe, tb, 3, newRoot);              // ya hay 2 completados: sirven de prueba

        var job = engine.Copy([show], [tb]);
        await WaitUntilAsync(() => !tb.IsConnected && !Directory.Exists(tb.Root), "b queda desconectado");
        Assert.False(File.Exists(SessionMarker.PathIn(newRoot)));

        // Mismo número de serie pero distinto VolumeSerial: otra memoria. No se reengancha.
        var lookalike = engine.AddTarget(newRoot, noMarker, DeviceIdentity.Of(("SerialNumber", "AAA"), ("VolumeSerial", "2222")));
        Assert.NotSame(tb, lookalike);
        Assert.False(tb.IsConnected);

        // Se reengancha a mano: el destino nuevo (vacío) sobra y se retira.
        tb.Reconnect(newRoot);
        Assert.True(tb.IsConnected);
        Assert.Equal(new JobResult(6, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assertions.SameTree(show, Path.Combine(newRoot, "Show"));
        Assert.DoesNotContain(engine.Targets, t => t == lookalike);
        Assert.Contains(log.Of<TargetReconnected>(), r => r.How == "manual");
    }

    [Fact]
    public async Task Without_marker_matching_identity_and_evidence_reattaches_automatically()
    {
        using var src = new TempDir("src");
        using var b = new TempDir("b");
        using var other = new TempDir("mnt");
        var show = MakeShow(src);
        var newRoot = Path.Combine(other.Path, "H");
        var noMarker = new TargetConfig { SessionMarker = false };

        var probe = new FakeDeviceProbe();
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { DeviceProbe = probe, Io = io });
        await using var log = await EventLog.StartAsync(engine);
        var tb = engine.AddTarget(b.Path, noMarker, DeviceIdentity.Of(("DeviceId", "usb3-id"), ("VolumeSerial", "1111")));
        UnplugOnNthFile(io, probe, tb, 3, newRoot);

        var job = engine.Copy([show], [tb]);
        await WaitUntilAsync(() => !tb.IsConnected && !Directory.Exists(tb.Root), "b queda desconectado");

        // Vuelve por un puerto USB 2: otro DeviceId, mismo VolumeSerial. Solo comparten VolumeSerial y coincide.
        var again = engine.AddTarget(newRoot, noMarker, DeviceIdentity.Of(("VolumeSerial", "1111")));

        Assert.Same(tb, again);
        Assert.Equal(new JobResult(6, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assertions.SameTree(show, Path.Combine(newRoot, "Show"));
        Assert.Contains(log.Of<TargetReconnected>(), r => r.How == "identidad");
    }

    [Fact]
    public async Task A_device_that_could_belong_to_two_sessions_is_not_guessed()
    {
        using var src = new TempDir("src");
        using var b1 = new TempDir("b1");
        using var b2 = new TempDir("b2");
        using var other = new TempDir("mnt");
        var x = src.File("x.bin", 200_000, seed: 1);
        var y = src.File("y.bin", 200_000, seed: 2);
        var noMarker = new TargetConfig { SessionMarker = false };
        var sameData = DeviceIdentity.Of(("SerialNumber", "CLON"));

        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var t1 = engine.AddTarget(b1.Path, noMarker, sameData);
        var t2 = engine.AddTarget(b2.Path, noMarker, sameData);
        await log.WaitForAsync(e => e is DuplicateIdentity);   // dos conectados con los mismos datos: solo aviso

        await engine.Copy([x], [t1, t2]).Completion.WaitAsync(Timeout, Ct);

        // Se desconectan los dos con trabajo pendiente.
        t1.Pause(); t2.Pause();
        var job = engine.Copy([y], [t1, t2]);
        await job.WhenPlanned.WaitAsync(Timeout, Ct);
        Directory.Move(b1.Path, b1.Path + ".fuera");
        Directory.Move(b2.Path, b2.Path + ".fuera");
        t1.Resume(); t2.Resume();
        await WaitUntilAsync(() => !t1.IsConnected && !t2.IsConnected, "los dos desconectados");

        // Llega una memoria que podría ser cualquiera de los dos: mismos datos y mismo fichero.
        var newRoot = Path.Combine(other.Path, "H");
        Directory.CreateDirectory(newRoot);
        File.Copy(x, Path.Combine(newRoot, "x.bin"));
        var newcomer = engine.AddTarget(newRoot, noMarker, sameData);

        Assert.NotSame(t1, newcomer);
        Assert.NotSame(t2, newcomer);
        await log.WaitForAsync(e => e is ReconnectAmbiguous r && r.NewTargetId == newcomer.Id
            && r.CandidateTargetIds.Order().SequenceEqual(new[] { t1.Id, t2.Id }.Order()));
        Assert.False(t1.IsConnected);
        Assert.False(t2.IsConnected);

        t1.Cancel(); t2.Cancel();
        Assert.Equal(new JobResult(0, 0, 0, 2), await job.Completion.WaitAsync(Timeout, Ct));
        Directory.Delete(b1.Path + ".fuera", recursive: true);
        Directory.Delete(b2.Path + ".fuera", recursive: true);
    }

    [Fact]
    public async Task The_marker_exists_only_while_there_is_work_and_can_be_turned_off()
    {
        using var src = new TempDir("src");
        using var withMarker = new TempDir("with");
        using var without = new TempDir("without");
        var show = MakeShow(src, files: 3);

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(null, new EngineServices { Io = io });
        var t1 = engine.AddTarget(withMarker.Path);
        var t2 = engine.AddTarget(without.Path, new TargetConfig { SessionMarker = false });

        var seenWhileCopying = new List<bool>();
        io.OnStarted = info =>
        {
            if (info.TargetId == t1.Id) lock (seenWhileCopying) seenWhileCopying.Add(File.Exists(SessionMarker.PathIn(t1.Root)));
        };

        await engine.Copy([show], [t1, t2]).Completion.WaitAsync(Timeout, Ct);

        lock (seenWhileCopying) Assert.All(seenWhileCopying, Assert.True);
        Assert.False(File.Exists(SessionMarker.PathIn(t1.Root)), "se borra al terminar");
        Assert.False(File.Exists(SessionMarker.PathIn(t2.Root)), "desactivada: nunca se escribe");
        Assert.Equal(t1.SessionId, t1.SessionId);
    }
}
