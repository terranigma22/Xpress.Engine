namespace Xpress.Engine.Copy.Internal;

/// <summary>Lo que hace la propia app (copiar, crear, borrar, renombrar) se apunta sin leer el disco.</summary>
internal sealed partial class DeviceIndex
{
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
        // Primero si se está copiando y después si ya se entregó: el engine marca la copia como
        // terminada y apunta su entrega aquí en el mismo paso (bajo su candado). En este orden, una
        // copia que termina entre las dos preguntas sale en la segunda; al revés, se colaba como
        // cambio de fuera y la carpeta se releía sin motivo.
        if (_ownLive(Full(path))) return;   // se está copiando: llegará como entrega
        lock (_sync)
        {
            if (_ownWrites.TryGetValue(path, out var at) && _clock.UtcNow - at < OwnWriteWindow) return;
        }
        // El sistema puede avisar tarde o dos veces (en macOS, hasta de lo escrito justo antes de
        // empezar a vigilar). Si lo que hay en el disco es lo que ya se sabe, no hay nada que releer.
        if (Unchanged(rel, name)) return;
        MarkStale(rel);
        Enqueue(rel, Priority.Revalidate);
    }

    /// <summary>
    /// Lo avisado sigue igual que en la memoria: existe, y si es un fichero, con el mismo tamaño y
    /// fecha. Mira solo esa entrada (no relee la carpeta). Ante la duda, no es igual.
    /// </summary>
    private bool Unchanged(string rel, string name)
    {
        DiskEntry? known;
        lock (_sync)
        {
            if (!_folders.TryGetValue(rel, out var f) || f.Stale) return false;
            known = f.Entries.FirstOrDefault(e => Planner.PathComparer.Equals(e.Name, name));
        }
        if (known is null) return false;
        try
        {
            var full = Full(Path.Combine(rel, name));
            if (known.IsFolder) return Directory.Exists(full);
            var info = new FileInfo(full);
            return info.Exists && info.Length == known.Length && info.LastWriteTimeUtc == known.LastWriteUtc;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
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
}
