namespace Xpress.Engine.Copy.Tests;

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
    public async Task No_average_until_one_second_and_idle_time_neither_counts_nor_resets()
    {
        using var dir = new TempDir("speed");
        await using var engine = QuietEngine();
        var target = engine.AddTarget(dir.Path);

        Ticks(target, 3, 50.MB());                // 0,75 s: todavía sin media
        Assert.Equal(0, target.AverageSpeed);

        Ticks(target, 1, 50.MB());                // 1 s: ya hay media
        Assert.Equal(200.MB(), target.AverageSpeed, precision: 0);

        for (var i = 0; i < 40; i++)              // 10 s sin trabajo: ni baja ni se reinicia
            target.UpdateSpeed(Tick, writing: false, paused: false, idle: true);
        Assert.Equal(200.MB(), target.AverageSpeed, precision: 0);

        Ticks(target, 4, 5.MB());                 // más trabajo en la misma sesión: 220 MB en 2 s
        Assert.Equal(110.MB(), target.AverageSpeed, precision: 0);
    }

    [Fact]
    public async Task Session_counters_are_never_reset_while_the_target_exists()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var first = src.File("first.bin", 1_000_000, seed: 1);
        var second = src.File("second.bin", 3_000_000, seed: 2);

        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);

        await engine.Copy([first], [target]).Completion;    // termina antes de tirar lo siguiente
        await engine.Copy([second], [target]).Completion;

        // Es la misma sesión: se acumula todo lo tirado (estadísticas y pagos dependen de ello).
        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal(4_000_000, t.BytesTotal);
        Assert.Equal(4_000_000, t.BytesDone);
        Assert.Equal(2, t.FilesDone);
        Assert.Equal(2, t.FilesTotal);
        Assert.Equal(100, t.Percent);
    }

    [Fact]
    public async Task Elapsed_counts_only_working_time_and_reaches_the_snapshot()
    {
        using var dir = new TempDir("speed");
        await using var engine = QuietEngine();
        var target = engine.AddTarget(dir.Path);

        Ticks(target, 8, 1.MB());                 // 2 s trabajando
        Ticks(target, 20, 0, paused: true);       // 5 s en pausa: no cuentan
        target.UpdateSpeed(Tick, writing: false, paused: false, idle: true);   // ocioso: tampoco

        Assert.Equal(TimeSpan.FromSeconds(2), target.WorkingTime);
        Assert.Equal(TimeSpan.FromSeconds(2), engine.GetSnapshot().Targets.Single().Elapsed);
    }
}
