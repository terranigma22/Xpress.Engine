namespace Xpress.Copy.Tests;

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

        await log.WaitForAsync(e => e is FileCompleted { Repeat: true }, Timeout);
        var completed = log.Of<FileCompleted>().ToList();
        Assert.Equal(2, completed.Count(c => !c.Repeat));       // lo que se cobra
        Assert.Equal(2, completed.Count(c => c.Repeat));
    }

    [Fact]
    public async Task A_changed_source_is_new_content_and_counts()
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

        var t = engine.GetSnapshot().Targets.Single();
        Assert.Equal(2, t.FilesDone);
        Assert.Equal(0, t.FilesRecopied);
        var d = Assert.Single(target.GetDelivered());
        Assert.Equal(600_000, d.Length);
        Assert.Equal(1, d.Copies);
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
}
