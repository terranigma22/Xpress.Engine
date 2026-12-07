namespace Xpress.Engine.Copy.Internal;

/// <summary>Una entrada leída del disco (sin el estado del engine, que se calcula al vuelo).</summary>
internal sealed record DiskEntry(string Name, bool IsFolder, long Length, DateTime LastWriteUtc);

/// <summary>
/// Memoria del explorador para un destino: lo leído de cada carpeta, para mostrar lo visitado al
/// instante y saber cuántos elementos y cuánto ocupa una carpeta antes de entrar. Un solo lector de
/// fondo por dispositivo, que va de carpeta en carpeta y espera entre una y otra mientras el destino
/// escribe, para no quitarle velocidad a la copia. Lo que hace el propio engine (entregar, borrar,
/// renombrar, crear carpetas) lo actualiza sin leer el disco.
/// </summary>
internal sealed class DeviceIndex
{
    private sealed class Folder
    {
        public required List<DiskEntry> Entries;
        public DateTime ReadUtc;
        public bool Stale;
    }

    private enum Priority { Revalidate, Prefetch, Crawl }

    private static readonly EnumerationOptions Enumeration = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    /// <summary>Una carpeta leída hace menos de esto no se vuelve a leer al visitarla.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(3);

    /// <summary>Espera entre carpetas mientras el destino está escribiendo.</summary>
    internal static TimeSpan BusyPause { get; set; } = TimeSpan.FromMilliseconds(100);

