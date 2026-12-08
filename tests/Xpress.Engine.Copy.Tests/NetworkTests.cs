using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Carpetas de red: un error de red no es culpa del fichero. Si el recurso deja de responder, el
/// destino espera sin gastar reintentos; si el que cae es el origen, el fichero espera a que vuelva.
/// Y un recurso que no admite escribir sin caché falla claro, sin reintentos, para que el cliente
/// lo pase a «con búfer».
/// </summary>
public sealed class NetworkTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>El error que da el sistema cuando se corta la red (ERROR_NETNAME_DELETED / ENETDOWN).</summary>
    private static IOException NetworkError() => new("La red se cortó (simulado)",
        OperatingSystem.IsWindows() ? unchecked((int)0x80070040) : OperatingSystem.IsMacOS() ? 50 : 100);

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var limit = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!condition())
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException($"No se cumplió: {what}");
            await Task.Delay(20, Ct);
        }
    }

    [Fact]
    public void Network_and_unbuffered_errors_are_recognized_by_code()
    {
        Assert.True(Errors.Disconnected(NetworkError()));
        Assert.False(Errors.Disconnected(new IOException("otro", OperatingSystem.IsWindows() ? unchecked((int)0x80070005) : 13)));
        Assert.False(Errors.Disconnected(new InvalidOperationException()));
        Assert.Equal(ReasonCode.UnbufferedNotSupported, Errors.Permanent(new ReasonIOException(ReasonCode.UnbufferedNotSupported, "x")));
        if (OperatingSystem.IsWindows()) Assert.True(Errors.UnbufferedRejected(new IOException("87", unchecked((int)0x80070057))));
        if (OperatingSystem.IsLinux()) Assert.True(Errors.UnbufferedRejected(new IOException("EINVAL", 22)));
        Assert.False(Errors.UnbufferedRejected(NetworkError()));
    }

    [Fact]
    public async Task A_network_error_from_a_share_that_stops_responding_late_waits_without_spending_retries()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("nas");
        for (var i = 0; i < 4; i++) src.File($"Show/e{i}.bin", 200_000, seed: i);
        var show = Path.Combine(src.Path, "Show");

        var probe = new FakeDeviceProbe();
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { Io = io, DeviceProbe = probe });
        // Con la ventana normal (50 ms) el fallo contaría como intento; la de red da margen al recurso.
        engine.Timings.DeviceProbeWindow = TimeSpan.FromMilliseconds(50);
        engine.Timings.NetworkProbeWindow = TimeSpan.FromSeconds(5);
        var target = engine.AddTarget(dst.Path);
        await using var log = await EventLog.StartAsync(engine);

        var down = false;
        probe.Unplug(target, () => Volatile.Read(ref down));
        var failed = 0;
        io.BeforeWrite = (_, _) =>
        {
            if (Interlocked.Increment(ref failed) != 2) return Task.CompletedTask;
            // El recurso tarda en dejar de responder: más que la ventana normal, menos que la de red.
            _ = Task.Run(async () => { await Task.Delay(400); Volatile.Write(ref down, true); });
            throw NetworkError();
        };

        var job = engine.Copy([show], [target], new CopyOptions { Retries = 0 });
        await WaitUntilAsync(() => !target.IsConnected, "el destino de red queda desconectado");
        Volatile.Write(ref down, false);   // vuelve el NAS

        var result = await job.Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(new JobResult(4, 0, 0, 0), result);
        Assert.Empty(log.Of<FileRetrying>());
        Assert.Contains(log.Of<FileRequeued>(), e => e.Code == ReasonCode.TargetDisconnected);
        Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));
    }

    [Fact]
    public async Task A_network_source_that_drops_makes_the_file_wait_and_it_is_copied_when_it_returns()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        for (var i = 0; i < 3; i++) src.File($"Share/e{i}.bin", 150_000, seed: i);
        var share = Path.Combine(src.Path, "Share");
        var away = Path.Combine(src.Path, "Share-caida");

        var io = new FakeEngineIo();
        // La carpeta es su propio volumen, como \\servidor\recurso: si se cae, no está ni su raíz.
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() },
            new EngineServices { Io = io, VolumeResolver = new ShareVolumes(share) });
        engine.Timings.NetworkProbeWindow = TimeSpan.FromMilliseconds(100);
        engine.Timings.ProbeBackoff = TimeSpan.FromMilliseconds(100);
        var target = engine.AddTarget(dst.Path);
        await using var log = await EventLog.StartAsync(engine);

        // Mientras el recurso está caído, toda lectura da error de red (como un SMB de verdad).
        var dropped = 0;
        var down = false;
        io.OnRead = path =>
        {
            if (Volatile.Read(ref down)) throw NetworkError();
            if (Interlocked.Increment(ref dropped) != 2) return;
            // Se cae el recurso de origen (antes de abrir el fichero: no hay nada abierto en él).
            Volatile.Write(ref down, true);
            Directory.Move(share, away);
            _ = Task.Run(async () =>
            {
                await Task.Delay(800);
                Directory.Move(away, share);
                Volatile.Write(ref down, false);
            });
            throw NetworkError();
        };

        var result = await engine.Copy([share], [target], new CopyOptions { Retries = 0 }).Completion.WaitAsync(Timeout, Ct);
        Assert.True(result == new JobResult(3, 0, 0, 0), $"{result}: {string.Join(" | ", log.Of<FileFailed>().Select(f => $"{f.Code} {f.Reason}"))}");
        Assert.Empty(log.Of<FileRetrying>());
        Assert.Contains(log.Of<FileRequeued>(), e => e.Code == ReasonCode.SourceUnavailable);
        Assertions.SameTree(share, dst.Path);   // se tiró la raíz del recurso: queda en la raíz
    }

    [Fact]
    public async Task Unbuffered_not_supported_fails_without_retries_and_the_client_switches_to_buffered()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("nas");
        for (var i = 0; i < 2; i++) src.File($"Show/e{i}.bin", 200_000, seed: i);
        var show = Path.Combine(src.Path, "Show");

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() }, new EngineServices { Io = io });
        var target = engine.AddTarget(dst.Path, new TargetConfig { WriteMode = WriteMode.Unbuffered });
        await using var log = await EventLog.StartAsync(engine);
        io.BeforeWrite = (t, _) => t.WriteMode == WriteMode.Unbuffered
            ? throw new ReasonIOException(ReasonCode.UnbufferedNotSupported, dst.Path)
            : Task.CompletedTask;

        var first = await engine.Copy([show], [target], new CopyOptions { Retries = 3 }).Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(new JobResult(0, 0, 2, 0), first);
        Assert.Empty(log.Of<FileRetrying>());   // definitivo: reintentar no sirve
        Assert.All(log.Of<FileFailed>(), e => Assert.Equal(ReasonCode.UnbufferedNotSupported, e.Code));
        Assertions.NoPartials(dst.Path);

        // El cliente lo pasa a «con búfer» y reintenta lo fallado.
        target.SetWriteMode(WriteMode.Buffered);
        Assert.Equal(WriteMode.Buffered, target.WriteMode);
        Assert.Equal(WriteMode.Unbuffered, target.Config.WriteMode);   // la configuración original no cambia
        target.RetryFailed();
        await WaitUntilAsync(() => engine.GetSnapshot().Targets.Single() is { FilesDone: 2, FilesFailed: 0 }, "se copia con búfer");
        Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));
    }

    [Fact]
    public async Task Switching_to_unbuffered_with_an_unaligned_chunk_throws_like_adding_it()
    {
        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 1000 });
        using var dst = new TempDir("dst");
        var target = engine.AddTarget(dst.Path);
        Assert.Throws<ArgumentException>(() => target.SetWriteMode(WriteMode.Unbuffered));
        Assert.Equal(WriteMode.Buffered, target.WriteMode);
    }

    /// <summary>Todo lo que cuelga de <paramref name="share"/> es un volumen aparte (un recurso de red).</summary>
    private sealed class ShareVolumes(string share) : IVolumeResolver, IVolumeMap
    {
        public IVolumeMap Snapshot() => this;

        public string VolumeOf(string fullPath) =>
            fullPath.StartsWith(share, StringComparison.OrdinalIgnoreCase) ? share : Path.GetPathRoot(fullPath)!;
    }
}
