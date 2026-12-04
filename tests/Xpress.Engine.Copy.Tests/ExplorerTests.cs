namespace Xpress.Engine.Copy.Tests;

/// <summary>Explorar un destino: estados de cada fichero y las operaciones del explorador.</summary>
public sealed class ExplorerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Show(TempDir src)
    {
        src.File("Show/e1.bin", 50_000, seed: 1);
        src.File("Show/e2.bin", 50_000, seed: 2);
        src.File("Show/e10.bin", 50_000, seed: 3);
        return Path.Combine(src.Path, "Show");
    }

    [Fact]
    public async Task Browse_shows_delivered_files_and_untouched_ones_in_natural_order()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src);
        dst.File("Show/viejo.bin", 1_000, seed: 9);
        dst.File("Otra/x.bin", 1_000, seed: 8);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder }).Completion.WaitAsync(Timeout, Ct);

        var root = target.Browse();
        Assert.Equal("", root.Folder);
        Assert.Equal(["Otra", "Show"], root.Entries.Select(e => e.Name));
        Assert.All(root.Entries, e => Assert.True(e.IsFolder));
        Assert.True(root.Free > 0);

        var folder = target.Browse("Show");
        Assert.Equal(["e1.bin", "e2.bin", "e10.bin", "viejo.bin"], folder.Entries.Select(e => e.Name));
        Assert.All(folder.Entries.Take(3), e => Assert.Equal(EntryState.Delivered, e.State));
        Assert.Equal(EntryState.None, folder.Entries[3].State);
        Assert.Equal(Path.Combine("Show", "e1.bin"), folder.Entries[0].Path);
    }

    [Fact]
    public async Task Queued_files_show_before_they_exist_and_their_folder_counts_them()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        target.Pause();
        var job = engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder });
        await job.WhenPlanned.WaitAsync(Timeout, Ct);

        var root = target.Browse();
        var folder = Assert.Single(root.Entries);
        Assert.Equal("Show", folder.Name);
        Assert.Equal(3, folder.Pending);
        Assert.All(target.Browse("Show").Entries, e => Assert.Equal(EntryState.Queued, e.State));

        // Lo que espera turno no se borra ni se renombra.
        var refused = Assert.Throws<InvalidOperationException>(() => target.Delete(["Show"]));
        Assert.Contains("cancélalo", refused.Message);
        Assert.Throws<InvalidOperationException>(() => target.Rename("Show", "Otro"));

        target.Resume();
        await job.Completion.WaitAsync(Timeout, Ct);
        Assert.All(target.Browse("Show").Entries, e => Assert.Equal(EntryState.Delivered, e.State));
    }

    [Fact]
    public async Task An_orphan_partial_is_listed_as_partial()
    {
        using var dst = new TempDir("dst");
        dst.File("a.mkv.xpart", 1_000, seed: 1);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);

        var entry = Assert.Single(target.Browse().Entries);
        Assert.Equal(EntryState.Partial, entry.State);
    }

    [Fact]
    public async Task Paths_outside_the_device_and_the_root_are_refused()
    {
        using var dst = new TempDir("dst");
        dst.File("a.bin", 1_000);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);

        Assert.Throws<ArgumentException>(() => target.Browse(".."));
        Assert.Throws<ArgumentException>(() => target.Browse(Path.GetTempPath()));
        Assert.Throws<ArgumentException>(() => target.Delete([Path.Combine("..", "x")]));
        Assert.Throws<InvalidOperationException>(() => target.Delete([""]));
        Assert.Throws<InvalidOperationException>(() => target.Rename("", "x"));
        Assert.Throws<ArgumentException>(() => target.CreateFolder("", "a/b"));
        Assert.Throws<ArgumentException>(() => target.Rename("a.bin", ".."));
        Assert.True(File.Exists(Path.Combine(dst.Path, "a.bin")));
    }

    [Fact]
    public async Task Deleting_forgets_the_delivery_so_a_new_drop_copies_again()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(dst.Path);
        var options = new CopyOptions { Structure = Structure.KeepFolder };
        await engine.Copy([show], [target], options).Completion.WaitAsync(Timeout, Ct);

        var result = target.Delete([Path.Combine("Show", "e1.bin")]);
        Assert.Equal(1, result.Files);
        Assert.Equal(50_000, result.Bytes);
        Assert.Empty(result.Failed);
        Assert.Equal(2, target.GetDelivered().Count);
        await log.WaitForAsync(e => e is FileDeleted { Path: var p } && p.EndsWith("e1.bin"));

        var again = await engine.Copy([show], [target], options).Completion.WaitAsync(Timeout, Ct);
        Assert.Equal(1, again.Completed);
        Assert.True(File.Exists(Path.Combine(dst.Path, "Show", "e1.bin")));

        var folder = target.Delete(["Show"]);
        Assert.Equal(3, folder.Files);
        Assert.False(Directory.Exists(Path.Combine(dst.Path, "Show")));
        Assert.Empty(target.GetDelivered());
    }

    [Fact]
    public async Task Renaming_keeps_the_delivery_under_the_new_path_and_create_folder_works()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder }).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal("Serie", target.Rename("Show", "Serie"));
        Assert.All(target.GetDelivered(), d => Assert.StartsWith("Serie" + Path.DirectorySeparatorChar, d.RelativePath));
        Assert.All(target.Browse("Serie").Entries, e => Assert.Equal(EntryState.Delivered, e.State));

        Assert.Equal(Path.Combine("Serie", "Temporada 1"), target.CreateFolder("Serie", "Temporada 1"));
        Assert.True(Directory.Exists(Path.Combine(dst.Path, "Serie", "Temporada 1")));
        Assert.Throws<IOException>(() => target.CreateFolder("Serie", "Temporada 1"));
        Assert.Throws<IOException>(() => target.Rename(Path.Combine("Serie", "e1.bin"), "e2.bin"));
    }

    [Fact]
    public async Task Dropping_inside_a_folder_puts_a_file_loose_and_a_folder_with_its_content()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        var into = new CopyOptions { Structure = Structure.Inside(Path.Combine("Serie", "T2")) };

        await engine.Copy([Path.Combine(show, "e1.bin"), show], [target], into).Completion.WaitAsync(Timeout, Ct);

        Assert.True(File.Exists(Path.Combine(dst.Path, "Serie", "T2", "e1.bin")));
        Assert.True(File.Exists(Path.Combine(dst.Path, "Serie", "T2", "Show", "e10.bin")));
        Assert.False(Directory.Exists(Path.Combine(dst.Path, "Serie", "T2", "Show", "Show")));
    }

    [Fact]
    public async Task Search_finds_by_words_without_case_or_accents_inside_the_folder()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src);
        dst.File("Películas/Acción/La_Película.Final.mkv", 1_000, seed: 1);
        dst.File("Películas/otra.mkv", 1_000, seed: 2);
        dst.File("Música/película.mp3", 1_000, seed: 3);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder }).Completion.WaitAsync(Timeout, Ct);

        var all = target.Search("PELICULA", cancellationToken: Ct);
        Assert.Equal([Path.Combine("Música", "película.mp3"), "Películas", Path.Combine("Películas", "Acción", "La_Película.Final.mkv")],
            all.Entries.Select(e => e.Path));
        Assert.False(all.Truncated);
        Assert.True(all.Entries[1].IsFolder);

        var words = target.Search("final pelicula", "Películas", cancellationToken: Ct);
        Assert.Equal("La_Película.Final.mkv", Assert.Single(words.Entries).Name);

        var delivered = target.Search("e1", cancellationToken: Ct);
        Assert.Equal(["e1.bin", "e10.bin"], delivered.Entries.Select(e => e.Name));
        Assert.All(delivered.Entries, e => Assert.Equal(EntryState.Delivered, e.State));

        var limited = target.Search("e", limit: 2, cancellationToken: Ct);
        Assert.Equal(2, limited.Entries.Count);
        Assert.True(limited.Truncated);

        Assert.Throws<ArgumentException>(() => target.Search("  ", cancellationToken: Ct));
        Assert.Throws<ArgumentException>(() => target.Search("x", "..", cancellationToken: Ct));
    }

    [Fact]
    public async Task Search_finds_queued_files_that_are_not_on_disk_yet()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Show(src);
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        target.Pause();
        var job = engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder });
        await job.WhenPlanned.WaitAsync(Timeout, Ct);

        var found = target.Search("e2", cancellationToken: Ct);
        var entry = Assert.Single(found.Entries);
        Assert.Equal(Path.Combine("Show", "e2.bin"), entry.Path);
        Assert.Equal(EntryState.Queued, entry.State);

        target.Resume();
        await job.Completion.WaitAsync(Timeout, Ct);
    }
}
