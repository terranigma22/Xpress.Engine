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
    public async Task The_work_list_shows_queued_and_done_files_and_drops_the_cancelled()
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
        // Cancelar saca el fichero de la lista.
        Assert.DoesNotContain(after, w => w.Path == Path.Combine("Show", "e1.bin"));
        Assert.DoesNotContain(after, w => w.State == WorkState.Cancelled);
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

        // Los dos cuentan como cancelados en la sesión, y ninguno queda en la lista.
        Assert.Equal(new JobResult(2, 0, 0, 2), await job.Completion.WaitAsync(Timeout, Ct));
        var after = target.GetWork();
        Assert.DoesNotContain(after, w => w.Id == cancelled.Id);
        Assert.DoesNotContain(after, w => w.Path.EndsWith("e1.bin", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(dst.Path, "Show", "e1.bin")));
        // En lo que se ve de la tirada solo cuenta como cancelado el cancelado a mano.
        Assert.Equal(1, engine.GetSnapshot().Targets.Single().FilesCancelledRecent);

        // Lo cancelado ya no está; lo entregado no se quita (se borra del dispositivo).
        var done = after.First(w => w.State == WorkState.Done);
        Assert.Equal(0, target.RemoveFromWork([cancelled.Id, done.Id]));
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

    [Fact]
    public async Task The_work_list_keeps_the_enqueue_order_whatever_the_state()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        // Dos tiradas de dos carpetas: la lista es la de encolado, sin agrupar por estado ni por origen.
        for (var i = 0; i < 4; i++) src.File($"B/b{i}.bin", 50_000, seed: i + 1);
        for (var i = 0; i < 4; i++) src.File($"A/a{i}.bin", 50_000, seed: i + 11);
        var io = new FakeEngineIo { BeforeWrite = (_, _) => Task.Delay(5, Ct) };
        await using var engine = CopyEngine.Create(null, new EngineServices { Io = io });
        var target = engine.AddTarget(dst.Path);
        engine.Pause();
        var options = new CopyOptions { Structure = Structure.KeepFolder };
        var first = engine.Copy([Path.Combine(src.Path, "B")], [target], options);
        await WaitUntilAsync(() => target.GetWork().Count == 4, "la primera tirada en cola");
        var second = engine.Copy([Path.Combine(src.Path, "A")], [target], options);
        await WaitUntilAsync(() => target.GetWork().Count == 8, "las dos tiradas en cola");

        List<string> Order() => [.. target.GetWork().Select(w => w.Path)];
        var expected = Order();
        Assert.Equal([.. Enumerable.Range(0, 4).Select(i => Path.Combine("B", $"b{i}.bin")),
            .. Enumerable.Range(0, 4).Select(i => Path.Combine("A", $"a{i}.bin"))], expected);

        // A mitad de la copia (unos copiados, uno copiándose, otros en cola) el orden no se mueve.
        engine.Resume();
        var all = Task.WhenAll(first.Completion, second.Completion);
        var mixed = 0;
        while (!all.IsCompleted)
        {
            var work = target.GetWork();
            Assert.Equal(expected, work.Select(w => w.Path));
            if (work.Select(w => w.State).Distinct().Count() > 1) mixed++;
            await Task.Delay(2, Ct);
        }
        await all.WaitAsync(Timeout, Ct);
        Assert.True(mixed > 0, "la lista se leyó con estados mezclados");
        Assert.Equal(expected, Order());
        Assert.All(target.GetWork(), w => Assert.Equal(WorkState.Done, w.State));
    }

    [Fact]
    public async Task A_file_moved_by_hand_keeps_its_new_place_after_it_is_copied()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src, 5);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        engine.Pause();
        var job = engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder });
        await WaitUntilAsync(() => target.GetWork().Count(w => w.State == WorkState.Queued) == 5, "cinco en cola");

        var moved = target.GetWork().Single(w => w.Path.EndsWith("e3.bin", StringComparison.Ordinal));
        Assert.True(target.CopyFirst(moved.Id));
        string[] expected = ["e3.bin", "e0.bin", "e1.bin", "e2.bin", "e4.bin"];
        Assert.Equal(expected, target.GetWork().Select(w => Path.GetFileName(w.Path)));

        engine.Resume();
        Assert.Equal(new JobResult(5, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        // Copiado, sigue donde lo puso el usuario, en cada lectura.
        for (var i = 0; i < 3; i++)
            Assert.Equal(expected, target.GetWork().Select(w => Path.GetFileName(w.Path)));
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

    [Fact]
    public async Task Cancelling_the_copy_and_throwing_it_again_lists_each_file_once()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src, 3);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        engine.Pause();
        var first = engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder });
        await WaitUntilAsync(() => target.GetWork().Count(w => w.State == WorkState.Queued) == 3, "tres en cola");

        // Se cancela la copia entera: la lista se queda vacía.
        target.Cancel();
        await first.Completion.WaitAsync(Timeout, Ct);
        Assert.Empty(target.GetWork());
        Assert.Equal(0, target.WorkCount);

        // Se vuelve a tirar y se copia: cada fichero sale una vez, sin filas fantasma.
        engine.Resume();
        await engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder }).Completion.WaitAsync(Timeout, Ct);
        var work = target.GetWork();
        Assert.Equal(3, work.Count);
        Assert.All(work, w => Assert.Equal(WorkState.Done, w.State));
        Assert.Equal(3, work.Select(w => w.Path).Distinct().Count());
        Assert.Equal(work.Count, target.WorkCount);
    }

    [Fact]
    public async Task A_failed_file_that_is_copied_later_leaves_the_failed_list()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src, 2);
        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(null, new EngineServices { Io = io });
        var target = engine.AddTarget(dst.Path);

        // Un error definitivo en cada escritura: los dos fallan.
        var diskFull = OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28;   // ERROR_DISK_FULL / ENOSPC
        io.BeforeWrite = (_, _) => throw new IOException("Disco lleno.", diskFull);
        await engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder }).Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(2, target.GetWork().Count(w => w.State == WorkState.Failed));

        // Se vuelven a tirar sin error: salen como copiados, no como copiados y fallidos a la vez.
        io.BeforeWrite = null;
        await engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder }).Completion.WaitAsync(Timeout, Ct);
        var work = target.GetWork();
        Assert.Equal(2, work.Count);
        Assert.All(work, w => Assert.Equal(WorkState.Done, w.State));
        Assert.Equal(work.Count, target.WorkCount);
    }
}