    private readonly Lock _sync = new();
    private readonly Dictionary<string, Folder> _folders = new(Planner.PathComparer);
    private readonly LinkedList<(string Rel, Priority Priority)> _queue = new();
    private readonly HashSet<string> _queued = new(Planner.PathComparer);
    private readonly SemaphoreSlim _signal = new(0);
    private readonly string _root;
    private readonly IndexDepth _depth;
    private readonly int _maxDepth;
    private readonly int _maxFolders;
    private readonly Func<bool> _connected;
    private readonly Func<bool> _busy;
    private readonly Func<string, bool> _ownLive;
    private readonly CancellationTokenSource _cts;
    private readonly CancellationToken _ct;
    private Task? _worker;
    private bool _crawlStarted;
    private bool _reading;
    private long _diskReads;
    /// <summary>Lo que acaba de escribir el propio engine: el sistema lo avisará como un cambio más.</summary>
    private readonly Dictionary<string, DateTime> _ownWrites = new(Planner.PathComparer);
    private static readonly TimeSpan OwnWriteWindow = TimeSpan.FromSeconds(10);
    /// <summary>Lo que el engine va a borrar o mover: si se nota que falta antes de saberlo, no es «de fuera».</summary>
    private readonly HashSet<string> _expected = new(Planner.PathComparer);
    /// <summary>Carpetas que aparecieron desde fuera: al leerlas, todo lo de dentro es nuevo.</summary>
    private readonly HashSet<string> _fresh = new(Planner.PathComparer);
    /// <summary>Ficheros nuevos desde fuera que aún pueden estar copiándose: tamaño y desde cuándo no cambia.</summary>
    private readonly Dictionary<string, (long Length, DateTime Since)> _arriving = new(Planner.PathComparer);
    private Task? _settler;
    /// <summary>Un fichero nuevo desde fuera cuenta como copiado cuando lleva esto sin crecer.</summary>
    internal static TimeSpan SettleTime { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Lo copiado desde fuera más pequeño que esto no se avisa (miniaturas, cachés del teléfono...).</summary>
    public long MinOutsideCopy { get; set; }

    /// <summary>Lecturas de carpetas hechas en el disco (para los tests).</summary>
    public long DiskReads => Interlocked.Read(ref _diskReads);

    /// <summary>Cambió lo que se sabe de esa carpeta (ruta dentro del destino). Fuera del candado.</summary>
    public event Action<string>? FolderChanged;

    /// <summary>
    /// Ficheros que estaban y ya no están, sin que los borrara el engine (Finder, el teléfono…): ruta
    /// dentro del destino y tamaño. Fuera del candado. Un renombrado en la misma carpeta no cuenta.
    /// </summary>
    public event Action<IReadOnlyList<(string Rel, long Length)>>? DeletedOutside;

    private readonly IClock _clock;

    /// <summary>
    /// Ficheros nuevos que no escribió el engine (copiados desde el Finder, el teléfono…), cuando ya
    /// dejaron de crecer: ruta dentro del destino y tamaño. Fuera del candado. Si no se avisa, no hay evento.
    /// </summary>
    public event Action<IReadOnlyList<(string Rel, long Length)>>? CopiedOutside;

    /// <param name="root">Raíz del destino.</param>
    /// <param name="depth">Hasta dónde se recorre de fondo. Off no llega aquí: sin índice.</param>
    /// <param name="clock">La hora del engine.</param>
    /// <param name="maxFolders">Tope de carpetas recordadas; al pasarse se olvidan las más viejas.</param>
    /// <param name="connected">¿El dispositivo está conectado?</param>
    /// <param name="busy">¿El destino está escribiendo? (entonces el lector de fondo va despacio)</param>
    /// <param name="ownLive">¿Esa ruta completa (o algo dentro) la está escribiendo ahora el engine?</param>
    /// <param name="ct">Cierre del engine.</param>
    public DeviceIndex(IClock clock, string root, IndexDepth depth, int maxFolders, Func<bool> connected, Func<bool> busy, Func<string, bool> ownLive, CancellationToken ct)
    {
        _clock = clock;
        _ownLive = ownLive;
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _depth = depth;
        _maxDepth = depth.MaxFolderDepth();
        _maxFolders = Math.Max(1, maxFolders);
        _connected = connected;
        _busy = busy;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _ct = _cts.Token;
    }

    /// <summary>Raíz del destino que se indexa (si el dispositivo vuelve en otra ruta, se empieza de cero).</summary>
    public string Root => _root;

    /// <summary>Profundidad configurada para este índice.</summary>
    public IndexDepth Depth => _depth;

    /// <summary>Cómo va el recorrido de fondo (carpetas recordadas y las que faltan).</summary>
    public IndexInfo State
    {
        get
        {
            lock (_sync)
            {
                var pending = _queue.Count + (_reading ? 1 : 0);
                return new IndexInfo(_depth, _folders.Count, pending, pending == 0,
                    Interlocked.Read(ref _diskReads));
            }
        }
    }

    /// <summary>Suelta el lector de fondo y los avisos. Lo que ya se sabe se descarta.</summary>
    public void Dispose()
    {
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        _cts.Dispose();
    }

    private string Full(string rel) => rel.Length == 0 ? _root : Path.Combine(_root, rel);

    private static string ParentOf(string rel) => Path.GetDirectoryName(rel) ?? "";

    /// <summary>
    /// Lo que hay en la carpeta: de la memoria si está y sigue valiendo (y entonces se relee detrás
    /// si hace rato que se leyó), o del disco ahora. Además precarga sus subcarpetas.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">La carpeta no existe.</exception>
    public List<DiskEntry> Get(string rel, out bool fromCache)
    {
        List<DiskEntry>? cached = null;
        var revalidate = false;
        lock (_sync)
        {
            if (_folders.TryGetValue(rel, out var f) && !f.Stale)
            {
                cached = f.Entries;
                revalidate = _clock.UtcNow - f.ReadUtc > Fresh;
            }
        }
        fromCache = cached is not null;
        var entries = cached ?? Read(rel);
        if (revalidate) Enqueue(rel, Priority.Revalidate);
        // La profundidad se cuenta desde la carpeta que se está mirando, no desde la raíz: con
        // «dos niveles», entrar en una carpeta indexa esa carpeta y un nivel más, en cualquier
        // profundidad. Así la memoria del explorador sigue a la navegación.
        var baseDepth = DepthOf(rel);
        foreach (var sub in entries.Where(e => e.IsFolder))
        {
            var child = Path.Combine(rel, sub.Name);
            if (DepthOf(child) - baseDepth > _maxDepth) continue;
            bool known;
            lock (_sync) known = _folders.ContainsKey(child);
            if (!known) Enqueue(child, Priority.Prefetch);
        }
        if (_maxDepth > 0) StartCrawl();
        return entries;
    }

    /// <summary>Elementos y tamaño de una carpeta, si se sabe (tamaño: solo si todo lo de dentro está leído).</summary>
    public (int? Items, long? Size) Info(string rel, Dictionary<string, long?> memo)
    {
        lock (_sync)
        {
            if (!_folders.TryGetValue(rel, out var f)) return (null, null);
            return (f.Entries.Count(e => !e.Name.EndsWith(FileWriter.PartialExtension, StringComparison.OrdinalIgnoreCase)), SizeOf(rel, memo, 0));
        }
    }

    /// <summary>Bajo el candado. Null si falta alguna carpeta de dentro por leer.</summary>
    private long? SizeOf(string rel, Dictionary<string, long?> memo, int depth)
    {
        if (memo.TryGetValue(rel, out var known)) return known;
        long? size = null;
        if (depth < 64 && _folders.TryGetValue(rel, out var f))
        {
            long total = 0;
            var complete = true;
            foreach (var e in f.Entries)
            {
                if (!e.IsFolder) { total += e.Length; continue; }
                if (SizeOf(Path.Combine(rel, e.Name), memo, depth + 1) is { } s) total += s;
                else { complete = false; break; }
            }
            size = complete ? total : null;
        }
        memo[rel] = size;
        return size;
    }

    /// <summary>Lee la carpeta del disco y la guarda. Avisa si cambió respecto a lo que se sabía.</summary>
    private List<DiskEntry> Read(string rel)
    {
        var full = Full(rel);
        Interlocked.Increment(ref _diskReads);
        if (!Directory.Exists(full))
        {
            // Con el dispositivo fuera no falta nada: solo no se ve.
            List<(string, long)> lost = [];
            if (Present()) lock (_sync) if (!Expected(rel)) FilesUnder(rel, lost);
            Forget(rel);
            Report(lost);
            throw new DirectoryNotFoundException("La carpeta ya no existe.");
        }
        var entries = ReadDisk(full);
        bool changed;
        List<(string, long)> gone = [];
        lock (_sync)
        {
            changed = !_folders.TryGetValue(rel, out var old) || !Same(old.Entries, entries);
            // Una carpeta que llegó desde fuera: todo lo suyo es nuevo.
            var before = old?.Entries ?? (_fresh.Remove(rel) ? [] : null);
            if (before is not null && changed && Present()) Compare(rel, before, entries, gone);
            _folders[rel] = new Folder { Entries = entries, ReadUtc = _clock.UtcNow };
            TrimLocked();
        }
        Report(gone);
        List<string> next;
        lock (_sync) { next = [.. _toRead]; _toRead.Clear(); }
        foreach (var path in next) Enqueue(path, Priority.Revalidate);
        foreach (var sub in entries.Where(e => e.IsFolder))
        {
            var child = Path.Combine(rel, sub.Name);
            if (DepthOf(child) <= _maxDepth) Enqueue(child, Priority.Crawl);
        }
        if (changed) Changed(rel);
        return entries;
    }

    /// <summary>Profundidad de una carpeta dentro del destino: la raíz es 0.</summary>
    private static int DepthOf(string rel)
    {
        if (rel.Length == 0) return 0;
        var depth = 1;
        foreach (var c in rel)
            if (c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar) depth++;
        return depth;
    }

    /// <summary>Bajo el candado: si hay más carpetas que el tope, se olvidan las leídas hace más tiempo.</summary>
    private void TrimLocked()
    {
        while (_folders.Count > _maxFolders)
        {
            string? oldest = null;
            var at = DateTime.MaxValue;
            foreach (var (key, value) in _folders)
            {
                if (key.Length == 0 || value.ReadUtc >= at) continue;   // la raíz nunca se olvida
                at = value.ReadUtc;
                oldest = key;
            }
            if (oldest is null) break;
            _folders.Remove(oldest);
        }
    }

    /// <summary>Lo que hay en una carpeta del disco, sin subcarpetas: lo que se ve (sin ocultos ni la marca de sesión).</summary>
    public static List<DiskEntry> ReadDisk(string full)
    {
        var entries = new List<DiskEntry>();
        foreach (var dir in new DirectoryInfo(full).EnumerateDirectories("*", Enumeration))
            entries.Add(new DiskEntry(dir.Name, true, 0, dir.LastWriteTimeUtc));
        foreach (var file in new DirectoryInfo(full).EnumerateFiles("*", Enumeration))
        {
            if (Planner.PathComparer.Equals(file.Name, SessionMarker.FileName)) continue;
            try { entries.Add(new DiskEntry(file.Name, false, file.Length, file.LastWriteTimeUtc)); }
            catch (IOException) { /* desapareció mientras se leía */ }
        }
        return entries;
    }

    private bool Present() => _connected() && Directory.Exists(_root);

    private void Report(List<(string, long)> gone)
    {
        if (gone.Count > 0) DeletedOutside?.Invoke(gone);
    }

    /// <summary>El engine va a borrar o mover eso (ruta dentro del destino). Llamar a <see cref="Done"/> al terminar.</summary>
    public void Expect(string rel)
    {
        lock (_sync) _expected.Add(rel);
    }

    /// <summary>Terminó lo anunciado con <see cref="Expect"/>.</summary>
    public void Done(string rel)
    {
        lock (_sync) _expected.Remove(rel);
    }

    /// <summary>Bajo el candado. ¿El engine anunció que borraría o movería esa ruta o una que la contiene?</summary>
    private bool Expected(string rel)
    {
        if (_expected.Count == 0) return false;
        for (var r = rel; r.Length > 0; r = ParentOf(r))
            if (_expected.Contains(r)) return true;
        return false;
    }

    /// <summary>Bajo el candado. Lo que estaba en la carpeta y ya no: ficheros, y lo conocido dentro de carpetas que ya no están.</summary>
    private void Compare(string rel, List<DiskEntry> before, List<DiskEntry> now, List<(string, long)> gone)
    {
        var names = now.Select(e => e.Name).ToHashSet(Planner.PathComparer);
        var appeared = now.Where(e => !e.IsFolder && !before.Any(b => Planner.PathComparer.Equals(b.Name, e.Name))).ToList();
        var foldersIn = now.Where(e => e.IsFolder && !before.Any(b => Planner.PathComparer.Equals(b.Name, e.Name))).ToList();
        var foldersGone = before.Count(e => e.IsFolder && !names.Contains(e.Name));
        var renamedFolders = RenamedFolders(rel, before.Where(e => e.IsFolder && !names.Contains(e.Name)).Select(e => e.Name).ToList(),
            foldersIn.Select(e => e.Name).ToList());
        foreach (var e in before)
        {
            if (names.Contains(e.Name)) continue;
            var path = Path.Combine(rel, e.Name);
            if (Expected(path)) continue;   // lo está borrando o moviendo el engine
            if (!e.IsFolder && IsOwn(path)) continue;   // el engine lo acaba de escribir o lo está escribiendo
            if (e.IsFolder)
            {
                // Renombrada en la misma carpeta: es otra carpeta nueva. Lo de dentro no se borró.
                if (!renamedFolders.Contains(e.Name)) FilesUnder(path, gone);
                foreach (var key in _folders.Keys.Where(k => Planner.PathComparer.Equals(k, path) || k.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList())
                    _folders.Remove(key);
                continue;
            }
            if (e.Name.EndsWith(FileWriter.PartialExtension, StringComparison.OrdinalIgnoreCase)) continue;
            // Renombrado en la misma carpeta: aparece otro con el mismo tamaño.
            var renamed = appeared.FindIndex(a => a.Length == e.Length);
            if (renamed >= 0) { appeared.RemoveAt(renamed); continue; }
            gone.Add((path, e.Length));
        }

        // Lo nuevo que no viene del engine: ficheros a la espera de que terminen de copiarse, y carpetas
        // que se leen enseguida (si a la vez se fue otra carpeta, es un renombrado: no hay nada nuevo).
        var now0 = _clock.UtcNow;
        foreach (var e in appeared)
        {
            var path = Path.Combine(rel, e.Name);
            if (e.Name.EndsWith(FileWriter.PartialExtension, StringComparison.OrdinalIgnoreCase) || Expected(path) || IsOwn(path)) continue;
            _arriving[path] = (e.Length, now0);
        }
        if (foldersGone == 0)
            foreach (var f in foldersIn)
            {
                var path = Path.Combine(rel, f.Name);
                if (Expected(path) || IsOwn(path)) continue;
                _fresh.Add(path);
                _toRead.Add(path);
            }
        if (_arriving.Count > 0) _settler ??= Task.Run(SettleAsync);
    }

    /// <summary>Carpetas nuevas desde fuera por leer (fuera del candado, tras la lectura en curso).</summary>
    private readonly List<string> _toRead = [];

    /// <summary>Bajo el candado. ¿Lo escribió (o lo está escribiendo) el engine?</summary>
    private bool IsOwn(string rel)
    {
        if (_ownWrites.TryGetValue(rel, out var at) && _clock.UtcNow - at < OwnWriteWindow) return true;
        return _ownLive(Full(rel));
    }

    /// <summary>
    /// Vigila los ficheros que llegan desde fuera hasta que dejan de crecer; entonces los avisa como
    /// copiados. Si desaparecen antes (copia cancelada) o resultan ser del engine, no se avisan.
    /// </summary>
    private async Task SettleAsync()
    {
        try
        {
            while (!_ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), _ct).ConfigureAwait(false);
                List<(string Rel, long Length, DateTime Since)> check;
                lock (_sync)
                {
                    if (_arriving.Count == 0) { _settler = null; return; }
                    check = [.. _arriving.Select(a => (a.Key, a.Value.Length, a.Value.Since))];
                }
                if (!Present()) { lock (_sync) { _arriving.Clear(); _settler = null; } return; }
                List<(string, long)> done = [];
                foreach (var (rel, length, since) in check)
                {
                    long now;
                    try { var info = new FileInfo(Full(rel)); if (!info.Exists) { Drop(rel); continue; } now = info.Length; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Drop(rel); continue; }
                    lock (_sync)
                    {
                        if (!_arriving.ContainsKey(rel)) continue;
                        if (now != length) { _arriving[rel] = (now, _clock.UtcNow); continue; }
                        if (_clock.UtcNow - since < SettleTime) continue;
                        _arriving.Remove(rel);
                        if (IsOwn(rel) || Expected(rel) || now < MinOutsideCopy) continue;
                        UpdateEntry(rel, now);
                        done.Add((rel, now));
                    }
                }
                if (done.Count > 0) CopiedOutside?.Invoke(done);
            }
        }
        catch (OperationCanceledException) { /* cierre del engine */ }
    }

