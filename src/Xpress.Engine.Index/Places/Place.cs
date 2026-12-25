using System.Diagnostics;
using Xpress.Engine.Index.Names;
using Xpress.Engine.Index.Reading;

namespace Xpress.Engine.Index.Places;

/// <summary>
/// Un disco o una carpeta del índice, que se cuida solo: enseña lo que se guardó, lo pone al día, escucha los cambios y sabe cuándo su disco se va y
/// vuelve. Todo lo suyo lo hace una sola tarea, así que un disco colgado solo se para a sí mismo.
/// </summary>
internal sealed class Place : IAsyncDisposable
{
    /// <summary>Con más de esta parte de nombres idos (y no menos de <see cref="_fewGone"/>), se lee otra vez para dejar de cargar con ellos.</summary>
    private const double _mostGone = 0.25;
    private const int _fewGone = 50_000;

    private static readonly TimeSpan _closePatience = TimeSpan.FromSeconds(2);

    private readonly IndexOptions _options;
    private readonly PlaceList _list;
    private readonly VolumeTurns _turns;
    private readonly Action _moved;
    private readonly TreeReader _trees;
    private readonly FolderUpdater _updater;
    private readonly VolumeFinder _finder = new();
    private readonly Touched _touched = new();
    private readonly Deliveries _deliveries;
    private readonly CancellationTokenSource _closing = new();
    private readonly Task _running;
    private volatile NameStore _store = new();
    private volatile SavedPlace _saved;
    private volatile PlaceState _state = PlaceState.Reading;
    private volatile bool _mustRead = true;
    /// <summary>Lo pidió alguien, que lo está esperando: sin descansos, y entero.</summary>
    private volatile bool _isAsked;
    /// <summary>No basta con los cambios: hay que tener el disco entero otra vez.</summary>
    private volatile bool _mustReadAll;
    private volatile string? _stamp;
    private string? _savedStamp;
    private DateTimeOffset? _readAt;
    /// <summary>Hasta cuándo se sabe que está al día, donde nadie avisa de los cambios.</summary>
    private DateTimeOffset? _sureAt;
    private DateTimeOffset? _unsavedSince;

    /// <param name="moved">Su disco volvió en otra ruta: hay que guardar la lista.</param>
    public Place(SavedPlace saved, IndexOptions options, PlaceList list, VolumeTurns turns, IFolderReader reader, Action moved)
    {
        (_saved, _options, _list, _turns, _moved) = (saved, options, list, turns, moved);
        _trees = new TreeReader(reader, options);
        _updater = new FolderUpdater(reader, _trees, options);
        _deliveries = new Deliveries(_touched.Wake);
        _running = Task.Run(RunAsync);
    }

    public SavedPlace Saved => _saved;

    public NameStore Store => _store;

    /// <summary>Donde se dejan la tabla y los cambios de este disco.</summary>
    public Deliveries Deliveries => _deliveries;

    public bool IsConnected => _state != PlaceState.Away;

    public PlaceInfo Info()
    {
        var (store, saved) = (_store, _saved);
        lock (store.Sync)
        {
            return new PlaceInfo(saved.Id, saved.Path, saved.Mark is { Label.Length: > 0 } mark ? mark.Label : null, _state, store.Files, store.Folders, store.Bytes, _readAt,
                _deliveries.Need, _stamp);
        }
    }

    /// <summary>Lo lee entero otra vez, en cuanto pueda.</summary>
    public void Refresh()
    {
        (_isAsked, _mustReadAll) = (true, true);
        _mustRead = true;
        _touched.Wake();
    }

