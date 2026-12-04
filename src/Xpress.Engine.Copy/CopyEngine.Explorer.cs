using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// Explorar un destino: lo que hay en una carpeta con el estado de cada fichero para el engine, y
/// las operaciones del explorador (carpeta nueva, renombrar, borrar). Nunca toca lo que se está
/// copiando ni la raíz del dispositivo, ni sale de ella.
/// </summary>
public sealed partial class CopyEngine
{
    private static readonly EnumerationOptions ExplorerEnumeration = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    private const StringComparison PathCase = StringComparison.OrdinalIgnoreCase;

    internal FolderListing Browse(Target target, string folder)
    {
        EnsureConnected(target);
        var dir = ExplorerPath(target, folder, allowRoot: true);
        var prefix = WithSeparator(dir);
        var root = Path.GetFullPath(target.Root);

        // Lo que el engine sabe de este destino, copiado bajo el candado; la E/S va fuera.
        List<(string Path, EntryState State, double Progress, long Length)> live;
        HashSet<string> failed, delivered;
        lock (Sync)
        {
            live = [.. _transfers.Values
                .Where(t => t.Target == target && !t.IsTerminal && t.DestinationPath.StartsWith(prefix, PathCase))
                .Select(t => (t.DestinationPath,
                    t.Writing ? EntryState.Copying : EntryState.Queued,
                    t.Writing && t.File.Length > 0 ? Math.Clamp((double)t.BytesWritten / t.File.Length, 0, 1) : 0,
                    t.File.Length))];
            failed = target.Failed.Where(t => t.DestinationPath.StartsWith(prefix, PathCase))
                .Select(t => t.DestinationPath).ToHashSet(Planner.PathComparer);
            delivered = target.Delivered.Keys.ToHashSet(Planner.PathComparer);
        }
        // Una carpeta que aún no existe se puede abrir si tiene copias en cola dentro.
        var exists = Directory.Exists(dir);
        if (!exists && live.Count == 0) throw new DirectoryNotFoundException("La carpeta ya no existe.");
        var liveByPath = new Dictionary<string, (EntryState State, double Progress, long Length)>(Planner.PathComparer);
        foreach (var l in live) liveByPath[l.Path] = (l.State, l.Progress, l.Length);

        string Rel(string full) => Path.GetRelativePath(root, full);
        var entries = new Dictionary<string, BrowseEntry>(Planner.PathComparer);

        foreach (var sub in exists ? Directory.EnumerateDirectories(dir, "*", ExplorerEnumeration) : [])
        {
            var name = Path.GetFileName(sub);
            entries[name] = new BrowseEntry(name, Rel(sub), true, 0, Directory.GetLastWriteTimeUtc(sub), EntryState.None, 0, 0, 0);
        }
        foreach (var file in exists ? Directory.EnumerateFiles(dir, "*", ExplorerEnumeration) : [])
        {
            var name = Path.GetFileName(file);
            if (Planner.PathComparer.Equals(name, SessionMarker.FileName)) continue;
            FileInfo info;
            try { info = new FileInfo(file); _ = info.Length; }
            catch (IOException) { continue; }
            if (file.EndsWith(FileWriter.PartialExtension, PathCase))
            {
                // El .xpart de una copia viva se ve como su fichero; el que quedó huérfano, aparte.
                if (live.Any(l => file.StartsWith(l.Path + ".", PathCase))) continue;
                entries[name] = new BrowseEntry(name, Rel(file), false, info.Length, info.LastWriteTimeUtc, EntryState.Partial, 0, 0, 0);
                continue;
            }
            var (state, progress) = liveByPath.TryGetValue(file, out var l2) ? (l2.State, l2.Progress)
                : failed.Contains(file) ? (EntryState.Failed, 0d)
                : delivered.Contains(Rel(file)) ? (EntryState.Delivered, 0d)
                : (EntryState.None, 0d);
            entries[name] = new BrowseEntry(name, Rel(file), false, info.Length, info.LastWriteTimeUtc, state, progress, 0, 0);
        }

        // Lo que aún no está en el disco: ficheros en cola aquí, y carpetas que van a aparecer.
        void Count(string path, bool isFailed)
        {
            var rest = path[prefix.Length..];
            var cut = rest.IndexOf(Path.DirectorySeparatorChar);
            if (cut < 0) return;
            var name = rest[..cut];
            var entry = entries.TryGetValue(name, out var e) ? e
                : new BrowseEntry(name, Rel(prefix + name), true, 0, default, EntryState.None, 0, 0, 0);
            entries[name] = isFailed ? entry with { Failed = entry.Failed + 1 } : entry with { Pending = entry.Pending + 1 };
        }
        foreach (var l in live)
        {
            var rest = l.Path[prefix.Length..];
            if (rest.Contains(Path.DirectorySeparatorChar)) Count(l.Path, false);
            else if (!entries.ContainsKey(rest))
                entries[rest] = new BrowseEntry(rest, Rel(l.Path), false, l.Length, default, l.State, l.Progress, 0, 0);
        }
        foreach (var f in failed) Count(f, true);

        long free = -1, total = -1;
        try { var drive = new DriveInfo(target.Root); free = drive.AvailableFreeSpace; total = drive.TotalSize; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }

        var ordered = entries.Values
            .OrderByDescending(e => e.IsFolder)
            .ThenBy(e => e.Name, NaturalComparer.Instance)
            .ToList();
        return new FolderListing(Path.GetRelativePath(root, dir) is "." ? "" : Path.GetRelativePath(root, dir), ordered, free, total);
    }

