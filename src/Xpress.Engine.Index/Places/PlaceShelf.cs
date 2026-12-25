using Xpress.Engine.Index.Reading;

namespace Xpress.Engine.Index.Places;

/// <summary>Los sitios del índice, abiertos: los trae al arrancar, los añade y los quita, y los deja guardados.</summary>
internal sealed class PlaceShelf : IAsyncDisposable
{
    private readonly IndexOptions _options;
    private readonly IFolderReader _reader;
    private readonly PlaceList _list;
    private readonly VolumeTurns _turns = new();
    private readonly Lock _sync = new();
    private List<Place> _places = [];

    public PlaceShelf(IndexOptions options, IFolderReader reader)
    {
        (_options, _reader, _list) = (options, reader, new PlaceList(options.Folder));
        lock (_sync)
        {
            _places = [.. _list.Read().Select(Open)];
        }
    }

    /// <summary>Los que hay ahora, en el orden en que se añadieron.</summary>
    public IReadOnlyList<Place> All
    {
        get
        {
            lock (_sync)
            {
                return _places;
            }
        }
    }

    public Place? Find(Guid id) => All.FirstOrDefault(p => p.Saved.Id == id);

    public async Task<AddedPlace> AddAsync(string path, CancellationToken cancel)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (await new VolumeFinder().FindAsync(path, null, wasThere: false, cancel).ConfigureAwait(false) is not { } spot)
        {
            return new AddedPlace(AddOutcome.NotFound, null);
        }

        lock (_sync)
        {
            if (_places.Find(p => Overlaps(p.Saved, spot)) is { } other)
            {
                return new AddedPlace(AddOutcome.Overlaps, other.Info());
            }

            var place = Open(new SavedPlace(Guid.NewGuid(), path, spot.Mark));
            _places = [.. _places, place];
            Save();
            return new AddedPlace(AddOutcome.Added, place.Info());
        }
    }

    public async Task<bool> RemoveAsync(Guid id)
    {
        Place? place;
        lock (_sync)
        {
            place = _places.Find(p => p.Saved.Id == id);
            if (place is null)
            {
                return false;
            }

            _places = [.. _places.Where(p => p != place)];
            Save();
        }

        await place.DisposeAsync().ConfigureAwait(false);
        _list.Forget(id);
        return true;
    }

    public async Task<DeliveryOutcome> DeliverTableAsync(Guid id, Stream table, string stamp, CancellationToken cancel)
    {
        if (Begin(id, out var place) is var outcome && outcome != DeliveryOutcome.Taken)
        {
            return outcome;
        }

        Delivery? delivery = null;
        try
        {
            delivery = new Delivery(await TableReader.ReadAsync(table, place!.Saved.Path, cancel).ConfigureAwait(false), [], stamp);
        }
        catch (InvalidDataException) { return DeliveryOutcome.Broken; }
        finally
        {
            place!.Deliveries.End(delivery);
        }

        return outcome;
    }

    public DeliveryOutcome DeliverChanges(Guid id, IReadOnlyCollection<string> folders, string stamp)
    {
        var outcome = Begin(id, out var place);
        if (outcome == DeliveryOutcome.Taken)
        {
            place!.Deliveries.End(new Delivery(null, folders, stamp));
        }

        return outcome;
    }

    private DeliveryOutcome Begin(Guid id, out Place? place)
    {
        place = Find(id);
        return place is null ? DeliveryOutcome.NotFound
            : place.IsConnected && _options.HasTable(place.Saved.Path) && place.Deliveries.Begin() ? DeliveryOutcome.Taken
            : DeliveryOutcome.NotExpected;
    }

    /// <summary>Una carpeta de otro disco, aunque esté montado dentro, no se repite: desde uno no se entra en otro.</summary>
    private static bool Overlaps(SavedPlace place, VolumeFinder.Spot spot) =>
        place.Mark == spot.Mark && (Folders.IsInside(place.Path, spot.Path) || Folders.IsInside(spot.Path, place.Path));

    private Place Open(SavedPlace saved) => new(saved, _options, _list, _turns, _reader, SaveMoved);

    /// <summary>Un sitio ha vuelto en otra ruta.</summary>
    private void SaveMoved()
    {
        lock (_sync)
        {
            Save();
        }
    }

    private void Save() => _list.Write(_places.Select(p => p.Saved));

    public async ValueTask DisposeAsync()
    {
        List<Place> places;
        lock (_sync)
        {
            (places, _places) = (_places, []);
        }

        await Task.WhenAll(places.Select(p => p.DisposeAsync().AsTask())).ConfigureAwait(false);
    }
}
