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
}
