using System.Collections.Concurrent;

namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Piezas enchufables (<see cref="EngineServices"/>): el engine usa las del cliente cuando se dan,
/// y las de serie cuando no.
/// </summary>
public sealed class ExtensibilityTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FixedClock(DateTime utcNow) : IClock
    {
        public DateTime UtcNow { get; } = utcNow;
    }

    [Fact]
    public async Task A_client_clock_dates_the_deliveries()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 1000, seed: 1);
        var at = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        await using var engine = CopyEngine.Create(null, new EngineServices { Clock = new FixedClock(at) });
        var result = await engine.Copy(Path.Combine(src.Path, "Show"), [dst.Path]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(1, result.Completed);
        var delivered = Assert.Single(Assert.Single(engine.Targets).GetDelivered());
        Assert.Equal(at, delivered.FirstCopiedUtc);
        Assert.Equal(at, delivered.LastCopiedUtc);
    }

    [Fact]
    public async Task Without_services_the_system_clock_is_used()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 1000, seed: 1);
        var before = DateTime.UtcNow;

        await using var engine = CopyEngine.Create();
        await engine.Copy(Path.Combine(src.Path, "Show"), [dst.Path]).Completion.WaitAsync(Timeout, Ct);

        var delivered = Assert.Single(Assert.Single(engine.Targets).GetDelivered());
        Assert.InRange(delivered.FirstCopiedUtc, before, DateTime.UtcNow);
    }

    private sealed class RecordingVolumes : IVolumeResolver, IVolumeMap
    {
        public System.Collections.Concurrent.ConcurrentBag<string> Asked { get; } = [];

        public IVolumeMap Snapshot() => this;

        public string VolumeOf(string fullPath)
        {
            Asked.Add(fullPath);
            return "VOL";
        }
    }

    [Fact]
    public async Task A_client_volume_resolver_decides_the_source_volumes()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 1000, seed: 1);
        src.File("Show/E02.mkv", 1000, seed: 2);
        var volumes = new RecordingVolumes();

        await using var engine = CopyEngine.Create(null, new EngineServices { VolumeResolver = volumes });
        var result = await engine.Copy(Path.Combine(src.Path, "Show"), [dst.Path]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(2, result.Completed);
        // El volumen se pide para lo tirado (la carpeta), no fichero a fichero.
        Assert.Contains(volumes.Asked, p => p.EndsWith("Show", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_client_device_probe_decides_when_a_target_is_gone_and_back()
    {
        using var root = new TempDir("dev");
        var probe = new FakeDeviceProbe();
        var gone = false;

        await using var engine = CopyEngine.Create(null, new EngineServices { DeviceProbe = probe });
        var target = engine.AddTarget(root.Path);
        probe.Unplug(target, () => Volatile.Read(ref gone));

        Volatile.Write(ref gone, true);
        await WaitUntilAsync(() => !target.IsConnected, "la sonda del cliente lo desconecta");
        Assert.True(Directory.Exists(root.Path), "la carpeta sigue: lo decidió la sonda");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var limit = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!condition())
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException($"No se cumplió: {what}");
            await Task.Delay(20, Ct);
        }
    }

    private sealed class OnlyMkv : IFileFilter
    {
        public bool IncludeFolder(string fullPath, FileAttributes attributes) => true;

        public bool IncludeFile(string fullPath, FileAttributes attributes, long length) =>
            fullPath.EndsWith(".mkv", StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_client_file_filter_decides_what_a_folder_brings()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 1000, seed: 1);
        src.File("Show/notas.txt", 1000, seed: 2);
        src.File("Show/.oculto.mkv", 1000, seed: 3);   // el de serie lo saltaría; este no

        await using var engine = CopyEngine.Create(null, new EngineServices { FileFilter = new OnlyMkv() });
        var result = await engine.Copy(Path.Combine(src.Path, "Show"), [dst.Path]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(2, result.Completed);
        Assert.True(File.Exists(Path.Combine(dst.Path, "Show", "E01.mkv")));
        Assert.True(File.Exists(Path.Combine(dst.Path, "Show", ".oculto.mkv")));
        Assert.False(File.Exists(Path.Combine(dst.Path, "Show", "notas.txt")));
    }

    [Fact]
    public async Task The_default_filter_skips_hidden_files_and_folders()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 1000, seed: 1);
        src.File("Show/.DS_Store", 100, seed: 2);
        src.File("Show/.cache/x.bin", 100, seed: 3);
        // En macOS y Linux lo que empieza por «.» ya es oculto; en Windows hay que marcarlo.
        File.SetAttributes(Path.Combine(src.Path, "Show", ".DS_Store"), FileAttributes.Hidden);
        var cache = new DirectoryInfo(Path.Combine(src.Path, "Show", ".cache"));
        cache.Attributes |= FileAttributes.Hidden;

        await using var engine = CopyEngine.Create();
        var result = await engine.Copy(Path.Combine(src.Path, "Show"), [dst.Path]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(1, result.Completed);
        Assert.False(Directory.Exists(Path.Combine(dst.Path, "Show", ".cache")));
    }

    private sealed class MemoryHistory : IHistorySink
    {
        public ConcurrentQueue<HistoryEntry> Entries { get; } = new();

        public void Write(HistoryEntry entry) => Entries.Enqueue(entry);
    }

    [Fact]
    public async Task A_client_history_sink_gets_every_copied_file()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 1000, seed: 1);
        src.File("Show/E02.mkv", 1000, seed: 2);
        var history = new MemoryHistory();

        await using var engine = CopyEngine.Create(null, new EngineServices { HistorySink = history });
        await engine.Copy(Path.Combine(src.Path, "Show"), [dst.Path]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(2, history.Entries.Count(e => e.Event == HistoryEvent.Copied));
    }

    private sealed class MemoryJournal : IJournalStore
    {
        private JournalSession? _last;
        public int Saves;
        public int Clears;

        public JournalSession? Last => Volatile.Read(ref _last);

        public void Save(JournalSession session)
        {
            Volatile.Write(ref _last, session);
            Interlocked.Increment(ref Saves);
        }

        public void Clear()
        {
            Volatile.Write(ref _last, null);
            Interlocked.Increment(ref Clears);
        }
    }

    [Fact]
    public async Task A_client_journal_store_keeps_the_pending_work_and_is_cleared_at_the_end()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        for (var i = 0; i < 4; i++) src.File($"Show/e{i}.bin", 1000, seed: i);
        var journal = new MemoryJournal();

        await using var engine = CopyEngine.Create(null, new EngineServices { JournalStore = journal });
        engine.Timings.JournalDelay = TimeSpan.Zero;
        var target = engine.AddTarget(dst.Path);
        engine.Pause();
        var job = engine.Copy([Path.Combine(src.Path, "Show")], [target]);
        await WaitUntilAsync(() => journal.Last?.Files == 4, "el diario guarda lo pendiente");

        engine.Resume();
        await job.Completion.WaitAsync(Timeout, Ct);
        await WaitUntilAsync(() => journal.Last?.Files is null or 0, "el diario se vacía al terminar");
    }

    /// <summary>Lo último que llegó, primero.</summary>
    private sealed class NewestFirst : IPriorityStrategy
    {
        public ReadCandidate Pick(IReadOnlyList<ReadCandidate> candidates) => candidates.MaxBy(c => c.Arrival)!;
    }

    [Fact]
    public async Task A_client_priority_strategy_decides_the_reading_order()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        for (var i = 0; i < 4; i++) src.File($"Show/e{i}.bin", 1000, seed: i);
        var io = new FakeEngineIo();
        var started = new ConcurrentQueue<string>();
        io.OnStarted = t => started.Enqueue(Path.GetFileName(t.DestinationPath));

        await using var engine = CopyEngine.Create(null, new EngineServices { PriorityStrategy = new NewestFirst(), Io = io });
        var target = engine.AddTarget(dst.Path);
        engine.Pause();
        var job = engine.Copy([Path.Combine(src.Path, "Show")], [target]);
        await WaitUntilAsync(() => target.GetWork().Count(w => w.State == WorkState.Queued) == 4, "cuatro en cola");
        var queued = target.GetWork().OrderBy(w => w.Id).Select(w => Path.GetFileName(w.Path)).ToList();
        engine.Resume();
        await job.Completion.WaitAsync(Timeout, Ct);

        // Se leyeron del último en llegar al primero.
        Assert.Equal(Enumerable.Reverse(queued), started);
    }
}
