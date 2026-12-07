namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Eliminar diferencias, Espejo y Sincronización: dejar la carpeta de lo tirado en el destino igual
/// que el origen, sin tocar nada fuera de ella.
/// </summary>
public sealed class SyncTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Origen Show con a, b y s1/e1. El destino ya tiene Show con a, cosas de más y otra carpeta.</summary>
    private static (TempDir Src, TempDir Dst, string Show) Setup()
    {
        var src = new TempDir("src");
        var dst = new TempDir("dst");
        src.File("Show/a.bin", 50_000, seed: 1);
        src.File("Show/b.bin", 60_000, seed: 2);
        src.File("Show/s1/e1.bin", 70_000, seed: 3);
        var show = Path.Combine(src.Path, "Show");
        // a.bin ya está igual (misma fecha); lo demás sobra.
        Directory.CreateDirectory(Path.Combine(dst.Path, "Show"));
        File.Copy(Path.Combine(show, "a.bin"), Path.Combine(dst.Path, "Show", "a.bin"));
        dst.File("Show/extra.bin", 10_000, seed: 9);
        dst.File("Show/old/deep/x.bin", 10_000, seed: 8);
        dst.File("Other/keep.bin", 10_000, seed: 7);
        dst.File("root.bin", 10_000, seed: 6);
        return (src, dst, show);
    }

    private static void OutsideUntouched(TempDir dst)
    {
        Assert.True(File.Exists(Path.Combine(dst.Path, "Other", "keep.bin")));
        Assert.True(File.Exists(Path.Combine(dst.Path, "root.bin")));
    }

    [Fact]
    public async Task Differences_deletes_what_is_not_in_the_origin_and_copies_nothing()
    {
        var (src, dst, show) = Setup();
        using var _ = src; using var __ = dst;
        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(dst.Path);

        var result = await engine.Copy([show], [target], new CopyOptions { Mode = CopyMode.Differences })
            .Completion.WaitAsync(Timeout, Ct);

        Assert.True(File.Exists(Path.Combine(dst.Path, "Show", "a.bin")));
        Assert.False(File.Exists(Path.Combine(dst.Path, "Show", "extra.bin")));
        Assert.False(Directory.Exists(Path.Combine(dst.Path, "Show", "old")));   // vacía: se quita
        Assert.False(File.Exists(Path.Combine(dst.Path, "Show", "b.bin")));      // no copia
        OutsideUntouched(dst);
        Assert.Equal(0, result.Failed);
        await log.WaitForAsync(e => e is FileDeleted { Path: var p } && p.EndsWith("x.bin"));
        Assert.Equal(2, log.Of<FileDeleted>().Count());
        Assert.Empty(log.Of<FileStarted>());
        Assert.Equal(2, engine.GetSnapshot().Targets.Single().FilesDeleted);
    }

    [Fact]
    public async Task Mirror_leaves_the_folder_identical_to_the_origin()
    {
        var (src, dst, show) = Setup();
        using var _ = src; using var __ = dst;
        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(dst.Path);

        var result = await engine.Copy([show], [target], new CopyOptions { Mode = CopyMode.Mirror, SkipIdentical = false })
            .Completion.WaitAsync(Timeout, Ct);

        Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));
        OutsideUntouched(dst);
        Assert.Equal(0, result.Failed);
        // a.bin ya estaba igual: no se vuelve a copiar aunque el cliente no pida saltar idénticos.
        Assert.Equal(2, log.Of<FileStarted>().Count());
    }

    [Fact]
    public async Task Sync_moves_a_file_that_is_elsewhere_instead_of_copying_it()
    {
        var (src, dst, show) = Setup();
        using var _ = src; using var __ = dst;
        // e1.bin ya está en el destino, pero en otra carpeta.
        Directory.CreateDirectory(Path.Combine(dst.Path, "Show", "viejo"));
        File.Copy(Path.Combine(show, "s1", "e1.bin"), Path.Combine(dst.Path, "Show", "viejo", "e1.bin"));
        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(dst.Path);

        await engine.Copy([show], [target], new CopyOptions { Mode = CopyMode.Sync }).Completion.WaitAsync(Timeout, Ct);

        Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));
        OutsideUntouched(dst);
        await log.WaitForAsync(e => e is FileMoved);
        var moved = Assert.Single(log.Of<FileMoved>());
        Assert.Equal(Path.Combine("Show", "viejo", "e1.bin"), moved.From);
        Assert.Equal(Path.Combine("Show", "s1", "e1.bin"), moved.To);
        Assert.DoesNotContain(log.Of<FileStarted>(), e => e.Transfer.SourcePath.EndsWith("e1.bin"));
        Assert.Single(log.Of<FileStarted>());   // solo b.bin
    }

    [Fact]
    public async Task The_preview_matches_what_is_done_and_changes_nothing()
    {
        var (src, dst, show) = Setup();
        using var _ = src; using var __ = dst;
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        var options = new CopyOptions { Mode = CopyMode.Mirror };

        var plan = Assert.Single(engine.PlanSync([show], [target], options));

        Assert.Null(plan.Refused);
        Assert.Equal([Path.Combine("Show", "extra.bin"), Path.Combine("Show", "old", "deep", "x.bin")],
            plan.Delete.Select(f => f.Path).Order());
        Assert.Equal(20_000, plan.DeleteBytes);
        Assert.Equal([Path.Combine("Show", "b.bin"), Path.Combine("Show", "s1", "e1.bin")], plan.Copy.Select(f => f.Path).Order());
        Assert.Equal([Path.Combine("Show")], plan.Scopes);
        Assert.True(File.Exists(Path.Combine(dst.Path, "Show", "extra.bin")));   // la vista previa no toca nada
    }

    [Fact]
    public async Task A_scope_that_is_the_device_root_is_refused_and_nothing_is_touched()
    {
        var (src, dst, show) = Setup();
        using var _ = src; using var __ = dst;
        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(dst.Path);
        var options = new CopyOptions { Mode = CopyMode.Mirror, Structure = Structure.OnlyFiles };

        Assert.NotNull(Assert.Single(engine.PlanSync([show], [target], options)).Refused);
        var result = await engine.Copy([show], [target], options).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(1, result.Failed);
        Assert.True(File.Exists(Path.Combine(dst.Path, "Show", "extra.bin")));
        Assert.False(File.Exists(Path.Combine(dst.Path, "b.bin")));   // ese destino no se toca en absoluto
        OutsideUntouched(dst);
        Assert.Empty(log.Of<FileDeleted>());
    }

    [Fact]
    public async Task Engine_files_and_hidden_files_and_loose_files_are_never_deleted()
    {
        var (src, dst, show) = Setup();
        using var _ = src; using var __ = dst;
        dst.File("Show/c.bin.xpart", 1_000, seed: 5);
        dst.File("Show/.oculto", 1_000, seed: 4);
        src.File("suelto.bin", 1_000, seed: 3);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);

        await engine.Copy([show, Path.Combine(src.Path, "suelto.bin")], [target], new CopyOptions { Mode = CopyMode.Mirror })
            .Completion.WaitAsync(Timeout, Ct);

        Assert.True(File.Exists(Path.Combine(dst.Path, "Show", "c.bin.xpart")));
        if (!OperatingSystem.IsWindows()) Assert.True(File.Exists(Path.Combine(dst.Path, "Show", ".oculto")));
        Assert.True(File.Exists(Path.Combine(dst.Path, "suelto.bin")));
        OutsideUntouched(dst);
    }

    [Fact]
    public async Task If_part_of_the_origin_is_missing_nothing_is_deleted()
    {
        var (src, dst, show) = Setup();
        using var _ = src; using var __ = dst;
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);

        var result = await engine.Copy([show, Path.Combine(src.Path, "no-existe")], [target], new CopyOptions { Mode = CopyMode.Mirror })
            .Completion.WaitAsync(Timeout, Ct);

        Assert.True(result.Failed >= 2);
        Assert.True(File.Exists(Path.Combine(dst.Path, "Show", "extra.bin")));
    }

    [Fact]
    public async Task A_file_that_cannot_be_deleted_is_reported_as_a_failure()
    {
        if (OperatingSystem.IsWindows()) return;   // en Unix, sin permiso de escritura en la carpeta no se borra
        var (src, dst, show) = Setup();
        using var _ = src; using var __ = dst;
        var locked = Path.Combine(dst.Path, "Show", "old", "deep");
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            await using var engine = CopyEngine.Create();
            await using var log = await EventLog.StartAsync(engine);
            var target = engine.AddTarget(dst.Path);

            var result = await engine.Copy([show], [target], new CopyOptions { Mode = CopyMode.Mirror })
                .Completion.WaitAsync(Timeout, Ct);

            Assert.Equal(1, result.Failed);
            await log.WaitForAsync(e => e is ItemFailed { Code: ReasonCode.DeleteFailed, Reason: var r } && r.StartsWith("Could not delete"));
            Assert.True(File.Exists(Path.Combine(locked, "x.bin")));
            Assert.False(File.Exists(Path.Combine(dst.Path, "Show", "extra.bin")));   // lo demás sí se hizo
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task Deleted_and_moved_files_go_to_the_day_history()
    {
        var (src, dst, show) = Setup();
        using var _ = src; using var __ = dst;
        using var data = new TempDir("data");
        File.Copy(Path.Combine(show, "s1", "e1.bin"), Path.Combine(dst.Path, "Show", "e1.bin"));
        await using (var engine = CopyEngine.Create(new EngineOptions { HistoryDir = data.Path }))
        {
            var target = engine.AddTarget(dst.Path);
            await engine.Copy([show], [target], new CopyOptions { Mode = CopyMode.Sync }).Completion.WaitAsync(Timeout, Ct);
        }

        var entries = DayHistory.Read(data.Path, DateOnly.FromDateTime(DateTime.Now));
        Assert.Equal(2, entries.Count(e => e.Event == HistoryEvent.Deleted));
        var moved = Assert.Single(entries, e => e.Event == HistoryEvent.Moved);
        Assert.Equal(Path.Combine("Show", "s1", "e1.bin"), moved.Path);
        Assert.Equal(Path.Combine("Show", "e1.bin"), moved.Source);
    }
}
