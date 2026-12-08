namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// El explorador en un destino que no es una carpeta de este equipo (un disco de otro equipo): todo
/// pasa por el <see cref="ITargetBrowser"/> del driver, con el mismo estado de cada fichero y los
/// mismos contadores que en un disco local.
/// </summary>
public sealed class BrowserDriverTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Una carpeta de verdad detrás de una raíz que no existe, sin <c>FileSystem</c>: como un disco de otro equipo.</summary>
    private sealed class RemoteLike(string folder) : ITargetDriver, ITargetBrowser
    {
        private readonly FileSystemTargetDriver _disk = new(folder);

        public string Root { get; } = Path.Combine(Path.GetTempPath(), "xpress-remote-like-" + Guid.NewGuid().ToString("N")[..8]);
        public int Lists;

        public TargetDriverCapabilities Capabilities { get; } = new()
        {
            WritesInChunks = true, WritesAtOffset = false, Renames = true, SetsDate = true, Unbuffered = false, FileSystem = false,
        };
        public bool RootExists() => _disk.RootExists();
        public bool Responds() => _disk.Responds();
        public long? FreeSpace() => _disk.FreeSpace();
        public IReadOnlyList<TargetFileStat?> Stat(IReadOnlyList<string> paths) => _disk.Stat(paths);
        public ITargetPart OpenPart(TargetPartRequest request, Action<string>? abandoned = null) => _disk.OpenPart(request with { WriteMode = WriteMode.Buffered }, abandoned);
        public bool DeletePart(string path) => _disk.DeletePart(path);
        public Guid? ReadMarker() => _disk.ReadMarker();
        public void WriteMarker(Guid sessionId) => _disk.WriteMarker(sessionId);
        public void DeleteMarker() => _disk.DeleteMarker();

        public IReadOnlyList<TargetEntry>? List(string folder, bool recursive = false, bool hidden = false)
        {
            Interlocked.Increment(ref Lists);
            return _disk.List(folder, recursive, hidden);
        }
        public TargetEntry? Entry(string path) => _disk.Entry(path);
        public (long Free, long Total)? Space() => _disk.Space();
        public void CreateFolder(string path) => _disk.CreateFolder(path);
        public void Move(string from, string to) => _disk.Move(from, to);
        public void Delete(string path) => _disk.Delete(path);
    }

    [Fact]
    public async Task The_explorer_works_through_the_driver_with_the_same_states_and_counters()
    {
        using var src = new TempDir("src");
        using var disk = new TempDir("disk");
        for (var i = 0; i < 3; i++) src.File($"Show/e{i}.bin", 50_000, seed: i);
        var show = Path.Combine(src.Path, "Show");
        var remote = new RemoteLike(disk.Path);

        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(remote);
        var options = new CopyOptions { Structure = Structure.KeepFolder };
        await engine.Copy([show], [target], options).Completion.WaitAsync(Timeout, Ct);
        Assert.False(Directory.Exists(remote.Root));   // nunca se abre la raíz por su cuenta

        // Mirar: la carpeta y sus ficheros entregados, del driver.
        var root = target.Browse();
        var folder = Assert.Single(root.Entries);
        Assert.True(folder.IsFolder);
        Assert.Equal("Show", folder.Name);
        Assert.True(root.Free > 0 && root.Total > 0);
        var files = target.Browse("Show").Entries;
        Assert.Equal(["e0.bin", "e1.bin", "e2.bin"], files.Select(e => e.Name));
        Assert.All(files, e => Assert.Equal((EntryState.Delivered, 50_000L), (e.State, e.Length)));
        Assert.True(remote.Lists > 0);
        Assert.Throws<ArgumentException>(() => target.Browse(".."));
        Assert.Throws<InvalidOperationException>(() => target.Delete([""]));

        // Buscar, carpeta nueva y renombrar.
        Assert.Equal(Path.Combine("Show", "e2.bin"), Assert.Single(target.Search("E2", "", 10, Ct).Entries).Path);
        Assert.Equal("Nueva", target.CreateFolder("", "Nueva"));
        Assert.True(Directory.Exists(Path.Combine(disk.Path, "Nueva")));
        Assert.Throws<IOException>(() => target.CreateFolder("", "Nueva"));
        Assert.Equal(Path.Combine("Show", "uno.bin"), target.Rename(Path.Combine("Show", "e0.bin"), "uno.bin"));
        Assert.True(File.Exists(Path.Combine(disk.Path, "Show", "uno.bin")));
        Assert.Contains(target.Browse("Show").Entries, e => e is { Name: "uno.bin", State: EntryState.Delivered });

        // Borrar: lo borrado deja de contar.
        var result = target.Delete([Path.Combine("Show", "e1.bin"), "Nueva"]);
        Assert.Equal((1, 50_000L), (result.Files, result.Bytes));
        Assert.Empty(result.Failed);
        Assert.False(File.Exists(Path.Combine(disk.Path, "Show", "e1.bin")));
        Assert.False(Directory.Exists(Path.Combine(disk.Path, "Nueva")));
        var stats = engine.GetSnapshot().Targets.Single();
        Assert.Equal((2, 100_000L), (stats.FilesDone, stats.BytesDone));
        await log.WaitForAsync(e => e is FileDeleted { Path: var p } && p.EndsWith("e1.bin"));

        // Una carpeta entera, también lo oculto de dentro.
        File.WriteAllText(Path.Combine(disk.Path, "Show", ".oculto"), "x");
        var all = target.Delete(["Show"]);
        Assert.Empty(all.Failed);
        Assert.False(Directory.Exists(Path.Combine(disk.Path, "Show")));
        Assert.Equal(0, engine.GetSnapshot().Targets.Single().FilesDone);
    }

    [Fact]
    public async Task A_driver_that_cannot_browse_is_refused_clearly()
    {
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(new FakeMtpDriver());
        Assert.Throws<NotSupportedException>(() => target.Browse());
    }
}
