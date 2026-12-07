namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// El engine es la pieza angular: un fallo de un servicio de fondo no puede dejarlo mudo, y una
/// sonda colgada no puede parar la reconexión de los demás.
/// </summary>
public sealed class ResilienceTests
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

    [Fact]
    public async Task A_bad_telemetry_tick_does_not_stop_the_copy()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/a.bin", 256_000);

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions
        {
            TelemetryInterval = TimeSpan.FromMilliseconds(20),
            CopyEmptyFiles = true,
        }, new EngineServices { Io = io });
        io.TelemetryTick = () => throw new InvalidOperationException("tick roto");

        var result = await engine.Copy(Path.Combine(src.Path, "Show"), [dst.Path])
            .Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(1, result.Completed);
        await WaitUntilAsync(() => engine.GetSnapshot().Health?.State != EngineHealth.Healthy,
            "el fallo de telemetría se publica");

        var health = engine.GetSnapshot().Health;
        Assert.NotNull(health);
        Assert.Equal("telemetría", health.Component);
        Assert.True(health.Faults > 0);
    }

    [Fact]
    public async Task Health_recovers_when_the_bad_tick_stops()
    {
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions
        {
            TelemetryInterval = TimeSpan.FromMilliseconds(20),
        }, new EngineServices { Io = io });
        io.TelemetryTick = () => throw new InvalidOperationException("tick roto");
        await WaitUntilAsync(() => engine.GetSnapshot().Health?.State != EngineHealth.Healthy,
            "el fallo se publica");

        io.TelemetryTick = null;
        await WaitUntilAsync(() => engine.GetSnapshot().Health?.State == EngineHealth.Healthy,
            "la salud vuelve sola");
    }

    [Fact]
    public async Task A_hung_device_probe_does_not_stop_the_reconnect_loop()
    {
        using var root = new TempDir("hung");
        var probe = new FakeDeviceProbe();
        await using var engine = CopyEngine.Create(null, new EngineServices { DeviceProbe = probe });
        engine.Timings.ProbeTimeout = TimeSpan.FromMilliseconds(100);
        var target = engine.AddTarget(root.Path);
        probe.Unplug(target, () =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(5));
            return false;
        });

        // Con la sonda bloqueada, el bucle debe seguir latiendo cada segundo.
        await WaitUntilAsync(() => engine.ReconnectTicks >= 3, "la reconexión sigue latiendo");
    }

    [Fact]
    public async Task A_slow_device_probe_never_disconnects_a_device_that_is_there()
    {
        using var root = new TempDir("slow");
        var probe = new FakeDeviceProbe();
        await using var engine = CopyEngine.Create(null, new EngineServices { DeviceProbe = probe });
        engine.Timings.ProbeTimeout = TimeSpan.FromMilliseconds(100);
        engine.Timings.ProbeBackoff = TimeSpan.FromMilliseconds(100);
        var target = engine.AddTarget(root.Path);
        // Un USB saturado: comprobar la raíz tarda más que el plazo, pero el dispositivo está.
        probe.Unplug(target, () =>
        {
            Thread.Sleep(400);
            return false;
        });

        await WaitUntilAsync(() => engine.ReconnectTicks >= 3, "la reconexión late");
        Assert.True(engine.GetSnapshot().Targets.Single().IsConnected, "una sonda lenta no desconecta");
    }
}
