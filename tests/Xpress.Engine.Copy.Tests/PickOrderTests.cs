using System.Collections.Concurrent;

namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// El orden en que el lector compartido elige los ficheros: por llegada, salvo lo pedido primero, la
/// prioridad del destino y los ficheros que van a más destinos. Elegir corta en cuanto nada de detrás
/// puede ganar (para que cientos de miles en cola no frenen): estos tests vigilan que el orden no cambie.
/// </summary>
public sealed class PickOrderTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Folder(TempDir src, string name, int files)
    {
        for (var i = 0; i < files; i++) src.File($"{name}/{name}{i:D2}.bin", 4_000, seed: i + 1);
        return Path.Combine(src.Path, name);
    }

    private static (CopyEngine Engine, ConcurrentQueue<(int Target, string File)> Started) Create()
    {
        var started = new ConcurrentQueue<(int, string)>();
        var io = new FakeEngineIo { OnStarted = t => started.Enqueue((t.TargetId, Path.GetFileName(t.DestinationPath))) };
        return (CopyEngine.Create(null, new EngineServices { Io = io }), started);
    }

    private static List<string> To(ConcurrentQueue<(int Target, string File)> started, Target target) =>
        [.. started.Where(s => s.Target == target.Id).Select(s => s.File)];

    [Fact]
    public async Task Files_go_in_arrival_order_also_with_another_target_paused()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var show = Folder(src, "s", 20);
        var (engine, started) = Create();
        await using var _ = engine;
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        tb.Pause();
        var job = engine.Copy([show], [ta, tb]);
        await WaitUntilAsync(() => To(started, ta).Count == 20, "A copiado");
        tb.Resume();
        await job.Completion.WaitAsync(Timeout, Ct);

        List<string> inOrder = [.. Enumerable.Range(0, 20).Select(i => $"s{i:D2}.bin")];
        Assert.Equal(inOrder, To(started, ta));
        Assert.Equal(inOrder, To(started, tb));
    }

    [Fact]
    public async Task A_file_that_goes_to_more_targets_and_a_higher_priority_win_over_arrival()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        using var c = new TempDir("c");
        var solo = Folder(src, "solo", 10);
        var both = Folder(src, "both", 5);
        var high = Folder(src, "high", 3);
        var (engine, started) = Create();
        await using var _ = engine;
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        var tc = engine.AddTarget(c.Path);
        engine.Pause();
        // Llegan en este orden: lo que va solo a A, lo que va a A y B, y lo de C, que tiene más prioridad.
        var jobs = new[] { engine.Copy([solo], [ta]), engine.Copy([both], [ta, tb]), engine.Copy([high], [tc]) };
        await WaitUntilAsync(() => ta.WorkCount == 15 && tb.WorkCount == 5 && tc.WorkCount == 3, "todo en cola");
        tc.Priority = 1;
        engine.Resume();
        await Task.WhenAll(jobs.Select(j => j.Completion)).WaitAsync(Timeout, Ct);

        // Cada destino recibe lo suyo en orden. (Cuándo empieza a escribir cada destino no dice el orden
        // de elección entre destinos: el lector atiende a otros mientras uno espera.)
        Assert.Equal(["high00.bin", "high01.bin", "high02.bin"], To(started, tc));
        // En A, lo que va a dos destinos va antes que lo que va solo, aunque llegó después; cada grupo en orden.
        var inA = To(started, ta);
        Assert.True(inA.IndexOf("both00.bin") < inA.IndexOf("solo00.bin"), string.Join(", ", inA));
        Assert.Equal([.. Enumerable.Range(0, 5).Select(i => $"both{i:D2}.bin")], inA.Where(f => f.StartsWith("both", StringComparison.Ordinal)));
        Assert.Equal([.. Enumerable.Range(0, 10).Select(i => $"solo{i:D2}.bin")], inA.Where(f => f.StartsWith("solo", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Copy_first_still_jumps_ahead_when_the_queue_is_long()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var show = Folder(src, "s", 30);
        var (engine, started) = Create();
        await using var _ = engine;
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        engine.Pause();
        var job = engine.Copy([show], [ta, tb]);
        await WaitUntilAsync(() => ta.WorkCount == 30 && tb.WorkCount == 30, "en cola");
        var last = ta.GetWork().Single(w => w.Path.EndsWith("s29.bin", StringComparison.Ordinal));
        Assert.True(ta.CopyFirst(last.Id));
        engine.Resume();
        await job.Completion.WaitAsync(Timeout, Ct);

        Assert.Equal("s29.bin", To(started, ta)[0]);
        Assert.Equal([.. Enumerable.Range(0, 29).Select(i => $"s{i:D2}.bin")], To(started, ta).Skip(1));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var limit = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException($"No se cumplió: {what}");
            await Task.Delay(10, Ct);
        }
    }
}
