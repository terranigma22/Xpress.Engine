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
            delivered = target.Deliveries.Paths.ToHashSet(Planner.PathComparer);
        }
        // Lo que hay en el disco: de la memoria del explorador si se tiene, o leído ahora. Una carpeta
        // que aún no existe se puede abrir si tiene copias en cola dentro.
        var rel = Path.GetRelativePath(root, dir) is "." ? "" : Path.GetRelativePath(root, dir);
        var index = IndexFor(target);
        List<DiskEntry> disk;
        var fromCache = false;
        try
        {
            disk = index is not null ? index.Get(rel, out fromCache)
                : Directory.Exists(dir) ? DeviceIndex.ReadDisk(dir)
                : throw new DirectoryNotFoundException("La carpeta ya no existe.");
        }
        catch (DirectoryNotFoundException) when (live.Count > 0) { disk = []; }
        var liveByPath = new Dictionary<string, (EntryState State, double Progress, long Length)>(Planner.PathComparer);
        foreach (var l in live) liveByPath[l.Path] = (l.State, l.Progress, l.Length);

        string Rel(string full) => Path.GetRelativePath(root, full);
        var entries = new Dictionary<string, BrowseEntry>(Planner.PathComparer);

        var memo = new Dictionary<string, long?>(Planner.PathComparer);
        foreach (var e in disk)
        {
            var name = e.Name;
            var file = Path.Combine(dir, name);
            if (e.IsFolder)
            {
                var (items, size) = index?.Info(Path.Combine(rel, name), memo) ?? (null, null);
                entries[name] = new BrowseEntry(name, Rel(file), true, 0, e.LastWriteUtc, EntryState.None, 0, 0, 0, items, size);
                continue;
            }
            if (file.EndsWith(FileWriter.PartialExtension, PathCase))
            {
                // El .xpart de una copia viva se ve como su fichero; el que quedó huérfano, aparte.
                if (live.Any(l => file.StartsWith(l.Path + ".", PathCase))) continue;
                entries[name] = new BrowseEntry(name, Rel(file), false, e.Length, e.LastWriteUtc, EntryState.Partial, 0, 0, 0);
                continue;
            }
            var (state, progress) = liveByPath.TryGetValue(file, out var l2) ? (l2.State, l2.Progress)
                : failed.Contains(file) ? (EntryState.Failed, 0d)
                : delivered.Contains(Rel(file)) ? (EntryState.Delivered, 0d)
                : (EntryState.None, 0d);
            entries[name] = new BrowseEntry(name, Rel(file), false, e.Length, e.LastWriteUtc, state, progress, 0, 0);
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
        return new FolderListing(rel, ordered, free, total) { FromCache = fromCache };
    }

    internal FolderWatch Watch(Target target, string folder)
    {
        EnsureConnected(target);
        var dir = ExplorerPath(target, folder, allowRoot: true);
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException("La carpeta ya no existe.");
        var root = Path.GetFullPath(target.Root);
        var rel = Path.GetRelativePath(root, dir) is "." ? "" : Path.GetRelativePath(root, dir);
        var index = IndexFor(target);
        var watch = new FolderWatch(rel, dir, Options.WatchFolders,
            onChange: name => index?.OutsideChange(rel, name),
            onDispose: w => { lock (target.Watches) target.Watches.Remove(w); });
        lock (target.Watches) target.Watches.Add(watch);
        return watch;
    }

    /// <summary>
    /// La memoria del explorador de ese destino (se crea al explorarlo). Null si está desactivada.
    /// Si el dispositivo volvió en otra ruta, se empieza de cero.
    /// </summary>
    /// <summary>
    /// Con <see cref="EngineOptions.RecordOutsideDeletes"/>: cada destino conectado mantiene su índice
    /// (solo hasta la profundidad configurada) para saber qué hay. No se vigila el volumen entero:
    /// solo las carpetas que el explorador está mirando tienen watcher (<see cref="Watch"/>), y lo
    /// demás se nota al releer. Así el indexado nunca compite con la copia. Lo llama el bucle de
    /// reconexión cada segundo.
    /// </summary>
    private void WatchDevices(ISet<Target> alive)
    {
        if (!Options.ExplorerCache) return;
        List<Target> all;
        lock (Sync) all = [.. _targets];
        foreach (var target in all)
        {
            if (!target.IsConnected || !alive.Contains(target))
            {
                // Desconectado: se suelta el lector de fondo y lo que sabía (puede volver en otra ruta).
                DeviceIndex? index;
                lock (Sync) { index = target.Index; target.Index = null; }
                index?.Dispose();
                continue;
            }
            IndexFor(target)?.Prime();
        }
    }

    /// <summary>Motivo en el historial de lo que se borró sin el engine.</summary>
    public const string OutsideDeleteReason = "Borrado fuera de la app";

    /// <summary>Motivo en el historial de lo que se copió al destino sin el engine.</summary>
    public const string OutsideCopyReason = "Copiado fuera de la app";

    private DeviceIndex? IndexFor(Target target)
    {
        if (!Options.ExplorerCache) return null;
        DeviceIndex? old = null;
        DeviceIndex? result;
        lock (Sync)
        {
            var depth = target.IndexDepth;
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.Root));
            if (depth == IndexDepth.Off)
            {
                old = target.Index;
                target.Index = null;
                result = null;
            }
            else if (target.Index is { } current
                && Planner.PathComparer.Equals(current.Root, root)
                && current.Depth == depth)
            {
                result = current;
            }
            else
            {
                old = target.Index;
                result = BuildIndex(target, root, depth);
                target.Index = result;
            }
        }
        // Fuera del candado: el lector de fondo del índice viejo se para sin bloquear al engine.
        old?.Dispose();
        return result;
    }

    /// <summary>Bajo <see cref="Sync"/>: crea la memoria del explorador y la engancha a sus eventos.</summary>
    private DeviceIndex BuildIndex(Target target, string root, IndexDepth depth)
    {
        var index = new DeviceIndex(Clock, root, depth, Options.ExplorerCacheMaxFolders,
            connected: () => target.IsConnected && target.RootExists,
            busy: () => { lock (Sync) return _transfers.Values.Any(t => t.Target == target && t.Writing); },
            ownLive: full =>
            {
                var inside = WithSeparator(full);
                lock (Sync)
                    return _transfers.Values.Any(t => t.Target == target && !t.IsTerminal
                        && (Planner.PathComparer.Equals(t.DestinationPath, full) || t.DestinationPath.StartsWith(inside, PathCase)));
            },
            _shutdown.Token);
        // Lo que cambia en una carpeta se avisa a quien la mira (y a las que la contienen, por su tamaño).
        index.FolderChanged += folder =>
        {
            lock (target.Watches)
                foreach (var w in target.Watches)
                    if (Planner.PathComparer.Equals(w.Folder, folder)) w.Bump();
        };
        if (Options.RecordOutsideDeletes)
            index.DeletedOutside += gone =>
            {
                // Un aviso tardío puede referirse a una ruta que el engine ya volvió a copiar: lo que
                // vuelve a estar en el disco no se olvida. Se mira fuera del candado (es disco).
                var root = target.Root;
                var back = gone.Where(g => File.Exists(Path.Combine(root, g.Rel))).Select(g => g.Rel).ToHashSet(Planner.PathComparer);
                lock (Sync)
                    foreach (var (rel, length) in gone)
                    {
                        if (back.Contains(rel) || _activeDestinations.ContainsKey(Path.GetFullPath(Path.Combine(root, rel)))) continue;
                        // Ya no está: una tirada nueva lo vuelve a copiar y deja de contar en el dispositivo.
                        target.Deliveries.Forget(rel);
                        _history.Device(target, HistoryEvent.Deleted, rel, "", length, OutsideDeleteReason);
                        _hub.Publish(new FileDeleted(0, target.Id, rel, length));
                    }
            };
        if (Options.RecordOutsideCopies)
        {
            index.MinOutsideCopy = Options.OutsideCopyMinBytes;
            index.CopiedOutside += arrived =>
            {
                lock (Sync)
                    foreach (var (rel, length) in arrived)
                        _history.Device(target, HistoryEvent.Copied, rel, "", length, OutsideCopyReason);
            };
        }
        return index;
    }

    /// <summary>
    /// Cambia la profundidad de indexado de un destino en caliente: se suelta el índice viejo y se
    /// empieza otro con la nueva. No toca el trabajo ni la E/S de la copia.
    /// </summary>
    internal void SetIndexDepth(Target target, IndexDepth depth)
    {
        DeviceIndex? old;
        bool recreate;
        lock (Sync)
        {
            if (!_targets.Contains(target) || target.IndexDepth == depth) return;
            target.IndexDepth = depth;
            old = target.Index;
            target.Index = null;
            recreate = depth != IndexDepth.Off && target.IsConnected;
        }
        old?.Dispose();
        if (recreate) IndexFor(target)?.Prime();
    }

    internal string CreateFolder(Target target, string folder, string name)
    {
        EnsureConnected(target);
        var dir = ExplorerPath(target, folder, allowRoot: true);
        var full = Path.Combine(dir, ValidName(name));
        if (Directory.Exists(full) || File.Exists(full)) throw new IOException($"Ya existe «{name.Trim()}».");
        Directory.CreateDirectory(full);
        var created = Path.GetRelativePath(Path.GetFullPath(target.Root), full);
        IndexFor(target)?.FolderCreated(created);
        return created;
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

        var root = Path.GetFullPath(target.Root);
        var oldRel = Path.GetRelativePath(root, full);
        var newRel = Path.GetRelativePath(root, to);
        var index = IndexFor(target);
        index?.Expect(oldRel);
        index?.Expect(newRel);
        try
        {
            if (isFolder) Directory.Move(full, to);
            else File.Move(full, to);
            index?.Renamed(oldRel, newRel);
        }
        finally { index?.Done(oldRel); index?.Done(newRel); }

        // Lo entregado sigue siendo lo entregado, con su ruta nueva.
        lock (Sync) target.Deliveries.RenamePrefix(oldRel, newRel, PathCase);
        return newRel;
    }

    internal DeleteResult Delete(Target target, IEnumerable<string> paths, IProgress<DeleteProgress>? progress = null)
    {
        EnsureConnected(target);
        var root = Path.GetFullPath(target.Root);
        var items = paths.Select(p => ExplorerPath(target, p, allowRoot: false)).Distinct(Planner.PathComparer).ToList();
        return WhileDeleting(target, items, () => DeleteCore(target, root, items, progress));
    }

    /// <summary>
    /// Ejecuta un borrado en el destino: se niega sin hacer nada si algo de <paramref name="items"/> se
    /// está copiando o espera turno. Mientras dura, el planificador no decide nada para este destino: si
    /// no, podría omitir un fichero «idéntico» que se borra justo después, o el borrado quitaría una copia nueva.
    /// </summary>
    private T WhileDeleting<T>(Target target, IReadOnlyList<string> items, Func<T> work)
    {
        lock (Sync)
        {
            foreach (var full in items) ThrowIfBusy(target, full);
            target.DeletesRunning++;
            target.DeletesDone ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try
        {
            return work();
        }
        finally
        {
            TaskCompletionSource? done = null;
            lock (Sync)
            {
                if (--target.DeletesRunning == 0)
                {
                    done = target.DeletesDone;
                    target.DeletesDone = null;
                }
            }
            done?.TrySetResult();   // fuera del candado
        }
    }

    private DeleteResult DeleteCore(Target target, string root, List<string> items, IProgress<DeleteProgress>? progress)
    {
        // Lo que se va a borrar no es «borrado fuera de la app» aunque se note antes de terminar.
        var expecting = IndexFor(target);
        foreach (var full in items) expecting?.Expect(Path.GetRelativePath(root, full));

        var deleted = new List<(string Full, long Length)>();
        var failed = new List<(string Path, string Reason)>();
        // Primero lo que hay (todo lo de dentro de cada carpeta, también lo oculto): así se sabe el total.
        var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        var filesOf = items.ToDictionary(full => full,
            full => Directory.Exists(full) ? Directory.EnumerateFiles(full, "*", all).ToList() : [], Planner.PathComparer);
        var total = filesOf.Values.Sum(f => f.Count) + items.Count(f => !Directory.Exists(f));
        var done = 0;
        long freed = 0;
        progress?.Report(new DeleteProgress(0, total, 0));
        void DeleteFile(string file)
        {
            try
            {
                Io.OnDelete(file);
                var info = new FileInfo(file);
                // Ya no está: otro lo borró entre contar y borrar. En macOS, en discos FAT/exFAT, al borrar
                // un fichero el sistema borra con él su «._fichero» (AppleDouble). No es un fallo.
                if (!info.Exists) { progress?.Report(new DeleteProgress(++done, total, freed)); return; }
                var length = info.Length;
                if (info.IsReadOnly) info.IsReadOnly = false;
                info.Delete();
                deleted.Add((file, length));
                freed += length;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                // Desapareció justo ahora (mismo caso): tampoco es un fallo.
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed.Add((Path.GetRelativePath(root, file), $"No se pudo borrar: {e.Message}"));
            }
            progress?.Report(new DeleteProgress(++done, total, freed));
        }
        foreach (var full in items)
        {
            if (Directory.Exists(full))
            {
                // Todo lo de dentro, también lo oculto: es la carpeta lo que se borra.
                var before = failed.Count;
                foreach (var file in filesOf[full]) DeleteFile(file);
                if (failed.Count > before) continue;   // la carpeta se queda con lo que no se pudo borrar
                try { Directory.Delete(full, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    failed.Add((Path.GetRelativePath(root, full), $"No se pudo borrar: {e.Message}"));
                }
            }
            else if (File.Exists(full)) DeleteFile(full);
            else
            {
                failed.Add((Path.GetRelativePath(root, full), "Ya no existe."));
                progress?.Report(new DeleteProgress(++done, total, freed));
            }
        }

        // La memoria del explorador olvida lo borrado (lo que no se pudo borrar se relee al visitarlo).
        if (IndexFor(target) is { } index)
            foreach (var full in items)
            {
                var rel = Path.GetRelativePath(root, full);
                if (!Directory.Exists(full) && !File.Exists(full)) index.Removed(rel);
                else index.MarkStale(Path.GetDirectoryName(rel) ?? "");
                index.Done(rel);
            }

        lock (Sync)
        {
            foreach (var (full, length) in deleted)
            {
                var rel = Path.GetRelativePath(root, full);
                // Ya no está en el dispositivo: deja de contar, y una tirada nueva lo vuelve a copiar.
                target.Deliveries.Forget(rel);
                _history.Device(target, HistoryEvent.Deleted, rel, "", length);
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
        if (IsBusy(target, full)) throw new InvalidOperationException($"Se está copiando «{Path.GetFileName(full)}»: cancélalo antes.");
    }

    /// <summary>Hay trabajo vivo en esa ruta (o dentro, si es carpeta). Bajo <see cref="Sync"/>.</summary>
    private bool IsBusy(Target target, string full)
    {
        var inside = WithSeparator(full);
        return _transfers.Values.Any(t => t.Target == target && !t.IsTerminal
            && (Planner.PathComparer.Equals(t.DestinationPath, full)
                || t.DestinationPath.StartsWith(inside, PathCase)
                || full.StartsWith(t.DestinationPath + ".", PathCase) && full.EndsWith(FileWriter.PartialExtension, PathCase)));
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
