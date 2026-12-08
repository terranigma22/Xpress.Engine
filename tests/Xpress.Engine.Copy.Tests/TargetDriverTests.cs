using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Un destino con su propio driver (<see cref="ITargetDriver"/>): un teléfono por MTP de mentira
/// (<see cref="FakeMtpDriver"/>) que solo escribe en orden, con el tamaño declarado al abrir. Se copia
/// igual de seguro que a un disco: byte a byte, sin parciales al terminar, cancelación con
/// <c>Revert</c>, pausa, desconexión sin gastar reintentos y reenganche por su marca.
/// </summary>
public sealed class TargetDriverTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var limit = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException($"No se cumplió: {what}");
            await Task.Delay(20, Ct);
        }
    }

    private static string MakeShow(TempDir src, int files = 6, int size = 300_000)
    {
        for (var i = 0; i < files; i++) src.File($"Show/e{i}.bin", size, seed: i);
        return Path.Combine(src.Path, "Show");
    }

    /// <summary>Cada fichero del origen está en el teléfono, byte a byte, y no hay nada más (ni parciales).</summary>
    private static void SameTree(string sourceRoot, FakeMtpDriver phone, string under = "Show")
    {
        var expected = Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories)
            .Select(f => (Rel: under + "/" + Path.GetRelativePath(sourceRoot, f).Replace('\\', '/'), Full: f))
            .OrderBy(f => f.Rel, StringComparer.OrdinalIgnoreCase).ToList();
        var files = phone.Files;
        Assert.Equal(expected.Select(e => e.Rel), files.Keys.Order(StringComparer.OrdinalIgnoreCase));
        foreach (var (rel, full) in expected) Assert.Equal(File.ReadAllBytes(full), files[rel]);
        Assert.Empty(phone.Violations);
    }

    public static TheoryData<bool> Isolated => [false, true];

    private static TargetConfig Config(bool isolated) => new()
    {
        Read = isolated ? Read.Isolated(chunk: 64.KB(), maxRam: 256.KB()) : Read.Shared(),
    };

    [Theory]
    [MemberData(nameof(Isolated))]
    public async Task Copies_byte_by_byte_through_the_driver_and_leaves_no_partials(bool isolated)
    {
        using var src = new TempDir("src");
        using var disk = new TempDir("disk");
        var show = MakeShow(src);
        var phone = new FakeMtpDriver();

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(phone, Config(isolated));
        var other = engine.AddTarget(disk.Path);
        Assert.Same(phone, target.Driver);
        Assert.Equal(phone.Root, target.Root);

        var result = await engine.Copy([show], [target, other]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(new JobResult(12, 0, 0, 0), result);
        SameTree(show, phone);
        Assertions.SameTree(show, Path.Combine(disk.Path, "Show"));
        Assert.Equal(6, phone.IdChanges);            // cada renombrado cambió el id del objeto
        Assert.False(Directory.Exists(phone.Root));  // el engine nunca abrió su raíz como carpeta
        await WaitUntilAsync(() => !phone.HasMarker, "la marca se quita al terminar");
        Assert.Empty(log.Of<FileRetrying>());
        Assert.Equal(6, target.GetDelivered().Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Skip_identical_asks_the_driver_and_needs_a_phone_that_keeps_the_date(bool keepsDate)
    {
        using var src = new TempDir("src");
        var show = MakeShow(src, files: 3);
        foreach (var file in Directory.GetFiles(show)) File.SetLastWriteTimeUtc(file, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var phone = new FakeMtpDriver().With(c => c with { SetsDate = keepsDate });

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        var target = engine.AddTarget(phone);
        Assert.Equal(new JobResult(3, 0, 0, 0), await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct));

        // Sin la fecha del origen, por tamaño y fecha nunca son idénticos: se copia otra vez (como
        // recopia: lo entregado sigue ahí). Con ella, se omiten.
        var again = await engine.Copy([show], [target], new CopyOptions { SkipIdentical = true }).Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(keepsDate ? new JobResult(0, 3, 0, 0) : new JobResult(3, 0, 0, 0), again);
        SameTree(show, phone);
        Assert.Equal(3, target.GetDelivered().Count);
    }

    [Theory]
    [MemberData(nameof(Isolated))]
    public async Task Cancelling_reverts_the_upload_and_leaves_nothing_half_written(bool isolated)
    {
        using var src = new TempDir("src");
        var show = MakeShow(src, files: 4, size: 2_000_000);
        var phone = new FakeMtpDriver();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancelledNow = new ManualResetEventSlim();
        var cancelled = 0;

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        var target = engine.AddTarget(phone, Config(isolated));
        phone.BeforeWrite = (_, written) =>
        {
            // A mitad del segundo fichero se cancela el trabajo; esa escritura espera a que se haya pedido.
            if (written < 512.KB() || phone.Files.Count < 1 || Interlocked.Exchange(ref cancelled, 1) != 0) return;
            gate.TrySetResult();
            cancelledNow.Wait(Timeout);
        };
        var job = engine.Copy([show], [target]);
        await gate.Task.WaitAsync(Timeout, Ct);
        job.Cancel();
        cancelledNow.Set();

        var result = await job.Completion.WaitAsync(Timeout, Ct);
        Assert.True(result.Cancelled > 0);
        Assert.True(phone.Reverts > 0, $"cancelar hace Revert: {result} {string.Join(",", phone.Files.Keys)}");
        Assert.DoesNotContain(phone.Files.Keys, k => k.EndsWith(PartFiles.Extension, StringComparison.Ordinal));
        // Lo que tiene su nombre final está completo.
        foreach (var (rel, data) in phone.Files)
            Assert.Equal(File.ReadAllBytes(Path.Combine(src.Path, rel)), data);
        Assert.Empty(phone.Violations);
    }

    [Theory]
    [MemberData(nameof(Isolated))]
    public async Task Pausing_stops_the_phone_and_resuming_finishes_byte_by_byte(bool isolated)
    {
        using var src = new TempDir("src");
        var show = MakeShow(src, files: 4, size: 1_000_000);
        var phone = new FakeMtpDriver();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        phone.BeforeWrite = (_, written) => { if (written > 0) started.TrySetResult(); };

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        var target = engine.AddTarget(phone, Config(isolated));
        var job = engine.Copy([show], [target]);
        await started.Task.WaitAsync(Timeout, Ct);
        target.Pause();

        // En pausa no se escribe nada (lo que ya estaba en marcha termina su bloque).
        await Task.Delay(200, Ct);
        var before = engine.GetSnapshot().Targets.Single(t => t.Id == target.Id).BytesDone;
        await Task.Delay(400, Ct);
        Assert.Equal(before, engine.GetSnapshot().Targets.Single(t => t.Id == target.Id).BytesDone);
        Assert.False(job.Completion.IsCompleted);

        target.Resume();
        Assert.Equal(new JobResult(4, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        SameTree(show, phone);
    }

    [Theory]
    [MemberData(nameof(Isolated))]
    public async Task Pulling_the_cable_mid_file_waits_without_retries_and_reattaches_by_its_marker(bool isolated)
    {
        using var src = new TempDir("src");
        using var disk = new TempDir("disk");
        var show = MakeShow(src, files: 5, size: 600_000);
        var phone = new FakeMtpDriver();
        var pulled = 0;

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(phone, Config(isolated));
        var other = engine.AddTarget(disk.Path);
        phone.BeforeWrite = (_, written) =>
        {
            // A mitad del tercer fichero: cable fuera.
            if (written >= 256.KB() && phone.Files.Count >= 2 && Interlocked.Exchange(ref pulled, 1) == 0) phone.Unplug();
        };

        var job = engine.Copy([show], [target, other]);
        await WaitUntilAsync(() => !target.IsConnected, "el teléfono queda desconectado");
        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single(t => t.Id == other.Id).FilesDone == 5, "el disco termina sin esperar");
        Assert.False(job.Completion.IsCompleted);
        Assert.Empty(log.Of<FileRetrying>());   // la desconexión no gasta reintentos
        Assert.Contains(log.Of<TargetDisconnected>(), d => d.TargetId == target.Id);
        // El teléfono se quedó con el parcial a medias: nunca con el nombre final.
        Assert.Contains(phone.Files.Keys, k => k.EndsWith(PartFiles.Extension, StringComparison.Ordinal));

        phone.BeforeWrite = null;
        phone.Plug();   // vuelve con su marca

        Assert.Equal(new JobResult(10, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assert.Contains(log.Of<TargetReconnected>(), r => r.TargetId == target.Id && r.How == "marca");
        Assert.Empty(log.Of<FileRetrying>());
        await WaitUntilAsync(() => !phone.Files.Keys.Any(k => k.EndsWith(PartFiles.Extension, StringComparison.Ordinal)), "el parcial viejo se borra al volver");
        SameTree(show, phone);
        await WaitUntilAsync(() => !phone.HasMarker, "la marca se quita al terminar");
    }

    [Fact]
    public async Task Coming_back_as_a_new_driver_reattaches_by_its_marker_and_writes_through_the_new_one()
    {
        using var src = new TempDir("src");
        var show = MakeShow(src, files: 4, size: 600_000);
        var phone = new FakeMtpDriver();
        var pulled = 0;

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(phone);
        phone.BeforeWrite = (_, written) =>
        {
            if (written >= 128.KB() && phone.Files.Count >= 1 && Interlocked.Exchange(ref pulled, 1) == 0) phone.Unplug();
        };
        var job = engine.Copy([show], [target]);
        await WaitUntilAsync(() => !target.IsConnected, "desconectado");

        // El cliente lo vuelve a registrar con otro driver (otra conexión al mismo teléfono): manda su marca.
        var again = new SameDevice(phone);
        phone.BeforeWrite = null;
        phone.Plug();
        Assert.Same(target, engine.AddTarget(again));
        Assert.Same(again, target.Driver);

        Assert.Equal(new JobResult(4, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assert.True(again.Opened > 0, "lo que faltaba se escribió por el driver nuevo");
        Assert.Empty(log.Of<FileRetrying>());
        SameTree(show, phone);
    }

    [Fact]
    public async Task A_phone_that_hangs_is_cut_by_the_stall_probe_and_resumes_when_it_answers()
    {
        using var src = new TempDir("src");
        var show = MakeShow(src, files: 4, size: 600_000);
        var phone = new FakeMtpDriver();
        var hung = 0;
        var timings = new EngineTimings
        {
            StallProbeAfter = TimeSpan.FromMilliseconds(300),
            ProbeTimeout = TimeSpan.FromMilliseconds(300),
            ProbeBackoff = TimeSpan.FromMilliseconds(300),
        };

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { Timings = timings });
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(phone, Config(isolated: true));
        phone.BeforeWrite = (_, written) =>
        {
            if (written >= 128.KB() && phone.Files.Count >= 1 && Interlocked.Exchange(ref hung, 1) == 0) phone.Hang();
        };
        var job = engine.Copy([show], [target]);

        // La escritura no vuelve: la sonda de atasco ve que no contesta y corta su E/S.
        await WaitUntilAsync(() => !target.IsConnected, "el teléfono colgado se da por desconectado");
        Assert.False(job.Completion.IsCompleted);

        phone.BeforeWrite = null;
        phone.Unhang();
        Assert.Equal(new JobResult(4, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assert.Empty(log.Of<FileRetrying>());
        await WaitUntilAsync(() => !phone.Files.Keys.Any(k => k.EndsWith(PartFiles.Extension, StringComparison.Ordinal)), "sin parciales");
        SameTree(show, phone);
    }

    // ───────── configuraciones imposibles ─────────

    [Fact]
    public async Task Unbuffered_is_rejected_for_a_driver_that_cannot_do_it()
    {
        await using var engine = CopyEngine.Create();
        var phone = new FakeMtpDriver();

        var e = Assert.Throws<ArgumentException>(() => engine.AddTarget(phone, new TargetConfig { WriteMode = WriteMode.Unbuffered }));
        Assert.Equal(MessageCode.DriverNoUnbuffered, EngineErrors.MessageOf(e));
        Assert.Empty(engine.Targets);

        // Y tampoco se puede cambiar en caliente.
        var target = engine.AddTarget(phone);
        var hot = Assert.Throws<ArgumentException>(() => target.SetWriteMode(WriteMode.Unbuffered));
        Assert.Equal(MessageCode.DriverNoUnbuffered, EngineErrors.MessageOf(hot));
        Assert.Equal(WriteMode.Buffered, target.WriteMode);
    }

    [Fact]
    public async Task A_driver_that_cannot_rename_or_write_in_chunks_is_rejected()
    {
        await using var engine = CopyEngine.Create();
        var noRename = new FakeMtpDriver().With(c => c with { Renames = false });
        var noChunks = new FakeMtpDriver().With(c => c with { WritesInChunks = false });

        Assert.Equal(MessageCode.DriverCannotRename, EngineErrors.MessageOf(Assert.Throws<ArgumentException>(() => engine.AddTarget(noRename))));
        Assert.Equal(MessageCode.DriverNoChunks, EngineErrors.MessageOf(Assert.Throws<ArgumentException>(() => engine.AddTarget(noChunks))));
        Assert.Empty(engine.Targets);
    }

    [Fact]
    public async Task Moving_mirroring_and_browsing_need_a_folder_target()
    {
        using var src = new TempDir("src");
        var show = MakeShow(src, files: 1);
        await using var engine = CopyEngine.Create(null, new EngineServices { RecycleBin = null });
        var target = engine.AddTarget(new FakeMtpDriver());

        var move = Assert.Throws<NotSupportedException>(() => engine.Copy([show], [target], new CopyOptions { Move = new MoveOptions() }));
        Assert.Equal(MessageCode.DriverNoFileSystem, EngineErrors.MessageOf(move));
        var mirror = Assert.Throws<NotSupportedException>(() => engine.Copy([show], [target], new CopyOptions { Mode = CopyMode.Mirror }));
        Assert.Equal(MessageCode.DriverNoFileSystem, EngineErrors.MessageOf(mirror));
        Assert.Equal(MessageCode.DriverNoFileSystem, EngineErrors.MessageOf(Assert.Throws<NotSupportedException>(() => target.Browse())));
        Assert.Null(target.IndexState);
        var plan = Assert.Single(engine.PlanRemoval([show], [target], new CopyOptions()));
        Assert.Equal(MessageCode.DriverNoFileSystem, plan.RefusedCode);
    }

    [Fact]
    public async Task The_disk_driver_is_the_default_and_says_it_can_do_everything()
    {
        using var dst = new TempDir("dst");
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);

        var driver = Assert.IsType<FileSystemTargetDriver>(target.Driver);
        Assert.Equal(target.Root, driver.Root);
        Assert.Equal(TargetDriverCapabilities.FileSystemDefaults, driver.Capabilities);
        // Registrar la misma carpeta con su driver es el mismo destino.
        Assert.Same(target, engine.AddTarget(new FileSystemTargetDriver(target.Root)));
    }

    /// <summary>Otro driver para el mismo teléfono (otra conexión): cuenta cuántas subidas abre.</summary>
    private sealed class SameDevice(FakeMtpDriver phone) : ITargetDriver
    {
        public int Opened;
        public string Root => phone.Root;
        public TargetDriverCapabilities Capabilities => phone.Capabilities;
        public bool RootExists() => phone.RootExists();
        public bool Responds() => phone.Responds();
        public long? FreeSpace() => phone.FreeSpace();
        public IReadOnlyList<TargetFileStat?> Stat(IReadOnlyList<string> paths) => phone.Stat(paths);
        public ITargetPart OpenPart(TargetPartRequest request, Action<string>? abandoned = null)
        {
            Interlocked.Increment(ref Opened);
            return phone.OpenPart(request, abandoned);
        }
        public bool DeletePart(string path) => phone.DeletePart(path);
        public Guid? ReadMarker() => phone.ReadMarker();
        public void WriteMarker(Guid sessionId) => phone.WriteMarker(sessionId);
        public void DeleteMarker() => phone.DeleteMarker();
    }
}