    private void Drop(string rel)
    {
        lock (_sync) _arriving.Remove(rel);
    }

    /// <summary>Bajo el candado: el tamaño final de un fichero ya conocido en su carpeta.</summary>
    private void UpdateEntry(string rel, long length)
    {
        if (!_folders.TryGetValue(ParentOf(rel), out var f)) return;
        var name = Path.GetFileName(rel);
        f.Entries = [.. f.Entries.Select(e => !e.IsFolder && Planner.PathComparer.Equals(e.Name, name) ? e with { Length = length } : e)];
    }

    /// <summary>Bajo el candado. Los ficheros conocidos dentro de una carpeta (a cualquier profundidad).</summary>
    private void FilesUnder(string rel, List<(string, long)> into, int depth = 0)
    {
        if (depth > 64 || !_folders.TryGetValue(rel, out var f)) return;
        foreach (var e in f.Entries)
        {
            var path = Path.Combine(rel, e.Name);
            if (e.IsFolder) FilesUnder(path, into, depth + 1);
            else if (!e.Name.EndsWith(FileWriter.PartialExtension, StringComparison.OrdinalIgnoreCase)) into.Add((path, e.Length));
        }
    }

    /// <summary>
    /// Bajo el candado. De las carpetas que ya no están en <paramref name="rel"/>, cuáles se renombraron a
    /// una de las nuevas. Se emparejan por contenido (la nueva tiene algo de lo que se conocía de la
    /// vieja); si de una no se conocía nada, se empareja con una nueva que sobre. Así, si en la misma
    /// relectura se borra una carpeta y se renombra otra, no se toma la borrada por la renombrada.
    /// </summary>
    private HashSet<string> RenamedFolders(string rel, List<string> goneNames, List<string> newNames)
    {
        var renamed = new HashSet<string>(Planner.PathComparer);
        if (goneNames.Count == 0 || newNames.Count == 0) return renamed;
        var left = new List<string>(newNames);
        var unknown = new List<string>();
        Dictionary<string, HashSet<string>> contents = new(Planner.PathComparer);
        HashSet<string> ContentOf(string name)
        {
            if (contents.TryGetValue(name, out var c)) return c;
            try { c = ReadDisk(Full(Path.Combine(rel, name))).Select(e => e.Name).ToHashSet(Planner.PathComparer); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { c = []; }
            return contents[name] = c;
        }
        foreach (var name in goneNames)
        {
            var known = _folders.TryGetValue(Path.Combine(rel, name), out var f) ? f.Entries.Select(e => e.Name).ToList() : [];
            if (known.Count == 0) { unknown.Add(name); continue; }
            var match = left.FirstOrDefault(n => known.Any(ContentOf(n).Contains));
            if (match is null) continue;   // no está en ninguna nueva: se borró
            left.Remove(match);
            renamed.Add(name);
        }
        foreach (var name in unknown)
        {
            if (left.Count == 0) break;
            left.RemoveAt(0);
            renamed.Add(name);
        }
        return renamed;
    }

    private static bool Same(List<DiskEntry> a, List<DiskEntry> b) =>
        a.Count == b.Count && a.OrderBy(e => e.Name, StringComparer.Ordinal).SequenceEqual(b.OrderBy(e => e.Name, StringComparer.Ordinal));

    /// <summary>Avisa de la carpeta y de las que la contienen (su tamaño también cambia).</summary>
    private void Changed(string rel)
    {
        var handler = FolderChanged;
        if (handler is null) return;
        for (var r = rel; ; r = ParentOf(r))
        {
            handler(r);
            if (r.Length == 0) break;
        }
    }

    // ───────── lo que hace el engine, sin leer el disco ─────────

    /// <summary>Un fichero entregado: aparece (o se actualiza) en su carpeta, y su .xpart desaparece.</summary>
    public void FileWritten(string fullPath, long length)
    {
        var rel = Path.GetRelativePath(_root, fullPath);
        var parent = ParentOf(rel);
        var name = Path.GetFileName(rel);
        lock (_sync)
        {
            Own(rel);
            if (_folders.TryGetValue(parent, out var f))
            {
                f.Entries = [.. f.Entries.Where(e => !Planner.PathComparer.Equals(e.Name, name)
                    && !(e.Name.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase) && e.Name.EndsWith(FileWriter.PartialExtension, StringComparison.OrdinalIgnoreCase))),
                    new DiskEntry(name, false, length, _clock.UtcNow)];
            }
            // Las carpetas que la copia creó por el camino aparecen en las que ya se conocen.
            for (var child = parent; child.Length > 0; child = ParentOf(child))
            {
                var up = ParentOf(child);
                var childName = Path.GetFileName(child);
                Own(child);
                if (_folders.TryGetValue(up, out var u) && !u.Entries.Any(e => e.IsFolder && Planner.PathComparer.Equals(e.Name, childName)))
                    u.Entries = [.. u.Entries, new DiskEntry(childName, true, 0, _clock.UtcNow)];
            }
        }
        Changed(parent);
    }

