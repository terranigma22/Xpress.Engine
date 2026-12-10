using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// Resultado de cambiar de lector. Si <c>Switched</c> es falso no se cambió nada: <c>Error</c> dice por
/// qué, y <c>Missing</c> lista lo pendiente que no está (o no es igual) en el nuevo origen.
/// </summary>
public sealed record SourceSwitchResult(
    bool Switched,
    string? Error,
    string? FromFolder,
    string ToFolder,
    int Files,
    long Bytes,
    IReadOnlyList<string> Missing)
{
    /// <summary>Código estable de <c>Error</c> (null si se cambió).</summary>
    public MessageCode? ErrorCode { get; init; }
}

/// <summary>Resultado de añadir un ayudante: cuántos de los pendientes tiene.</summary>
public sealed record ReaderHelperResult(bool Added, string? Error, string? Folder, int Files, long Bytes)
{
    /// <summary>Código estable de <c>Error</c> (null si se añadió).</summary>
    public MessageCode? ErrorCode { get; init; }
}

/// <summary>
/// Cambiar de lector: lo pendiente que se lee de un disco pasa a leerse de otro que tiene la misma
/// información, sin perder la cola ni lo ya entregado. El lector sigue siendo el mismo (misma
/// identidad y totales); solo cambia el disco del que lee.
/// </summary>
public sealed partial class CopyEngine
{
    /// <summary>
    /// Pasa todo lo pendiente del lector de <paramref name="volume"/> a <paramref name="toFolder"/>.
    /// Antes comprueba que cada fichero pendiente está en el nuevo origen con el mismo tamaño, en la
    /// misma ruta relativa a la carpeta de origen (que se deduce sola: puede ser la raíz del disco o
    /// cualquier carpeta por encima de lo pendiente). Si falta algo, no cambia nada.
    /// <para>Lo que el lector viejo esté leyendo en ese momento termina de leerse de él; si falla, se
    /// reintenta desde el nuevo. Al acabar ese fichero, el disco viejo queda libre.</para>
    /// </summary>
    public SourceSwitchResult SwitchSource(string volume, string toFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(volume);
        ArgumentException.ThrowIfNullOrWhiteSpace(toFolder);
        toFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(toFolder));

        SourceSwitchResult Fail(MessageCode error, IReadOnlyList<string>? missing = null, string? from = null)
            => new(false, Texts.Get(error), from, toFolder, 0, 0, missing ?? []) { ErrorCode = error };

        if (!Directory.Exists(toFolder)) return Fail(MessageCode.ReaderFolderMissing);

        var volumes = VolumeResolver.Snapshot();
        string VolumeFor(string path) => volumes.VolumeOf(path);
        var toVolume = VolumeFor(toFolder);
        if (Planner.PathComparer.Equals(toVolume, volume)) return Fail(MessageCode.ReaderSameDisk);

        // Lo pendiente de ese lector: en cola, leyéndose, esperando un reintento o fallado sin ser definitivo.
        List<(Transfer T, string Path)> work;
        lock (Sync)
        {
            work = [.. _state.Transfers.Values
                .Concat(_state.Targets.SelectMany(t => t.Work.Failed.Where(f => f.Transient)))
                .Distinct()
                .Where(t => !t.IsCancelled && Planner.PathComparer.Equals(t.Volume, volume))
                .Select(t => (t, t.File.FullPath))];
        }
        if (work.Count == 0) return Fail(MessageCode.ReaderNothingPending);

        // Lo mismo se lee una vez aunque vaya a varios destinos.
        var paths = work.Select(w => w.Path).Distinct(Planner.PathComparer).ToList();
        var (from, to, found, missing) = FindSource(paths, volume, toFolder);
        if (missing.Count > 0) return Fail(MessageCode.ReaderMissingFiles, missing, from);
        toFolder = to;

