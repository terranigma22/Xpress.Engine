namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Volver a tirar lo mismo a un dispositivo (porque lo borraron allí) se copia, pero no cuenta:
/// las estadísticas y los cobros ven cada fichero una sola vez por destino.
/// </summary>
public sealed class RecopyTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Same_files_thrown_again_after_deleting_them_are_copied_but_not_counted_twice()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 2 * 1024 * 1024, seed: 1);
        src.File("Show/E02.mkv", 700_000, seed: 2);
        var show = Path.Combine(src.Path, "Show");

        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(dst.Path);

        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        var first = engine.GetSnapshot().Targets.Single();

        // El operador borra lo copiado en el dispositivo y vuelve a tirar lo mismo.
        Directory.Delete(Path.Combine(dst.Path, "Show"), recursive: true);
        var again = await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(2, again.Completed);                       // se copió de verdad
        Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));
        var second = engine.GetSnapshot().Targets.Single();
        Assert.Equal(first.FilesDone, second.FilesDone);        // pero no cuenta otra vez
        Assert.Equal(first.FilesTotal, second.FilesTotal);
        Assert.Equal(first.BytesDone, second.BytesDone);
        Assert.Equal(first.BytesTotal, second.BytesTotal);
        Assert.Equal(2, second.FilesRecopied);
        Assert.Equal(100, second.Percent);

        var delivered = target.GetDelivered();
        Assert.Equal(2, delivered.Count);                       // una entrada por fichero, nunca repetida
        Assert.All(delivered, d => Assert.Equal(2, d.Copies));

        // Los eventos llegan por su canal: se espera a tener los dos de la recopia.
        var limit = DateTime.UtcNow + Timeout;
        while (log.Of<FileCompleted>().Count(c => c.Repeat) < 2 && DateTime.UtcNow < limit) await Task.Delay(20, Ct);
        var completed = log.Of<FileCompleted>().ToList();
        Assert.Equal(2, completed.Count(c => !c.Repeat));       // lo que se cobra
        Assert.Equal(2, completed.Count(c => c.Repeat));
    }

    [Fact]
    public async Task Replacing_a_delivered_file_with_other_content_still_counts_once()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var file = src.File("E01.mkv", 500_000, seed: 1);

        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([file], [target]).Completion.WaitAsync(Timeout, Ct);

        src.File("E01.mkv", 600_000, seed: 9);                  // otro contenido con el mismo nombre
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(5));
        await engine.Copy([file], [target]).Completion.WaitAsync(Timeout, Ct);

        // Se reemplaza en el dispositivo, pero es la misma ruta: una sola entrega, un solo cobro.
        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal(1, t.FilesDone);
        Assert.Equal(1, t.FilesRecopied);
        Assert.Equal(600_000, new FileInfo(Path.Combine(dst.Path, "E01.mkv")).Length);
        var d = Assert.Single(target.GetDelivered());
        Assert.Equal(600_000, d.Length);                       // el registro dice cómo es ahora
        Assert.Equal(2, d.Copies);
    }

    // El mismo fichero en dos orígenes distintos (disco A y disco B) es el mismo fichero.
    [Theory]
    [InlineData(1000)]          // mismo tamaño, fecha muy distinta → se reemplaza
    [InlineData(2000)]          // otro tamaño → se reemplaza
    public async Task The_same_file_from_another_origin_is_never_charged_twice(int sizeInB)
    {
        using var a = new TempDir("A");
        using var b = new TempDir("B");
        using var dst = new TempDir("dst");
        var fromA = a.File("E01.mkv", 1000, seed: 1);
        var fromB = b.File("E01.mkv", sizeInB, seed: 2);
        File.SetLastWriteTimeUtc(fromB, File.GetLastWriteTimeUtc(fromA).AddHours(3));

        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([fromA], [target]).Completion.WaitAsync(Timeout, Ct);
        await engine.Copy([fromB], [target]).Completion.WaitAsync(Timeout, Ct);

        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal(1, t.FilesDone);
        Assert.Equal(1, t.FilesRecopied);
        Assert.Equal(1000, t.BytesDone);                        // lo entregado no cambia con el reemplazo
        var d = Assert.Single(target.GetDelivered());
        Assert.Equal(fromB, d.SourcePath);                      // el registro sabe de dónde vino la última copia
        Assert.Equal(2, d.Copies);
        await log.WaitForAsync(e => e is FileCompleted { Repeat: true }, Timeout);
        Assert.Equal(1, log.Of<FileCompleted>().Count(c => !c.Repeat));   // lo que se cobra
    }

    [Fact]
    public async Task The_same_file_from_another_origin_that_is_identical_is_skipped()
    {
        using var a = new TempDir("A");
        using var b = new TempDir("B");
        using var dst = new TempDir("dst");
        var fromA = a.File("E01.mkv", 1000, seed: 1);
        var fromB = b.File("E01.mkv", 1000, seed: 1);
        File.SetLastWriteTimeUtc(fromB, File.GetLastWriteTimeUtc(fromA).AddSeconds(30));   // dentro de ±100 s

        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([fromA], [target]).Completion.WaitAsync(Timeout, Ct);
        var again = await engine.Copy([fromB], [target]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(1, again.Skipped);                         // «ya estaba»: ni se copia ni cuenta
        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal(1, t.FilesDone);
        Assert.Equal(0, t.FilesRecopied);
        Assert.Equal(1, Assert.Single(target.GetDelivered()).Copies);
    }

    [Fact]
    public async Task The_same_file_from_another_origin_while_the_first_is_queued_is_skipped()
    {
        using var a = new TempDir("A");
        using var b = new TempDir("B");
        using var dst = new TempDir("dst");
        var fromA = a.File("E01.mkv", 1000, seed: 1);
        var fromB = b.File("E01.mkv", 2000, seed: 2);

        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        target.Pause();
        var first = engine.Copy([fromA], [target]);
        await first.WhenPlanned.WaitAsync(Timeout, Ct);
        var second = await engine.Copy([fromB], [target]).Completion.WaitAsync(Timeout, Ct);
        target.Resume();
        await first.Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(1, second.Skipped);                        // «ya está en cola hacia este destino»
        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal(1, t.FilesDone);
        Assert.Equal(1, Assert.Single(target.GetDelivered()).Copies);
    }

    [Fact]
    public async Task The_same_files_to_another_device_do_count()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        var file = src.File("E01.mkv", 400_000, seed: 1);

        await using var engine = CopyEngine.Create();
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        await engine.Copy([file], [ta]).Completion.WaitAsync(Timeout, Ct);
        await engine.Copy([file], [tb]).Completion.WaitAsync(Timeout, Ct);

        Assert.All(engine.GetSnapshot().Targets, t => Assert.Equal(1, t.FilesDone));
    }

    [Fact]
    public async Task Throwing_again_lowers_the_visible_progress_and_brings_it_back_to_100()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 1024 * 1024, seed: 1);
        src.File("Show/E02.mkv", 1024 * 1024, seed: 2);
        var show = Path.Combine(src.Path, "Show");

        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        Directory.Delete(Path.Combine(dst.Path, "Show"), recursive: true);

        // En pausa: la recopia queda planificada sin escribir nada, para mirar el progreso con calma.
        target.Pause();
        var job = engine.Copy([show], [target]);
        await job.WhenPlanned.WaitAsync(Timeout, Ct);

        var waiting = engine.GetSnapshot().Targets.Single();
        // Borrados y tirados otra vez: se ve como una copia nueva de esos 2 (0 % y 0 de 2 MB).
        Assert.Equal(0, waiting.Percent, precision: 1);
        Assert.Equal((0L, 2L * 1024 * 1024), (waiting.ProgressDone, waiting.ProgressTotal));
        Assert.Equal(2, waiting.FilesRecopying);
        Assert.Equal(2, waiting.FilesDone);                    // lo entregado no cambia
        Assert.Equal(2 * 1024 * 1024, waiting.BytesTotal);

        target.Resume();
        await job.Completion.WaitAsync(Timeout, Ct);
        var done = engine.GetSnapshot().Targets.Single();
        Assert.Equal(100, done.Percent);
        Assert.Equal(0, done.FilesRecopying);
        Assert.Equal(2, done.FilesDone);
        Assert.Equal(2 * 1024 * 1024, done.BytesDone);
    }

    [Fact]
    public async Task Cancelling_does_not_look_like_everything_was_copied()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var a = src.File("a.bin", 1024 * 1024, seed: 1);
        var b = src.File("b.bin", 1024 * 1024, seed: 2);
        var c = src.File("c.bin", 1024 * 1024, seed: 3);
        var d = src.File("d.bin", 1024 * 1024, seed: 4);

        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([a, b], [target]).Completion.WaitAsync(Timeout, Ct);

        // Se tiran dos más con el destino en pausa y se cancelan sin que se copien.
        target.Pause();
        var job = engine.Copy([c, d], [target]);
        await job.WhenPlanned.WaitAsync(Timeout, Ct);
        target.Cancel();
        await job.Completion.WaitAsync(Timeout, Ct);

        var cancelled = engine.GetSnapshot().Targets.Single();
        Assert.Equal(50, cancelled.Percent, precision: 1);     // no «100 %»: la mitad se canceló
        Assert.Equal(2, cancelled.FilesCancelledRecent);
        Assert.Equal(2, cancelled.FilesCancelled);
        Assert.Equal(2, cancelled.FilesDone);                  // lo entregado no cambia
        Assert.Equal(2, cancelled.FilesTotal);

        // Una tirada nueva: lo cancelado deja de pesar y el progreso vuelve a llegar a 100.
        target.Resume();
        var e = src.File("e.bin", 1024 * 1024, seed: 5);
        await engine.Copy([e], [target]).Completion.WaitAsync(Timeout, Ct);
        var after = engine.GetSnapshot().Targets.Single();
        Assert.Equal(100, after.Percent);
        Assert.Equal(0, after.FilesCancelledRecent);
        Assert.Equal(2, after.FilesCancelled);                 // el histórico de la sesión se mantiene
        Assert.Equal(3, after.FilesDone);
    }
}