    internal string CreateFolder(Target target, string folder, string name)
    {
        EnsureConnected(target);
        var dir = ExplorerPath(target, folder, allowRoot: true);
        var full = Path.Combine(dir, ValidName(name));
        if (Directory.Exists(full) || File.Exists(full)) throw new IOException($"Ya existe «{name.Trim()}».");
        Directory.CreateDirectory(full);
        return Path.GetRelativePath(Path.GetFullPath(target.Root), full);
    }

    internal string Rename(Target target, string path, string newName)
    {
        EnsureConnected(target);
        var full = ExplorerPath(target, path, allowRoot: false);
        var to = Path.Combine(Path.GetDirectoryName(full)!, ValidName(newName));
        lock (Sync) ThrowIfBusy(target, full);
        var isFolder = Directory.Exists(full);
        if (!isFolder && !File.Exists(full)) throw new FileNotFoundException("Ya no existe.");
        var onlyCase = Planner.PathComparer.Equals(full, to);
        if (!onlyCase && (Directory.Exists(to) || File.Exists(to))) throw new IOException($"Ya existe «{newName.Trim()}».");

        if (isFolder) Directory.Move(full, to);
        else File.Move(full, to);

        // Lo entregado sigue siendo lo entregado, con su ruta nueva.
        var root = Path.GetFullPath(target.Root);
        var oldRel = Path.GetRelativePath(root, full);
        var newRel = Path.GetRelativePath(root, to);
        lock (Sync)
        {
            foreach (var key in target.Delivered.Keys.ToList())
            {
                if (!(Planner.PathComparer.Equals(key, oldRel) || key.StartsWith(oldRel + Path.DirectorySeparatorChar, PathCase))) continue;
                var moved = newRel + key[oldRel.Length..];
                var entry = target.Delivered[key];
                target.Delivered.Remove(key);
                target.Delivered[moved] = entry with { RelativePath = moved };
            }
        }
        return newRel;
    }