    /// <summary>Una carpeta nueva (vacía) creada desde el explorador.</summary>
    public void FolderCreated(string rel)
    {
        var parent = ParentOf(rel);
        lock (_sync)
        {
            if (_folders.TryGetValue(parent, out var f))
                f.Entries = [.. f.Entries, new DiskEntry(Path.GetFileName(rel), true, 0, _clock.UtcNow)];
            _folders[rel] = new Folder { Entries = [], ReadUtc = _clock.UtcNow };
            TrimLocked();
        }
        Changed(parent);
    }

    /// <summary>Borrado: sale de su carpeta, y si era carpeta, se olvida con todo lo de dentro.</summary>
    public void Removed(string rel)
    {
        var parent = ParentOf(rel);
        var name = Path.GetFileName(rel);
        lock (_sync)
        {
            if (_folders.TryGetValue(parent, out var f))
                f.Entries = [.. f.Entries.Where(e => !Planner.PathComparer.Equals(e.Name, name))];
        }
        Forget(rel);
        Changed(parent);
    }

    /// <summary>Renombrado: cambia el nombre en su carpeta y, si es carpeta, lo de dentro pasa a la ruta nueva.</summary>
    public void Renamed(string oldRel, string newRel)
    {
        var parent = ParentOf(oldRel);
        var oldName = Path.GetFileName(oldRel);
        var newName = Path.GetFileName(newRel);
        lock (_sync)
        {
            if (_folders.TryGetValue(parent, out var f))
                f.Entries = [.. f.Entries.Select(e => Planner.PathComparer.Equals(e.Name, oldName) ? e with { Name = newName } : e)];
            foreach (var key in _folders.Keys.Where(k => Planner.PathComparer.Equals(k, oldRel) || k.StartsWith(oldRel + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                var moved = newRel + key[oldRel.Length..];
                _folders[moved] = _folders[key];
                _folders.Remove(key);
            }
        }
        Changed(parent);
    }

    /// <summary>
    /// El sistema avisa de un cambio en <paramref name="name"/> dentro de la carpeta. Si lo acaba de
    /// escribir el engine, ya se sabe; si no, la próxima visita la lee del disco.
    /// </summary>
    public void OutsideChange(string rel, string name)
    {
        // Lo que no se ve en el explorador (partes de copia, la marca, ocultos) no obliga a releer.
        if (name.StartsWith('.') || name.EndsWith(FileWriter.PartialExtension, StringComparison.OrdinalIgnoreCase)
            || Planner.PathComparer.Equals(name, SessionMarker.FileName)) return;
        var path = Path.Combine(rel, name);
        lock (_sync)
        {
            if (_ownWrites.TryGetValue(path, out var at) && _clock.UtcNow - at < OwnWriteWindow) return;
        }
        if (_ownLive(Full(path))) return;   // se está copiando: llegará como entrega
        MarkStale(rel);
        Enqueue(rel, Priority.Revalidate);
    }

    /// <summary>Bajo el candado: anota lo escrito por el engine y olvida lo viejo.</summary>
    private void Own(string rel)
    {
        _arriving.Remove(rel);
        var now = _clock.UtcNow;
        if (_ownWrites.Count > 512)
            foreach (var old in _ownWrites.Where(w => now - w.Value > OwnWriteWindow).Select(w => w.Key).ToList()) _ownWrites.Remove(old);
        _ownWrites[rel] = now;
    }

    /// <summary>Algo de fuera cambió la carpeta: la próxima visita la lee del disco.</summary>
    public void MarkStale(string rel)
    {
        lock (_sync) if (_folders.TryGetValue(rel, out var f)) f.Stale = true;
    }

    private void Forget(string rel)
    {
        lock (_sync)
            foreach (var key in _folders.Keys.Where(k => Planner.PathComparer.Equals(k, rel) || k.StartsWith(rel + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList())
                _folders.Remove(key);
    }

    // ───────── lector de fondo ─────────

    /// <summary>Empieza a conocer el dispositivo sin que nadie lo explore: la raíz y, si se configuró, sus niveles.</summary>
    public void Prime()
    {
        Enqueue("", Priority.Prefetch);
        if (_maxDepth > 0) StartCrawl();
    }

    private void StartCrawl()
    {
        lock (_sync)
        {
            if (_crawlStarted) return;
            _crawlStarted = true;
        }
        Enqueue("", Priority.Crawl);
    }

    private void Enqueue(string rel, Priority priority)
    {
        lock (_sync)
        {
            if (_queued.Contains(rel))
            {
                // Lo que pide el usuario adelanta a lo de fondo.
                if (priority == Priority.Crawl) return;
                var node = _queue.First;
                while (node is not null && !Planner.PathComparer.Equals(node.Value.Rel, rel)) node = node.Next;
                if (node is null || node.Value.Priority <= priority) return;
                _queue.Remove(node);
            }
            else if (priority == Priority.Crawl && _folders.ContainsKey(rel)) return;
            // Adelantar una carpeta que ya se conoce al día no sirve: sería leer el disco por nada.
            else if (priority == Priority.Prefetch && _folders.TryGetValue(rel, out var known) && !known.Stale) return;
            _queued.Add(rel);
            var at = _queue.First;
            while (at is not null && at.Value.Priority <= priority) at = at.Next;
            if (at is null) _queue.AddLast((rel, priority)); else _queue.AddBefore(at, (rel, priority));
            _worker ??= Task.Run(WorkAsync);
        }
        _signal.Release();
    }

    private async Task WorkAsync()
    {
        try
        {
            while (!_ct.IsCancellationRequested)
            {
                await _signal.WaitAsync(_ct).ConfigureAwait(false);
                (string Rel, Priority Priority) next;
                lock (_sync)
                {
                    if (_queue.First is null) continue;
                    next = _queue.First.Value;
                    _queue.RemoveFirst();
                    _queued.Remove(next.Rel);
                    // Se adelantaba, pero mientras esperaba ya la leyó alguien (una visita): no hace falta.
                    if (next.Priority == Priority.Prefetch && _folders.TryGetValue(next.Rel, out var known) && !known.Stale) continue;
                }
                // Desconectado: lo de fondo se deja; al volver, la próxima visita lo pide otra vez.
                if (!_connected())
                {
                    lock (_sync) { _queue.Clear(); _queued.Clear(); _crawlStarted = false; }
                    continue;
                }
                // Mientras el destino escribe, el lector de fondo va despacio para no quitarle velocidad.
                if (_busy()) await Task.Delay(BusyPause, _ct).ConfigureAwait(false);
                lock (_sync) _reading = true;
                try { Read(next.Rel); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* ya no está o no se puede leer */ }
                finally { lock (_sync) _reading = false; }
            }
        }
        catch (OperationCanceledException) { /* cierre del engine */ }
    }
}
