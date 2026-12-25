using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Xpress.Engine.Copy.Tests;
using Xpress.Engine.Index.Names;
using Xpress.Engine.Index.Reading;

namespace Xpress.Engine.Index.Tests;

/// <summary>Los discos cuya tabla de nombres entrega otro: no se recorren, ni la primera vez ni al volver a abrir.</summary>
public sealed class TableTests : IDisposable
{
    private const FileAttributes _folder = FileAttributes.Directory;
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(20);

    private readonly TempDir _disk = new("disk");
    private readonly TempDir _data = new("index");
    private readonly CountingReader _reader = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _disk.Dispose();
        _data.Dispose();
    }

    [Fact]
    public async Task With_its_table_no_folder_of_the_disk_is_opened()
    {
        await using var index = Open();
        var id = await AddAsync(index, PlaceNeed.Table);

        // Un hijo antes que su carpeta, como puede venir; lo oculto, los enlaces y lo que lleven dentro no entran.
        Assert.Equal(DeliveryOutcome.Taken, await DeliverAsync(index, id, "a-1",
            (40, 30, 0, "Norte 1x01.mkv"), (30, 5, _folder, "Series"), (41, 5, FileAttributes.Hidden, "oculto.mkv"),
            (50, 5, _folder | FileAttributes.ReparsePoint, "enlace"), (51, 50, 0, "por el enlace.mkv"), (60, 5, _folder, "$RECYCLE.BIN"),
            (61, 60, 0, "borrado.mkv"), (70, 999, 0, "de nadie.mkv")));
        await ReadyAsync(index);

        Assert.Empty(_reader.Folders);
        Assert.Equal((1, 1, "a-1", PlaceNeed.Nothing), (Place(index).Files, Place(index).Folders, Place(index).Stamp, Place(index).Needs));
        Assert.Equal(1, Count(index, "series norte"));
    }

    [Fact]
    public async Task On_reopening_only_what_changed_is_opened()
    {
        await ReadOnceAsync();
        _disk.File("Series/Norte 1x02.mkv", 1);

        await using var index = Open();
        await UntilAsync(() => Place(index).Needs == PlaceNeed.Changes);
        Assert.Equal(("a-1", 1), (Place(index).Stamp, Count(index, "norte")));   // se busca desde ya
        Assert.Equal(DeliveryOutcome.Taken, index.DeliverChanges(Place(index).Id, ["Series"], "a-2"));
        await ReadyAsync(index);

        Assert.Equal((2, "a-2"), (Count(index, "norte"), Place(index).Stamp));
        Assert.Equal([Path.Combine(_disk.Path, "Series")], _reader.Folders);
    }

    [Fact]
    public async Task The_last_point_told_while_open_is_the_one_asked_from_next_time()
    {
        await ReadOnceAsync();
        await using (var index = Open())
        {
            await UntilAsync(() => Place(index).Needs == PlaceNeed.Changes);
            index.DeliverChanges(Place(index).Id, [], "a-2");
            await ReadyAsync(index);
            index.DeliverChanges(Place(index).Id, [], "a-3");
            await UntilAsync(() => Place(index).Stamp == "a-3");
        }

        await using var again = Open();
        await UntilAsync(() => Place(again).Needs == PlaceNeed.Changes);
        Assert.Equal("a-3", Place(again).Stamp);
        Assert.Empty(_reader.Folders);
    }

    [Fact]
    public async Task If_nobody_delivers_it_is_read_by_folders()
    {
        _disk.File("Series/Norte 1x01.mkv", 1);
        await using var index = Open(patience: TimeSpan.FromMilliseconds(200));
        await index.AddAsync(_disk.Path, Ct);
        await ReadyAsync(index);

        Assert.Equal((1, null), (Count(index, "norte"), Place(index).Stamp));
        Assert.Equal(2, _reader.Folders.Count);
    }

    [Fact]
    public async Task A_table_that_arrives_cut_is_not_taken()
    {
        _disk.File("Series/Norte 1x01.mkv", 1);
        await using var index = Open(patience: TimeSpan.FromSeconds(1));
        var id = await AddAsync(index, PlaceNeed.Table);
        var table = Table((30, 5, _folder, "Series"), (31, 5, _folder, "Otra"));

        Assert.Equal(DeliveryOutcome.Broken, await index.DeliverTableAsync(id, new MemoryStream(table[..^20]), "a-1", Ct));
        Assert.Equal(DeliveryOutcome.Broken, await index.DeliverTableAsync(id, new MemoryStream("no es una tabla"u8.ToArray()), "a-1", Ct));
        await ReadyAsync(index);

        Assert.Equal((1, 0), (Count(index, "norte"), Count(index, "otra")));   // por carpetas, lo que hay de verdad
    }

    [Fact]
    public async Task Asked_by_someone_the_whole_table_is_asked_again()
    {
        await ReadOnceAsync();
        await using var index = Open();
        await UntilAsync(() => Place(index).Needs == PlaceNeed.Changes);
        index.DeliverChanges(Place(index).Id, [], "a-2");
        await ReadyAsync(index);

        index.Refresh(Place(index).Id);
        await UntilAsync(() => Place(index).Needs == PlaceNeed.Table);
    }

    [Fact]
    public async Task What_was_not_expected_is_not_taken()
    {
        await using var index = new DiskIndex(new IndexOptions { Folder = _data.Path }, _reader);
        var id = (await index.AddAsync(_disk.Path, Ct)).Place!.Id;

        Assert.Equal((DeliveryOutcome.NotExpected, DeliveryOutcome.NotFound), (index.DeliverChanges(id, [], "a"), index.DeliverChanges(Guid.NewGuid(), [], "a")));
    }

    /// <summary>Una carpeta dentro de sí misma, en una tabla estropeada, no lo deja dando vueltas.</summary>
    [Fact]
    public async Task A_folder_inside_itself_does_not_hang_it()
    {
        var store = await TableReader.ReadAsync(new MemoryStream(Table((30, 31, _folder, "a"), (31, 30, _folder, "b"), (32, 5, 0, "c.mkv"))), _disk.Path, Ct);
        Assert.Equal((1, 0), (store.Files, store.Folders));
    }

    /// <summary>El formato escrito en docs/api.md, byte a byte: quien entrega las tablas cuenta con él.</summary>
    [Fact]
    public async Task The_format_is_the_agreed_one()
    {
        var agreed = System.Convert.FromHexString("584E5431" + "2800000005000000200000000700000000000000090000000000000005" + "00" + "612E6D6B76" + "FFFFFFFF01000000");
        Assert.Equal(agreed, Table((40, 5, FileAttributes.Archive, "a.mkv")));
        Assert.Equal(7, (await TableReader.ReadAsync(new MemoryStream(agreed), _disk.Path, Ct)).Bytes);
    }

    private DiskIndex Open(TimeSpan? patience = null) => new(new IndexOptions
    {
        Folder = _data.Path,
        LookEvery = TimeSpan.FromMilliseconds(50),
        UpdateEvery = TimeSpan.FromMilliseconds(50),
        Rest = 0,
        HasTable = _ => true,
        TablePatience = patience ?? _limit,
    }, _reader);

    private async Task ReadOnceAsync()
    {
        _disk.File("Series/Norte 1x01.mkv", 1);
        await using var index = Open();
        await DeliverAsync(index, await AddAsync(index, PlaceNeed.Table), "a-1", (30, 5, _folder, "Series"), (40, 30, 0, "Norte 1x01.mkv"));
        await ReadyAsync(index);
    }

    private async Task<Guid> AddAsync(DiskIndex index, PlaceNeed need)
    {
        var id = (await index.AddAsync(_disk.Path, Ct)).Place!.Id;
        await UntilAsync(() => Place(index).Needs == need);
        return id;
    }

    private static Task<DeliveryOutcome> DeliverAsync(DiskIndex index, Guid id, string stamp, params (uint, uint, FileAttributes, string)[] names) =>
        index.DeliverTableAsync(id, new MemoryStream(Table(names)), stamp, Ct);

    private static byte[] Table(params (uint Record, uint Parent, FileAttributes Attributes, string Name)[] names)
    {
        var table = new MemoryStream();
        using var writer = new BinaryWriter(table);
        writer.Write(0x31544E58);
        foreach (var (record, parent, attributes, name) in names)
        {
            var letters = Encoding.UTF8.GetBytes(name);
            writer.Write(record);
            writer.Write(parent);
            writer.Write((uint)attributes);
            writer.Write(7L);
            writer.Write(9L);
            writer.Write((ushort)letters.Length);
            writer.Write(letters);
        }

        writer.Write(uint.MaxValue);
        writer.Write((uint)names.Length);
        return table.ToArray();
    }

    private static PlaceInfo Place(DiskIndex index) => Assert.Single(index.Places);

    private static int Count(DiskIndex index, string text) => index.Search(new IndexQuery(text)).Total;

    private static Task ReadyAsync(DiskIndex index) => UntilAsync(() => Place(index).State == PlaceState.Ready);

    private static async Task UntilAsync(Func<bool> happens)
    {
        var watch = Stopwatch.StartNew();
        while (!happens())
        {
            Assert.True(watch.Elapsed < _limit, "No pasó a tiempo");
            await Task.Delay(10, Ct);
        }
    }

    /// <summary>Lee de verdad y apunta qué carpetas se abren.</summary>
    private sealed class CountingReader : IFolderReader
    {
        private readonly FolderReader _real = new();

        public ConcurrentQueue<string> Folders { get; } = [];

        public void Read(string folder, NameBatch found)
        {
            Folders.Enqueue(folder);
            _real.Read(folder, found);
        }
    }
}