    internal DeleteResult Delete(Target target, IEnumerable<string> paths)
    {
        EnsureConnected(target);
        var root = Path.GetFullPath(target.Root);
        var items = paths.Select(p => ExplorerPath(target, p, allowRoot: false)).Distinct(Planner.PathComparer).ToList();
        lock (Sync) foreach (var full in items) ThrowIfBusy(target, full);

        var deleted = new List<(string Full, long Length)>();
        var failed = new List<(string Path, string Reason)>();
        void DeleteFile(string file)
        {
            try
            {
                var info = new FileInfo(file);
                var length = info.Length;
                if (info.IsReadOnly) info.IsReadOnly = false;
                info.Delete();
                deleted.Add((file, length));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed.Add((Path.GetRelativePath(root, file), $"No se pudo borrar: {e.Message}"));
            }
        }
        foreach (var full in items)
        {
            if (Directory.Exists(full))
            {
                // Todo lo de dentro, también lo oculto: es la carpeta lo que se borra.
                var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
                var before = failed.Count;
                foreach (var file in Directory.EnumerateFiles(full, "*", all).ToList()) DeleteFile(file);
                if (failed.Count > before) continue;   // la carpeta se queda con lo que no se pudo borrar
                try { Directory.Delete(full, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    failed.Add((Path.GetRelativePath(root, full), $"No se pudo borrar: {e.Message}"));
                }
            }
            else if (File.Exists(full)) DeleteFile(full);
            else failed.Add((Path.GetRelativePath(root, full), "Ya no existe."));
        }

        lock (Sync)
        {
            foreach (var (full, length) in deleted)
            {
                var rel = Path.GetRelativePath(root, full);
                // Ya no está en el dispositivo: una tirada nueva lo vuelve a copiar y «Clonar lista» no lo cuenta.
                target.Delivered.Remove(rel);
                LogSync(target, HistoryEvent.Deleted, rel, "", length);
                _hub.Publish(new FileDeleted(0, target.Id, rel, length));
            }
        }
        return new DeleteResult(deleted.Count, deleted.Sum(d => d.Length), failed);
    }

    private static void EnsureConnected(Target target)
    {
        if (!target.IsConnected || !target.RootExists) throw new InvalidOperationException("El dispositivo no está conectado.");
    }

    /// <summary>Hay trabajo vivo en esa ruta (o dentro, si es carpeta). Bajo <see cref="Sync"/>.</summary>
    private void ThrowIfBusy(Target target, string full)
    {
        var inside = WithSeparator(full);
        var busy = _transfers.Values.Any(t => t.Target == target && !t.IsTerminal
            && (Planner.PathComparer.Equals(t.DestinationPath, full)
                || t.DestinationPath.StartsWith(inside, PathCase)
                || full.StartsWith(t.DestinationPath + ".", PathCase) && full.EndsWith(FileWriter.PartialExtension, PathCase)));
        if (busy) throw new InvalidOperationException($"Se está copiando «{Path.GetFileName(full)}»: cancélalo antes.");
    }

    /// <summary>
    /// Ruta completa de una ruta dentro del destino. Rechaza rutas absolutas, «..» y todo lo que
    /// salga del dispositivo; sin <paramref name="allowRoot"/>, también la raíz.
    /// </summary>
    private static string ExplorerPath(Target target, string? relative, bool allowRoot)
    {
        relative ??= "";
        if (Path.IsPathRooted(relative)) throw new ArgumentException("La ruta debe ser dentro del dispositivo.");
        var parts = relative.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p is "." or "..")) throw new ArgumentException("Ruta no válida.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.Root));
        var full = Path.GetFullPath(Path.Combine([root, .. parts]));
        if (Planner.PathComparer.Equals(Path.TrimEndingDirectorySeparator(full), root))
            return allowRoot ? root : throw new InvalidOperationException("La raíz del dispositivo no se toca.");
        if (!full.StartsWith(WithSeparator(root), PathCase)) throw new ArgumentException("La ruta debe ser dentro del dispositivo.");
        return full;
    }

    /// <summary>La ruta con un separador al final (una raíz como <c>D:\</c> ya lo tiene).</summary>
    private static string WithSeparator(string path) =>
        Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;

    private static string ValidName(string? name)
    {
        name = name?.Trim() ?? "";
        if (name.Length == 0) throw new ArgumentException("Falta el nombre.");
        if (name is "." or ".." || name.IndexOfAny(['/', '\\']) >= 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException($"Nombre no válido: «{name}».");
        return name;
    }
}
