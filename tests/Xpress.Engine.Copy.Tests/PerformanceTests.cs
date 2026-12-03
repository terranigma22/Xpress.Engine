using System.Diagnostics;

namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Un destino rápido nunca va al paso de uno lento: el lector no espera a nadie al terminar un
/// fichero y cada destino escribe su cola a su ritmo (el usuario lo midió en Windows: el Copier
/// tardaba 44 s y 1:21 en dos discos; el engine, 1:20 en los dos).
/// </summary>
public sealed class PerformanceTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const int Files = 16;
    private const int FileSize = 512 * 1024;
    private const int Chunk = 64 * 1024;                     // 8 bloques por fichero
    private static readonly TimeSpan SlowPerBlock = TimeSpan.FromMilliseconds(20);   // lento: ~2,6 s en total

    [Theory]
    [InlineData(64)]   // RAM de sobra: el rápido va todo lo rápido que puede
    [InlineData(2)]    // RAM justa: el lento ocupa su parte y el rápido sigue igualmente
    public async Task A_fast_target_does_not_wait_for_a_slow_one(int sharedRamMb)
    {
        using var src = new TempDir("src");
        using var fastDir = new TempDir("fast");
        using var slowDir = new TempDir("slow");
        for (var i = 0; i < Files; i++) src.File($"Show/E{i:00}.mkv", FileSize, seed: i + 1);
        var show = Path.Combine(src.Path, "Show");

        await using var engine = CopyEngine.Create(new EngineOptions { SharedRam = sharedRamMb * 1024L * 1024, SharedChunk = Chunk });
        var fast = engine.AddTarget(fastDir.Path);
        var slow = engine.AddTarget(slowDir.Path);
        engine.TestBeforeWrite = (target, _) => target == slow ? Task.Delay(SlowPerBlock) : Task.CompletedTask;

        var clock = Stopwatch.StartNew();
        var job = engine.Copy([show], [fast, slow]);
        var limit = DateTime.UtcNow + Timeout;
        while (engine.GetSnapshot().Targets.Single(t => t.Id == fast.Id).FilesDone < Files)
        {
            Assert.True(DateTime.UtcNow < limit, "El destino rápido no terminó a tiempo.");
            await Task.Delay(5, Ct);
        }
        var fastTime = clock.Elapsed;
        var slowDoneWhenFastFinished = engine.GetSnapshot().Targets.Single(t => t.Id == slow.Id).FilesDone;
        await job.Completion.WaitAsync(Timeout, Ct);
        var slowTime = clock.Elapsed;

        // El rápido termina mucho antes que el lento, que aún iba por la mitad o menos.
        Assert.True(fastTime < slowTime * 0.5, $"Rápido {fastTime.TotalSeconds:0.00} s, lento {slowTime.TotalSeconds:0.00} s.");
        Assert.True(slowDoneWhenFastFinished < Files, "El lento no debería haber terminado a la vez que el rápido.");
        Assertions.SameTree(show, Path.Combine(fastDir.Path, "Show"));
        Assertions.SameTree(show, Path.Combine(slowDir.Path, "Show"));
        Assert.Equal(0, engine.GetSnapshot().SharedRamInUse);
    }

    [Fact]
    public async Task The_adaptive_shared_ram_stays_between_512_MB_and_4_GB()
    {
        await using var engine = CopyEngine.Create();
        Assert.InRange(engine.SharedRam, 512L * 1024 * 1024, 4L * 1024 * 1024 * 1024);
    }

    [Fact]
    public async Task Limit_ram_never_lets_a_target_pass_its_cap_and_still_finishes()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        for (var i = 0; i < 6; i++) src.File($"Show/E{i}.mkv", 3 * FileSize, seed: i + 1);
        var show = Path.Combine(src.Path, "Show");

        await using var engine = CopyEngine.Create(new EngineOptions { SharedRam = 4L * 1024 * 1024, SharedChunk = Chunk, LimitRam = true });
        var cap = 256 * 1024;
        var ta = engine.AddTarget(a.Path, new TargetConfig { Read = Read.Shared(maxRam: cap) });
        var tb = engine.AddTarget(b.Path, new TargetConfig { Read = Read.Shared(maxRam: cap) });
        long worst = 0;
        engine.TestBeforeWrite = async (target, _) =>
        {
            worst = Math.Max(worst, target.SharedQueued);
            if (target == tb) await Task.Delay(5);
        };

        await engine.Copy([show], [ta, tb]).Completion.WaitAsync(Timeout, Ct);

        Assert.InRange(worst, 0, cap);
        Assertions.SameTree(show, Path.Combine(a.Path, "Show"));
        Assertions.SameTree(show, Path.Combine(b.Path, "Show"));
    }

    [Fact]
    public async Task Limit_ram_uses_the_global_cap_when_targets_have_none()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        for (var i = 0; i < 4; i++) src.File($"Show/E{i}.mkv", 3 * FileSize, seed: i + 1);
        var show = Path.Combine(src.Path, "Show");

        var cap = 256 * 1024;
        await using var engine = CopyEngine.Create(new EngineOptions { SharedRam = 8L * 1024 * 1024, SharedChunk = Chunk, LimitRam = true, LimitedRam = cap });
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        long worst = 0;
        engine.TestBeforeWrite = async (target, _) =>
        {
            worst = Math.Max(worst, target.SharedQueued);
            if (target == tb) await Task.Delay(5);
        };

        await engine.Copy([show], [ta, tb]).Completion.WaitAsync(Timeout, Ct);

        Assert.InRange(worst, 0, cap);
        Assertions.SameTree(show, Path.Combine(b.Path, "Show"));
    }
}
