namespace Xpress.Engine.Copy.Internal;

/// <summary>Notar lo que cambia fuera de la app: borrados, copias y carpetas renombradas.</summary>
internal sealed partial class DeviceIndex
{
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
}
