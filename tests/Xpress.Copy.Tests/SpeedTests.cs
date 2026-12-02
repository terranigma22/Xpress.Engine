namespace Xpress.Copy.Tests;

/// <summary>La velocidad que se muestra es la media real, no la instantánea.</summary>
public sealed class SpeedTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(250);

    // Telemetría casi parada: los tests llaman a UpdateSpeed a mano sin que el bucle interfiera.
    private static CopyEngine QuietEngine() =>
        CopyEngine.Create(new EngineOptions { TelemetryInterval = TimeSpan.FromHours(1) });

    private static void Ticks(Target target, int count, long bytesPerTick, bool paused = false)
    {
        for (var i = 0; i < count; i++)
        {
            target.AddWritten(bytesPerTick);
            target.UpdateSpeed(Tick, writing: true, paused: paused, idle: false);
        }
    }

    [Fact]
    public async Task A_burst_does_not_inflate_the_average()
    {
        using var dir = new TempDir("speed");
        await using var engine = QuietEngine();
        var target = engine.AddTarget(dir.Path);

        Ticks(target, 4, 25.MB());   // 1 s escribiendo 100 MB (ráfaga a la caché)
        Ticks(target, 4, 0);         // 1 s parado mientras el sistema vuelca

        Assert.Equal(50.MB(), target.AverageSpeed, precision: 0);
        Assert.True(target.CurrentSpeed < target.AverageSpeed, "La instantánea cae; la media se mantiene.");
    }

    [Fact]
    public async Task Paused_time_does_not_lower_the_average()
    {
        using var dir = new TempDir("speed");
        await using var engine = QuietEngine();
        var target = engine.AddTarget(dir.Path);

        Ticks(target, 8, 10.MB());                // 2 s a 40 MB/s
        var before = target.AverageSpeed;
        Ticks(target, 40, 0, paused: true);       // 10 s en pausa

        Assert.Equal(40.MB(), before, precision: 0);
        Assert.Equal(before, target.AverageSpeed, precision: 0);
    }

    [Fact]
    public async Task No_average_until_one_second_of_work_and_reset_when_idle()
    {
        using var dir = new TempDir("speed");
        await using var engine = QuietEngine();
        var target = engine.AddTarget(dir.Path);

        Ticks(target, 3, 50.MB());                // 0,75 s: todavía sin media
        Assert.Equal(0, target.AverageSpeed);

        Ticks(target, 1, 50.MB());                // 1 s: ya hay media
        Assert.Equal(200.MB(), target.AverageSpeed, precision: 0);

        target.UpdateSpeed(Tick, writing: false, paused: false, idle: true);
        Assert.Equal(0, target.AverageSpeed);

        Ticks(target, 4, 5.MB());                 // trabajo nuevo: media limpia, sin arrastrar la anterior
        Assert.Equal(20.MB(), target.AverageSpeed, precision: 0);
    }
}