    private async Task RunAsync()
    {
        Load();
        while (!_closing.IsCancellationRequested)
        {
            try
            {
                await StepAsync(_closing.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
            catch (Exception)
            {
                // Un disco que se quita a media lectura, uno estropeado o algo que nadie previó: se empieza otra vez, y lo que se sabía sigue valiendo.
                _mustRead = true;
                await Task.Delay(_options.LookEvery, _closing.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private void Load()
    {
        if (StoreFile.Read(_list.NamesOf(_saved.Id)) is not { } saved)
        {
            return;
        }

        (_store, _readAt, _sureAt, _state) = (saved.Store, saved.ReadAt, saved.ReadAt, PlaceState.Updating);
        _stamp = _savedStamp = _list.StampOf(_saved.Id);
    }

    /// <summary>Lo que toque ahora, una cosa: mirar si está, leerlo, poner al día lo que cambió, guardar o esperar.</summary>
    private async Task StepAsync(CancellationToken cancel)
    {
        if (await _finder.FindAsync(_saved.Path, _saved.Mark, _state is PlaceState.Ready, cancel).ConfigureAwait(false) is not { } spot)
        {
            _touched.Deafen();
            (_state, _mustRead) = (PlaceState.Away, true);
            await _touched.WaitAsync(_options.LookEvery, cancel).ConfigureAwait(false);
            return;
        }
        Remember(spot);
        if (_mustRead || IsOld)
        {
            _state = _readAt is null ? PlaceState.Reading : PlaceState.Updating;
            await _touched.ListenAsync(spot.Path, cancel).ConfigureAwait(false);   // antes de leer: lo que cambie mientras se mira después
            await _turns.RunAsync(spot.Mount, () => CatchUpAsync(spot, cancel), cancel).ConfigureAwait(false);
            return;
        }
        _state = PlaceState.Ready;
        if (_deliveries.Take() is { } delivery)
        {
            await ReceiveAsync(spot, delivery, cancel).ConfigureAwait(false);
            return;
        }

        var (folders, isLost) = _touched.Take();
        if (isLost)
        {
            _mustRead = true;
        }
        else if (folders.Count > 0)
        {
            await UpdateAsync(spot, folders, cancel).ConfigureAwait(false);
        }
        else
        {
            if (_unsavedSince is { } since && DateTimeOffset.UtcNow - since > _options.SaveEvery)
            {
                Save();
            }
            else if (_unsavedSince is null)
            {
                SaveStamp();
            }

            await _touched.WaitAsync(_options.LookEvery, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>Donde nadie avisa de los cambios, lo leído caduca.</summary>
    private bool IsOld => !_touched.IsListening && DateTimeOffset.UtcNow - _sureAt > _options.RereadEvery;

    private void Remember(VolumeFinder.Spot spot)
    {
        if (spot.Path == _saved.Path && spot.Mark == _saved.Mark)
        {
            return;
        }

        _saved = _saved with { Path = spot.Path, Mark = spot.Mark };
        _moved();
    }

    /// <summary>Lo pone al día: con lo que entreguen de fuera si alguien lo hace, que no recorre el disco, y si no por carpetas.</summary>
    private async Task CatchUpAsync(VolumeFinder.Spot spot, CancellationToken cancel)
    {
        await _options.WaitQuiet(spot.Path, cancel).ConfigureAwait(false);
        var (isAsked, need) = (_isAsked, _stamp is null || _mustReadAll || _readAt is null ? PlaceNeed.Table : PlaceNeed.Changes);
        (_mustRead, _mustReadAll, _isAsked) = (false, false, false);   // antes: si lo piden mientras se lee, se vuelve a leer
        if (_options.HasTable(spot.Path)
            && await _deliveries.AskAsync(need, _options.TablePatience, () => _touched.WaitAsync(_options.LookEvery, cancel)).ConfigureAwait(false) is { } delivery)
        {
            await ReceiveAsync(spot, delivery, cancel).ConfigureAwait(false);
            return;
        }

        await ReadAsync(spot, isAsked, cancel).ConfigureAwait(false);
    }

    private async Task ReceiveAsync(VolumeFinder.Spot spot, Delivery delivery, CancellationToken cancel)
    {
        // Un disco cambiado por otro mientras se entregaba: lo que llegó es de uno de los dos, y no se sabe de cuál.
        if (await _finder.FindAsync(spot.Path, spot.Mark, wasThere: false, cancel).ConfigureAwait(false) != spot)
        {
            throw new IOException(spot.Path);
        }

        if (delivery.Table is { } table)
        {
            (_store, _readAt) = (table, DateTimeOffset.UtcNow);
            _unsavedSince = DateTimeOffset.MinValue;   // en cuanto se pueda
        }
        else
        {
            await ApplyAsync(spot, delivery.Folders, cancel).ConfigureAwait(false);
        }

        (_stamp, _sureAt) = (delivery.Stamp, DateTimeOffset.UtcNow);
        if (delivery.Table is not null)
        {
            Save();
        }
    }

    /// <param name="isAsked">Alguien lo espera: a toda velocidad.</param>
    private async Task ReadAsync(VolumeFinder.Spot spot, bool isAsked, CancellationToken cancel)
    {
        var fresh = new NameStore();
        if (_readAt is null)
        {
            _store = fresh;   // la primera vez se busca en lo que ya va leído
        }

        if (isAsked)
        {
            await _trees.ReadAsync(fresh, spot.Path, NameStore.Root, cancel).ConfigureAwait(false);
        }
        else
        {
            await ReadCalmlyAsync(fresh, spot, cancel).ConfigureAwait(false);
        }

        // Si lo quitaron a media lectura, lo de dentro salió vacío sin error: no vale.
        if (await _finder.FindAsync(spot.Path, spot.Mark, wasThere: false, cancel).ConfigureAwait(false) != spot)
        {
            throw new IOException(spot.Path);
        }

        (_store, _readAt, _sureAt) = (fresh, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        Save();
    }

    /// <summary>
    /// Lee entero un disco sin acapararlo. Tarda, así que lo que cambia mientras se va viendo en lo que ya se sabía, si se sabía algo, y al final se
    /// mira también en lo nuevo, que pudo pasar por ahí antes del cambio.
    /// </summary>
    private async Task ReadCalmlyAsync(NameStore fresh, VolumeFinder.Spot spot, CancellationToken cancel)
    {
        var pace = new CalmPace(_options.Rest);
        var changed = new HashSet<string>();
        var looked = Stopwatch.GetTimestamp();
        await _trees.ReadAsync(fresh, spot.Path, NameStore.Root, cancel, RestAsync).ConfigureAwait(false);
        await _updater.UpdateAsync(fresh, spot.Path, changed, cancel).ConfigureAwait(false);

        async Task RestAsync(TimeSpan work)
        {
            if (Stopwatch.GetElapsedTime(looked) >= _options.UpdateEvery)
            {
                var (folders, isLost) = _touched.Take();
                if (isLost)
                {
                    _mustRead = true;
                }

                changed.UnionWith(folders);
                if (_store != fresh)
                {
                    await _updater.UpdateAsync(_store, spot.Path, folders, cancel).ConfigureAwait(false);
                }

                looked = Stopwatch.GetTimestamp();
            }

            if (pace.After(work) is var pause && pause > TimeSpan.Zero && !_isAsked)
            {
                await Task.Delay(pause, cancel).ConfigureAwait(false);
            }
        }
    }

    private async Task UpdateAsync(VolumeFinder.Spot spot, IReadOnlyCollection<string> folders, CancellationToken cancel)
    {
        await ApplyAsync(spot, folders, cancel).ConfigureAwait(false);
        await Task.Delay(_options.UpdateEvery, cancel).ConfigureAwait(false);
    }

    /// <summary>Mira otra vez unas carpetas. Si todo estaba igual, no hay nada que guardar.</summary>
    private async Task ApplyAsync(VolumeFinder.Spot spot, IReadOnlyCollection<string> folders, CancellationToken cancel)
    {
        if (!await _updater.UpdateAsync(_store, spot.Path, folders, cancel).ConfigureAwait(false))
        {
            return;
        }

        _unsavedSince ??= DateTimeOffset.UtcNow;
        lock (_store.Sync)
        {
            if (_store.Gone > _fewGone && _store.Gone > _store.Count * _mostGone)
            {
                (_mustReadAll, _mustRead) = (true, true);
            }
        }
    }

    private void Save()
    {
        if (_readAt is not { } readAt)
        {
            return;
        }

        try
        {
            StoreFile.Write(_list.NamesOf(_saved.Id), _store, readAt);
            _unsavedSince = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _unsavedSince = DateTimeOffset.UtcNow;   // sin sitio: se prueba luego
            return;
        }

        SaveStamp();
    }

    private void SaveStamp()
    {
        if (_stamp is not { } stamp || stamp == _savedStamp)
        {
            return;
        }

        try
        {
            _list.WriteStamp(_saved.Id, stamp);
            _savedStamp = stamp;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // vale el de antes: se repetirán cambios
    }

    /// <summary>Un disco que no contesta no retrasa el cierre: lo suyo se guardó antes o se lee la próxima vez.</summary>
    public async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync().ConfigureAwait(false);
        await _running.WaitAsync(_closePatience).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (_running.IsCompleted)
        {
            if (_unsavedSince is not null)
            {
                Save();
            }
            else
            {
                SaveStamp();
            }
        }

        _touched.Dispose();
    }
}
