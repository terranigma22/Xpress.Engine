namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Quitar tirando (Ctrl al soltar en la app): con lo mismo que se tiraría, se quita de cada destino lo
/// que esa tirada dejó allí, solo si es el mismo fichero. Lo distinto y lo ajeno se queda.
/// </summary>
public sealed class RemoveDroppedTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Show(TempDir src)
    {
        src.File("Show/T1/e1.bin", 300_000, seed: 1);
        src.File("Show/T1/e2.bin", 200_000, seed: 2);
        src.File("Show/e3.bin", 100_000, seed: 3);
        return Path.Combine(src.Path, "Show");
    }

    [Fact]
    public async Task Throwing_to_remove_takes_away_what_was_copied_and_its_empty_folders()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);

        var plan = Assert.Single(engine.PlanRemoval([show], [target], new CopyOptions()));
        Assert.Null(plan.Refused);
        Assert.Equal(3, plan.Remove.Count);
        Assert.Equal(600_000, plan.RemoveBytes);
        Assert.Empty(plan.Different);
        Assert.Equal(0, plan.Missing);
        Assert.Equal([Path.Combine("Show", "T1"), "Show"], plan.Folders);

        var result = target.RemoveDropped(plan);

        Assert.Equal((3, 600_000L), (result.Files, result.Bytes));
        Assert.Empty(result.Failed);
        Assert.Empty(Directory.EnumerateFileSystemEntries(dst.Path));
        // Los contadores dicen lo que hay en el dispositivo: nada.
        var stats = engine.GetSnapshot().Targets.Single();
        Assert.Equal((0, 0L), (stats.FilesDone, stats.BytesDone));
        Assert.Equal((0, 0L), (stats.FilesTotal, stats.BytesTotal));
        Assert.Empty(target.GetDelivered());
    }

    [Fact]
    public async Task A_different_file_with_the_same_name_stays()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        // En el dispositivo, e3 es ahora otro fichero (otro tamaño).
        var e3 = Path.Combine(dst.Path, "Show", "e3.bin");
        File.WriteAllBytes(e3, new byte[1234]);

        var plan = Assert.Single(engine.PlanRemoval([show], [target], new CopyOptions()));
        var different = Assert.Single(plan.Different);
        Assert.Equal((Path.Combine("Show", "e3.bin"), 1234L), (different.Path, different.Length));
        Assert.Equal(2, plan.Remove.Count);

        target.RemoveDropped(plan);

        Assert.True(File.Exists(e3));                                    // lo distinto se queda
        Assert.Equal(1234, new FileInfo(e3).Length);
        Assert.False(Directory.Exists(Path.Combine(dst.Path, "Show", "T1")));   // T1 quedó vacía: fuera
        Assert.True(Directory.Exists(Path.Combine(dst.Path, "Show")));          // Show tiene e3: se queda
    }

    [Fact]
    public async Task A_folder_with_something_else_stays_but_hidden_system_files_do_not_keep_it()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        dst.File("Show/mio.txt", 10, seed: 9);           // algo del usuario que no se tiró
        dst.File("Show/T1/.DS_Store", 10, seed: 8);      // lo que deja el Finder al mirar la carpeta

        var plan = Assert.Single(engine.PlanRemoval([show], [target], new CopyOptions()));
        target.RemoveDropped(plan);

        Assert.False(Directory.Exists(Path.Combine(dst.Path, "Show", "T1")));
        Assert.Equal(["mio.txt"], Directory.EnumerateFileSystemEntries(Path.Combine(dst.Path, "Show")).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Paths_follow_the_same_structure_as_the_copy()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src);
        dst.File("Docs/mia.txt", 10, seed: 7);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        var custom = new CopyOptions { Structure = Structure.Custom("Xpress_Copy") };
        var inside = new CopyOptions { Structure = Structure.Inside("Docs") };
        await engine.Copy([show], [target], custom).Completion.WaitAsync(Timeout, Ct);
        await engine.Copy([show], [target], inside).Completion.WaitAsync(Timeout, Ct);

        // Quitar con la estructura de dentro de Docs: lo de Xpress_Copy no se toca, y Docs (donde se
        // soltó) se queda con lo suyo.
        var plan = Assert.Single(engine.PlanRemoval([show], [target], inside));
        Assert.All(plan.Remove, f => Assert.StartsWith("Docs", f.Path));
        Assert.DoesNotContain("Docs", plan.Folders);
        target.RemoveDropped(plan);
        Assert.Equal(["mia.txt"], Directory.EnumerateFileSystemEntries(Path.Combine(dst.Path, "Docs")).Select(Path.GetFileName));
        Assertions.SameTree(show, Path.Combine(dst.Path, "Xpress_Copy", "Show"));

        // Con la carpeta personalizada: se va todo, también Xpress_Copy, que la creó la tirada.
        target.RemoveDropped(Assert.Single(engine.PlanRemoval([show], [target], custom)));
        Assert.False(Directory.Exists(Path.Combine(dst.Path, "Xpress_Copy")));
        Assert.True(File.Exists(Path.Combine(dst.Path, "Docs", "mia.txt")));
    }

    [Fact]
    public async Task While_something_there_is_being_copied_nothing_is_removed()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);

        // Se vuelve a tirar sin saltar los idénticos, con el destino en pausa: todo espera turno.
        target.Pause();
        var job = engine.Copy([show], [target], new CopyOptions { SkipIdentical = false });
        await job.WhenPlanned.WaitAsync(Timeout, Ct);

        var plan = Assert.Single(engine.PlanRemoval([show], [target], new CopyOptions()));
        var refused = Assert.Throws<InvalidOperationException>(() => target.RemoveDropped(plan));
        Assert.Contains("cancel it first", refused.Message);   // por defecto, en inglés
        Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));      // no se quitó nada

        target.Resume();
        await job.Completion.WaitAsync(Timeout, Ct);
    }

    [Fact]
    public async Task A_folder_where_something_waits_its_turn_stays()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);

        // Llega un capítulo nuevo y se tira con el destino en pausa: espera turno dentro de T1.
        src.File("Show/T1/e4.bin", 50_000, seed: 4);
        target.Pause();
        var job = engine.Copy([show], [target]);
        await job.WhenPlanned.WaitAsync(Timeout, Ct);

        var plan = Assert.Single(engine.PlanRemoval([show], [target], new CopyOptions()));
        Assert.Equal((3, 1), (plan.Remove.Count, plan.Missing));
        target.RemoveDropped(plan);
        Assert.True(Directory.Exists(Path.Combine(dst.Path, "Show", "T1")));

        target.Resume();
        await job.Completion.WaitAsync(Timeout, Ct);
        Assert.True(File.Exists(Path.Combine(dst.Path, "Show", "T1", "e4.bin")));
    }

    [Fact]
    public async Task Throwing_again_after_removing_copies_it_again_as_a_recopy()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        target.RemoveDropped(Assert.Single(engine.PlanRemoval([show], [target], new CopyOptions())));

        var again = await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(3, again.Completed);
        Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));
        var stats = engine.GetSnapshot().Targets.Single();
        Assert.Equal((3, 600_000L), (stats.FilesDone, stats.BytesDone));
        Assert.Equal((3, 600_000L), (stats.FilesTotal, stats.BytesTotal));
        Assert.Equal(3, stats.FilesRecopied);   // una ruta nunca se cobra dos veces en la sesión
    }

    [Fact]
    public async Task A_disconnected_target_is_refused_in_the_plan()
    {
        using var src = new TempDir("src");
        var show = Show(src);
        using var dst = new TempDir("dst");
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        Directory.Delete(dst.Path, recursive: true);   // el dispositivo ya no está

        var plan = Assert.Single(engine.PlanRemoval([show], [target], new CopyOptions()));
        Assert.NotNull(plan.Refused);
        Assert.Empty(plan.Remove);
        Assert.Throws<InvalidOperationException>(() => target.RemoveDropped(plan));
    }
}
