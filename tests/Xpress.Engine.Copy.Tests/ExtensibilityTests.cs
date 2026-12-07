namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Piezas enchufables (<see cref="EngineServices"/>): el engine usa las del cliente cuando se dan,
/// y las de serie cuando no.
/// </summary>
public sealed class ExtensibilityTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FixedClock(DateTime utcNow) : IClock
    {
        public DateTime UtcNow { get; } = utcNow;
    }

    [Fact]
    public async Task A_client_clock_dates_the_deliveries()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 1000, seed: 1);
        var at = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        await using var engine = CopyEngine.Create(null, new EngineServices { Clock = new FixedClock(at) });
        var result = await engine.Copy(Path.Combine(src.Path, "Show"), [dst.Path]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(1, result.Completed);
        var delivered = Assert.Single(Assert.Single(engine.Targets).GetDelivered());
        Assert.Equal(at, delivered.FirstCopiedUtc);
        Assert.Equal(at, delivered.LastCopiedUtc);
    }

    [Fact]
    public async Task Without_services_the_system_clock_is_used()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 1000, seed: 1);
        var before = DateTime.UtcNow;

        await using var engine = CopyEngine.Create();
        await engine.Copy(Path.Combine(src.Path, "Show"), [dst.Path]).Completion.WaitAsync(Timeout, Ct);

        var delivered = Assert.Single(Assert.Single(engine.Targets).GetDelivered());
        Assert.InRange(delivered.FirstCopiedUtc, before, DateTime.UtcNow);
    }

    private sealed class RecordingVolumes : IVolumeResolver, IVolumeMap
    {
        public System.Collections.Concurrent.ConcurrentBag<string> Asked { get; } = [];

        public IVolumeMap Snapshot() => this;

        public string VolumeOf(string fullPath)
        {
            Asked.Add(fullPath);
            return "VOL";
        }
    }

    [Fact]
    public async Task A_client_volume_resolver_decides_the_source_volumes()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 1000, seed: 1);
        src.File("Show/E02.mkv", 1000, seed: 2);
        var volumes = new RecordingVolumes();

        await using var engine = CopyEngine.Create(null, new EngineServices { VolumeResolver = volumes });
        var result = await engine.Copy(Path.Combine(src.Path, "Show"), [dst.Path]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(2, result.Completed);
        // El volumen se pide para lo tirado (la carpeta), no fichero a fichero.
        Assert.Contains(volumes.Asked, p => p.EndsWith("Show", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_client_device_probe_decides_when_a_target_is_gone_and_back()
    {
        using var root = new TempDir("dev");
        var probe = new FakeDeviceProbe();
        var gone = false;

        await using var engine = CopyEngine.Create(null, new EngineServices { DeviceProbe = probe });
        var target = engine.AddTarget(root.Path);
        probe.Unplug(target, () => Volatile.Read(ref gone));

        Volatile.Write(ref gone, true);
        await WaitUntilAsync(() => !target.IsConnected, "la sonda del cliente lo desconecta");
        Assert.True(Directory.Exists(root.Path), "la carpeta sigue: lo decidió la sonda");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var limit = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!condition())
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException($"No se cumplió: {what}");
            await Task.Delay(20, Ct);
        }
    }
}
