using System.Collections.Concurrent;

namespace Xpress.Engine.Copy.Tests;

/// <summary>La lista de trabajo de un destino: ver, cancelar un fichero y copiar uno primero.</summary>
public sealed class WorkListTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Show(TempDir src, int files)
    {
        for (var i = 0; i < files; i++) src.File($"Show/e{i}.bin", 100_000, seed: i + 1);
        return Path.Combine(src.Path, "Show");
    }

    [Fact]
    public async Task The_work_list_shows_queued_cancelled_and_done_files()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src, 3);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        engine.Pause();
        var job = engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder });
        await WaitUntilAsync(() => target.GetWork().Count(w => w.State == WorkState.Queued) == 3, "tres en cola");

        var work = target.GetWork();
        Assert.All(work, w => Assert.True(w.Id > 0));
        var cancelled = work.Single(w => w.Path == Path.Combine("Show", "e1.bin"));
        Assert.True(target.CancelFile(cancelled.Id));
        Assert.False(target.CancelFile(cancelled.Id));   // ya no está vivo
        engine.Resume();

        Assert.Equal(new JobResult(2, 0, 0, 1), await job.Completion.WaitAsync(Timeout, Ct));
        var after = target.GetWork();
        Assert.Equal(2, after.Count(w => w.State == WorkState.Done));
        Assert.Equal(Path.Combine("Show", "e1.bin"), after.Single(w => w.State == WorkState.Cancelled).Path);
        Assert.DoesNotContain(after, w => w.State is WorkState.Queued or WorkState.Copying);
        Assert.Equal(after.Count, target.WorkCount);
    }

    [Fact]
    public async Task Removing_from_the_list_cancels_what_waits_and_forgets_it()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src, 4);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        engine.Pause();
        var job = engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder });
        await WaitUntilAsync(() => target.GetWork().Count(w => w.State == WorkState.Queued) == 4, "cuatro en cola");

        var work = target.GetWork();
        var cancelled = work.Single(w => w.Path.EndsWith("e0.bin", StringComparison.Ordinal));
        var removed = work.Single(w => w.Path.EndsWith("e1.bin", StringComparison.Ordinal));
        Assert.True(target.CancelFile(cancelled.Id));
        Assert.Equal(1, target.RemoveFromWork([removed.Id]));
        engine.Resume();

        // Los dos cuentan como cancelados en la sesión, pero en la lista solo queda el cancelado a mano.
        Assert.Equal(new JobResult(2, 0, 0, 2), await job.Completion.WaitAsync(Timeout, Ct));
        var after = target.GetWork();
        Assert.Equal(cancelled.Id, after.Single(w => w.State == WorkState.Cancelled).Id);
        Assert.DoesNotContain(after, w => w.Path.EndsWith("e1.bin", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(dst.Path, "Show", "e1.bin")));
        // En lo que se ve de la tirada solo cuenta como cancelado el cancelado a mano.
        Assert.Equal(1, engine.GetSnapshot().Targets.Single().FilesCancelledRecent);

        // Lo cancelado también se quita; lo entregado no (se borra del dispositivo).
        var done = after.First(w => w.State == WorkState.Done);
        Assert.Equal(1, target.RemoveFromWork([cancelled.Id, done.Id]));
        Assert.Equal(2, target.GetWork().Count);
        Assert.Equal(2, target.WorkCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_first_jumps_the_queue_in_shared_and_isolated_targets(bool isolated)
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src, 6);
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(null, new EngineServices { Io = io });
        var started = new ConcurrentQueue<string>();
        io.OnStarted = t => started.Enqueue(Path.GetFileName(t.DestinationPath));
        var target = engine.AddTarget(dst.Path, isolated ? new TargetConfig { Read = Read.Isolated() } : null);
        engine.Pause();
        var job = engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder });
        await WaitUntilAsync(() => target.GetWork().Count(w => w.State == WorkState.Queued) == 6, "seis en cola");

        var work = target.GetWork();
        var last = work.Single(w => w.Path.EndsWith("e5.bin", StringComparison.Ordinal));
        var fourth = work.Single(w => w.Path.EndsWith("e3.bin", StringComparison.Ordinal));
        Assert.True(target.CopyFirst(last.Id));
        Assert.True(target.CopyFirst(fourth.Id));
        // La lista ya enseña el orden nuevo: lo pedido primero, en el orden en que se pidió.
        var queued = target.GetWork().Where(w => w.State == WorkState.Queued).ToList();
        Assert.Equal(["e5.bin", "e3.bin"], queued.Take(2).Select(w => Path.GetFileName(w.Path)));
        Assert.True(queued[0].First);
        engine.Resume();

        Assert.Equal(new JobResult(6, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assert.Equal(["e5.bin", "e3.bin"], started.Take(2));
        Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));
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