        Guid readerId;
        int files = 0;
        long bytes = 0;
        lock (Sync)
        {
            foreach (var (t, path) in work)
            {
                // Pudo terminar, cancelarse o moverse mientras se comprobaba el disco nuevo.
                if (t.IsCancelled || !Planner.PathComparer.Equals(t.File.FullPath, path)) continue;
                if (t.IsTerminal && !t.Target.Work.Failed.Contains(t)) continue;
                var info = found[path];
                var queued = t.Queued;
                if (queued) Dequeue(t);
                _state.Release(t);
                var old = t.File.FullPath;
                t.File = t.File with
                {
                    FullPath = info.FullName,
                    VolumeRoot = toVolume,
                    LastWriteUtc = info.LastWriteTimeUtc,
                    DropFolder = t.File.DropFolder is { } drop && Under(drop, from!) ? Moved(drop, from!, toFolder) : toFolder,
                };
                t.Volume = toVolume;
                _state.Use(t);
                _moves.Repoint(old, t.File);   // lo que se mueve sigue al origen nuevo
                if (queued) Enqueue(t);
            }
            foreach (var path in paths)
            {
                files++;
                bytes += found[path].Length;
            }

            var newStats = ReaderStatsFor(toVolume, null);
            newStats.TakeOver(ReaderStatsFor(volume, null));
            readerId = newStats.Id;
            _journal.MarkDirty();
        }
        Kick();
        _hub.Publish(new SourceSwitched(readerId, volume, toVolume, from!, toFolder, files, bytes));
        return new SourceSwitchResult(true, null, from, toFolder, files, bytes, []);
    }

    /// <summary>
    /// Cuántos ficheros lee a la vez el lector de <paramref name="volume"/> (1 a 5), de su disco y de
    /// cada ayudante. Las lecturas de más solo entran para destinos desatendidos. Devuelve el valor puesto.
    /// </summary>
    public int SetReaderParallel(string volume, int parallel)
    {
        var stats = ReaderStatsFor(volume, null);
        stats.Parallel = parallel;
        Kick();
        return stats.Parallel;
    }

    /// <summary>
    /// Añade un ayudante al lector de <paramref name="volume"/>: otro disco con (parte de) la misma
    /// información en <paramref name="folder"/>. La carpeta equivalente se busca sola, como al cambiar
    /// de lector. Basta con que tenga algo de lo pendiente: solo lee lo que tiene igual.
    /// </summary>
    public ReaderHelperResult AddReaderHelper(string volume, string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(volume);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        ReaderHelperResult Fail(MessageCode error) => new(false, Texts.Get(error), null, 0, 0) { ErrorCode = error };

        if (!Directory.Exists(folder)) return Fail(MessageCode.HelperFolderMissing);
        var helperVolume = VolumeResolver.Snapshot().VolumeOf(folder);
        if (Planner.PathComparer.Equals(helperVolume, volume)) return Fail(MessageCode.HelperSameDisk);
        var stats = ReaderStatsFor(volume, null);
        if (stats.Helpers.Any(h => Planner.PathComparer.Equals(h.Volume, helperVolume))) return Fail(MessageCode.HelperAlreadyHelping);

        List<string> paths;
        lock (Sync)
            paths = [.. _state.Transfers.Values
                .Where(t => !t.IsCancelled && !t.IsTerminal && Planner.PathComparer.Equals(t.Volume, volume))
                .Select(t => t.File.FullPath).Distinct(Planner.PathComparer)];
        if (paths.Count == 0) return Fail(MessageCode.ReaderNothingPending);

        var (from, to, found, _) = FindSource(paths, volume, folder);
        if (found.Count == 0) return Fail(MessageCode.HelperHasNothing);

        var helper = new ReaderHelper(from, to, helperVolume, Options.SpeedSamples);
        lock (Sync)
        {
            foreach (var path in paths) helper.Has[path] = found.GetValueOrDefault(path);
            stats.AddHelper(helper);
        }
        Kick();
        return new ReaderHelperResult(true, null, to, found.Count, found.Values.Sum(f => f.Length));
    }

    /// <summary>Quita el ayudante de <paramref name="folder"/> (o de su disco) al lector de <paramref name="volume"/>.</summary>
    public bool RemoveReaderHelper(string volume, string folder)
    {
        var stats = ReaderStatsFor(volume, null);
        var helper = stats.Helpers.FirstOrDefault(h => Planner.PathComparer.Equals(h.ToFolder, Path.TrimEndingDirectorySeparator(folder))
            || Planner.PathComparer.Equals(h.Volume, folder));
        return helper is not null && stats.RemoveHelper(helper);
    }

    /// <summary>
    /// Pausa el lector de <paramref name="volume"/>: no empieza a leer ningún fichero nuevo. Lo que
    /// ya lee termina y los destinos escriben lo que tienen; los demás lectores siguen. La pausa es de
    /// la sesión: sigue aunque el lector se quede sin trabajo o se cambie de lector.
    /// Devuelve si cambió algo (false si ya estaba pausado).
    /// </summary>
    public bool PauseReader(string volume)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(volume);
        var stats = ReaderStatsFor(volume, null);
        if (stats.Paused) return false;
        stats.Paused = true;
        return true;
    }

    /// <summary>Continúa el lector de <paramref name="volume"/>. Devuelve si cambió algo (false si no estaba pausado).</summary>
    public bool ResumeReader(string volume)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(volume);
        var stats = ReaderStatsFor(volume, null);
        if (!stats.Paused) return false;
        stats.Paused = false;
        Kick();
        return true;
    }

    /// <summary>
    /// Cancela todo lo pendiente que se lee de <paramref name="volume"/> (en cola, leyéndose o
    /// esperando un reintento), para todos sus destinos. No toca nada más: los demás lectores y lo ya
    /// copiado siguen igual. Devuelve cuántas transferencias canceló.
    /// </summary>
    public int CancelReader(string volume)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(volume);
        List<long> ids;
        lock (Sync)
            ids = [.. _state.Transfers.Values
                .Where(t => !t.IsTerminal && !t.IsCancelled && Planner.PathComparer.Equals(t.Volume, volume))
                .Select(t => t.Id)];
        CancelAll(ids);
        return ids.Count;
    }

    /// <summary>
    /// Busca la carpeta de origen cuyo contenido está en <paramref name="toFolder"/>: primero la carpeta
    /// común de lo pendiente y luego sus padres hasta la raíz del disco. Devuelve la primera en la que
    /// está todo, o la que más encontró con lo que falta.
    /// </summary>
    private static (string From, string To, Dictionary<string, FileInfo> Found, List<string> Missing) FindSource(
        List<string> paths, string volume, string toFolder)
    {
        (string From, string To, Dictionary<string, FileInfo> Found, List<string> Missing)? best = null;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(volume));
        var froms = new List<string>();
        for (var from = CommonFolder(paths); from is not null; from = Parent(from, root)) froms.Add(from);

        // Primero tal cual (lo de D:\Series está en G:\Series); si no, la misma carpeta más abajo en
        // el nuevo (D:\Series en G:\Copias\Series).
        var tries = froms.Select(f => (From: f, To: toFolder)).ToList();
        var names = froms.Where(f => !Planner.PathComparer.Equals(f, root))
            .Select(f => (From: f, Name: Path.GetFileName(f))).ToList();
        var common = froms[0];
        foreach (var dir in FoldersUnder(toFolder, depth: 4, limit: 5000))
        {
            foreach (var (f, name) in names)
                if (Planner.PathComparer.Equals(Path.GetFileName(dir), name)) tries.Add((f, dir));
            // La carpeta común puede estar dentro con otro nombre (D:\ entero en G:\Copias).
            tries.Add((common, dir));
        }

        var sample = paths.Take(8).ToList();
        foreach (var (from, to) in tries.Distinct())
        {
            // Descarte rápido: si no está ninguno de los primeros, esta pareja no es.
            if (!sample.Any(p => File.Exists(Moved(p, from, to)))) continue;
            var found = new Dictionary<string, FileInfo>(Planner.PathComparer);
            var missing = new List<string>();
            foreach (var path in paths)
            {
                var info = new FileInfo(Moved(path, from, to));
                long length;
                try { var old = new FileInfo(path); length = old.Exists ? old.Length : -1; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { length = -1; }
                // Si el viejo ya no está, vale lo que se planificó (no hay con qué comparar mejor).
                if (info.Exists && (length < 0 || info.Length == length)) found[path] = info;
                else missing.Add(Path.GetRelativePath(from, path));
            }
            if (missing.Count == 0) return (from, to, found, missing);
            if (best is null || found.Count > best.Value.Found.Count) best = (from, to, found, missing);
        }
        return best ?? (root, toFolder, [], [.. paths]);
    }

    /// <summary>Carpetas dentro de <paramref name="folder"/>, por niveles, con un tope para no recorrer un disco entero.</summary>
    private static IEnumerable<string> FoldersUnder(string folder, int depth, int limit)
    {
        var level = new List<string> { folder };
        var seen = 0;
        for (var d = 0; d < depth && level.Count > 0; d++)
        {
            var next = new List<string>();
            foreach (var dir in level)
            {
                string[] subs;
                try { subs = Directory.GetDirectories(dir, "*", ExplorerPaths.Enumeration); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                foreach (var sub in subs)
                {
                    if (++seen > limit) yield break;
                    yield return sub;
                    next.Add(sub);
                }
            }
            level = next;
        }
    }

    private static string? CommonFolder(List<string> paths)
    {
        var common = Path.GetDirectoryName(paths[0]);
        foreach (var path in paths.Skip(1))
            while (common is not null && !Under(path, common)) common = Path.GetDirectoryName(common);
        return common is null ? null : Path.TrimEndingDirectorySeparator(common);
    }

    /// <summary>La carpeta de arriba, sin salir del disco.</summary>
    private static string? Parent(string folder, string root)
    {
        if (Planner.PathComparer.Equals(Path.TrimEndingDirectorySeparator(folder), root)) return null;
        var parent = Path.GetDirectoryName(folder);
        return parent is null ? null : Path.TrimEndingDirectorySeparator(parent);
    }

    private static bool Under(string path, string folder)
    {
        var f = Path.TrimEndingDirectorySeparator(folder);
        return path.Length > f.Length && path.StartsWith(f, StringComparison.OrdinalIgnoreCase)
            && (path[f.Length] == Path.DirectorySeparatorChar || f.EndsWith(Path.DirectorySeparatorChar))
            || Planner.PathComparer.Equals(Path.TrimEndingDirectorySeparator(path), f);
    }

    private static string Moved(string path, string from, string to)
        => Path.GetFullPath(Path.Combine(to, Path.GetRelativePath(from, path)));
}
