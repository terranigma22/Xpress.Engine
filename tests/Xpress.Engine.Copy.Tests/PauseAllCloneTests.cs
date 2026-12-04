namespace Xpress.Engine.Copy.Tests;

/// <summary>Pausa general del engine y «Clonar lista» de un destino a otros.</summary>
public sealed class PauseAllCloneTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Show(TempDir src)
    {
        for (var i = 0; i < 4; i++) src.File($"Show/s1/e{i}.bin", 200_000, seed: i);
        return Path.Combine(src.Path, "Show");
    }

    [Fact]
    public async Task Pause_all_stops_every_target_and_resume_finishes()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        var ta = engine.AddTarget(a.Path);
        engine.Pause();
        var tb = engine.AddTarget(b.Path, new TargetConfig { Read = Read.Isolated() });   // llega en pausa

        var job = engine.Copy([show], [ta, tb]);
        await job.WhenPlanned.WaitAsync(Timeout, Ct);
        await Task.Delay(300, Ct);
        var snap = engine.GetSnapshot();
        Assert.True(snap.IsPaused);
        Assert.All(snap.Targets, t => { Assert.True(t.IsPaused); Assert.Equal(0, t.FilesDone); });
        Assert.False(job.Completion.IsCompleted);

        engine.Resume();
        var result = await job.Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(8, result.Completed);
        Assert.False(engine.GetSnapshot().IsPaused);
    }

    [Fact]
    public async Task A_target_paused_by_itself_stays_paused_after_resume_all()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        tb.Pause();
        engine.Pause();
        tb.Resume();   // con la pausa general sigue esperando
        Assert.True(tb.IsPaused);
        tb.Pause();

        var job = engine.Copy([show], [ta, tb]);
        engine.Resume();
        var limit = DateTime.UtcNow + Timeout;
        while (engine.GetSnapshot().Targets.Single(t => t.Id == ta.Id).FilesDone < 4)
        {
            Assert.True(DateTime.UtcNow < limit, "El destino no pausado no terminó.");
            await Task.Delay(20, Ct);
        }
        Assert.True(tb.IsPaused);
        Assert.Equal(0, engine.GetSnapshot().Targets.Single(t => t.Id == tb.Id).FilesDone);

        tb.Resume();
        Assert.Equal(8, (await job.Completion.WaitAsync(Timeout, Ct)).Completed);
    }

    [Fact]
    public async Task Clone_gives_others_the_same_files_in_the_same_place()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        await engine.Copy([show], [ta], new CopyOptions { Structure = Structure.Preserve }).Completion.WaitAsync(Timeout, Ct);

        // B usaría otra estructura, pero el clon respeta las rutas de A.
        var result = await engine.Clone(ta, [tb], new CopyOptions { Structure = Structure.OnlyFiles }).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(4, result.Completed);
        Assertions.SameTree(a.Path, b.Path);
    }

    [Fact]
    public async Task Clone_includes_what_is_still_queued_and_not_what_was_cancelled()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        ta.Pause();   // todo queda en cola en A
        var job = engine.Copy([show], [ta]);
        await job.WhenPlanned.WaitAsync(Timeout, Ct);
        job.CancelFile(job.GetTransfers().Single(t => t.SourcePath.EndsWith("e0.bin")).Id);

        var result = await engine.Clone(ta, [tb]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(3, result.Completed);
        Assert.False(File.Exists(Path.Combine(b.Path, "Show", "s1", "e0.bin")));
        Assert.True(File.Exists(Path.Combine(b.Path, "Show", "s1", "e3.bin")));
    }

    [Fact]
    public async Task Clone_reads_only_from_the_original()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        await engine.Copy([show], [ta]).Completion.WaitAsync(Timeout, Ct);
        File.Delete(Path.Combine(show, "s1", "e1.bin"));   // el original ya no está (la copia en A sí)

        var result = await engine.Clone(ta, [tb]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(3, result.Completed);
        Assert.Equal(1, result.Failed);
        Assert.False(File.Exists(Path.Combine(b.Path, "Show", "s1", "e1.bin")));
        await log.WaitForAsync(e => e is ItemFailed { Path: var p } && p.EndsWith("e1.bin"));
    }

    [Fact]
    public async Task Clone_refuses_the_source_as_a_target_and_sync_modes()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        await engine.Copy([show], [ta]).Completion.WaitAsync(Timeout, Ct);

        Assert.Throws<ArgumentException>(() => engine.Clone(ta, [ta, tb]));
        Assert.Throws<ArgumentException>(() => engine.Clone(ta, [tb], new CopyOptions { Mode = CopyMode.Mirror }));
        Assert.Throws<InvalidOperationException>(() => engine.Clone(tb, [ta]));   // B no tiene nada
    }
}
