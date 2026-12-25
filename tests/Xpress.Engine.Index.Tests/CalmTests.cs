using System.Collections.Concurrent;
using System.Diagnostics;
using Xpress.Engine.Copy.Tests;
using Xpress.Engine.Index.Names;
using Xpress.Engine.Index.Places;
using Xpress.Engine.Index.Reading;

namespace Xpress.Engine.Index.Tests;

/// <summary>Un disco se lee sin acapararlo, y mientras tanto no se deja de saber nada.</summary>
public sealed class CalmTests
{
    private const int _folders = 40;
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(20);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void It_rests_only_after_a_stretch_of_work_and_as_told()
    {
        var pace = new CalmPace(2);
        Assert.Equal(TimeSpan.Zero, pace.After(TimeSpan.FromMilliseconds(60)));
        Assert.Equal(TimeSpan.FromMilliseconds(240), pace.After(TimeSpan.FromMilliseconds(60)));
        Assert.Equal(TimeSpan.Zero, pace.After(TimeSpan.FromMilliseconds(60)));
        Assert.Equal(TimeSpan.Zero, new CalmPace(0).After(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task A_disk_is_read_one_folder_at_a_time_new_or_known()
    {
        using var disk = Disk();
        using var data = new TempDir("index");
        var first = new SlowReader();
        await using (var index = new DiskIndex(Options(data, rest: 0), first))
        {
            await index.AddAsync(disk.Path, Ct);
            await ReadyAsync(index);
        }

        Assert.Equal(1, first.MostAtOnce);

        var again = new SlowReader();
        await using var reopened = new DiskIndex(Options(data, rest: 0), again);
        await ReadyAsync(reopened);
        Assert.Equal((1, true), (again.MostAtOnce, again.Reads >= _folders));
    }

    [Fact]
    public async Task What_changed_while_closed_is_found_and_the_rest_at_once()
    {
        using var disk = Disk();
        using var data = new TempDir("index");
        await ReadOnceAsync(disk, data);
        disk.File("carpeta 07/recien llegado.mkv", 1);
        File.Delete(Path.Combine(disk.Path, "carpeta 08", "peli 08.mkv"));
        Directory.Move(Path.Combine(disk.Path, "carpeta 09"), Path.Combine(disk.Path, "otro nombre"));

        await using var index = new DiskIndex(Options(data, rest: 2), new SlowReader());
        await UntilAsync(() => Count(index, "peli 03.mkv") == 1);
        Assert.NotEqual(PlaceState.Ready, Assert.Single(index.Places).State);   // aún se está repasando
        await ReadyAsync(index);

        Assert.Equal((1, 0, 0, 1), (Count(index, "recien"), Count(index, "peli 08.mkv"), Count(index, "carpeta 09"), Count(index, "otro nombre")));
        Assert.Equal(1, Count(index, "peli 09.mkv"));
    }

    /// <summary>Lo que cambia a mitad se ve ya, y no se pierde al acabar, aunque el repaso ya hubiera pasado por ahí.</summary>
    [Fact]
    public async Task What_changes_meanwhile_is_seen_before_it_ends_and_stays()
    {
        using var disk = Disk();
        using var data = new TempDir("index");
        await ReadOnceAsync(disk, data);

        var reader = new SlowReader();
        await using var index = new DiskIndex(Options(data, rest: 4), reader);
        await UntilAsync(() => reader.Reads > 5);
        disk.File("nuevo.mkv", 1);   // en la raíz, que es lo primero que se lee
        File.Delete(Path.Combine(disk.Path, "carpeta 00", "peli 00.mkv"));
        await UntilAsync(() => Count(index, "nuevo") == 1 && Count(index, "peli 00.mkv") == 0);
        Assert.NotEqual(PlaceState.Ready, Assert.Single(index.Places).State);

        await ReadyAsync(index);
        Assert.Equal((1, 0), (Count(index, "nuevo"), Count(index, "peli 00.mkv")));
    }

    [Fact]
    public async Task Asked_by_someone_it_does_not_rest()
    {
        using var disk = Disk();
        using var data = new TempDir("index");
        await ReadOnceAsync(disk, data);

        var reader = new SlowReader();
        await using var index = new DiskIndex(Options(data, rest: 20), reader);   // descansando tardaría más de medio minuto
        await UntilAsync(() => reader.Reads > 1);
        Assert.True(index.Refresh(Assert.Single(index.Places).Id));
        await ReadyAsync(index);
        Assert.True(reader.MostAtOnce > 1);   // y lo pedido, varias carpetas a la vez
    }

    private static TempDir Disk()
    {
        var disk = new TempDir("disk");
        for (var i = 0; i < _folders; i++)
        {
            disk.File($"carpeta {i:00}/peli {i:00}.mkv", 1);
        }

        return disk;
    }

    private static IndexOptions Options(TempDir data, double rest) =>
        new() { Folder = data.Path, LookEvery = TimeSpan.FromMilliseconds(100), UpdateEvery = TimeSpan.FromMilliseconds(50), Rest = rest };

    private static async Task ReadOnceAsync(TempDir disk, TempDir data)
    {
        await using var index = new DiskIndex(Options(data, rest: 0));
        await index.AddAsync(disk.Path, Ct);
        await ReadyAsync(index);
    }

    private static int Count(DiskIndex index, string text) => index.Search(new IndexQuery(text)).Total;

    private static Task ReadyAsync(DiskIndex index) => UntilAsync(() => Assert.Single(index.Places).State == PlaceState.Ready);

    private static async Task UntilAsync(Func<bool> happens)
    {
        var watch = Stopwatch.StartNew();
        while (!happens())
        {
            Assert.True(watch.Elapsed < _limit, "No pasó a tiempo");
            await Task.Delay(10, Ct);
        }
    }

    /// <summary>Lee de verdad, como un disco lento, y cuenta cuántas carpetas lee a la vez.</summary>
    private sealed class SlowReader : IFolderReader
    {
        private readonly FolderReader _real = new();
        private readonly ConcurrentBag<int> _atOnce = [];
        private int _now;

        public int MostAtOnce => _atOnce.Max();
        public int Reads => _atOnce.Count;

        public void Read(string folder, NameBatch found)
        {
            _atOnce.Add(Interlocked.Increment(ref _now));
            Thread.Sleep(40);
            _real.Read(folder, found);
            Interlocked.Decrement(ref _now);
        }
    }
}
