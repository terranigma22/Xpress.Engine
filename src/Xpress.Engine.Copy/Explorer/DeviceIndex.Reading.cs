namespace Xpress.Engine.Copy.Internal;

/// <summary>Leer lo que hay: de la memoria si está fresca, o del disco, con tamaños por carpeta.</summary>
internal sealed partial class DeviceIndex
{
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
            throw _texts.Error(m => new DirectoryNotFoundException(m), MessageCode.FolderGone);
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
}
