namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Calcula y hace lo que sobra o está fuera de sitio en un destino frente a lo tirado
/// (<see cref="CopyMode.Differences"/>, <see cref="CopyMode.Mirror"/>, <see cref="CopyMode.Sync"/>).
/// Solo mira dentro del alcance: la carpeta que cada carpeta tirada ocupa en el destino.
/// </summary>
internal static class SyncPlanner
{
    // En el destino tampoco se miran ocultos ni de sistema: lo que no se copia nunca se borra.
    private static readonly EnumerationOptions Enumeration = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    public sealed record Work(
        string Root,
        IReadOnlyList<string> Scopes,          // rutas completas
        IReadOnlyList<(string Path, long Length)> Delete,
        IReadOnlyList<(string From, string To, long Length)> Move,
        IReadOnlyList<SourceFile> Copy,
        IReadOnlyList<string> Expected,        // destinos de todos los ficheros tirados
        Reason? Refused);

    /// <summary>
    /// Lo que habría que hacer en un destino. <paramref name="busy"/>: rutas que otro trabajo está
    /// escribiendo (no se tocan). No cambia nada en el disco.
    /// </summary>
    public static Work Compute(IReadOnlyList<string> paths, IReadOnlyList<SourceFile> files, string root,
        Structure structure, CopyOptions options, Func<string, string> volumeOf, Func<string, bool> busy, bool copyEmpty, Texts texts)
    {
        var scopes = new List<string>();
        foreach (var path in paths)
        {
            var full = Path.GetFullPath(path);
            if (!Directory.Exists(full)) continue;   // un fichero suelto no da alcance
            var drop = Path.TrimEndingDirectorySeparator(full);
            // Dónde iría un fichero que estuviera justo dentro de la carpeta tirada: su carpeta es el alcance.
            var probe = new SourceFile(Path.Combine(drop, "probe"), 0, default, volumeOf(drop), drop);
            var scope = Path.GetDirectoryName(StructureResolver.Relative(probe, structure, options.OnlyFiles));
            if (string.IsNullOrEmpty(scope))
                return Refuse(root, texts.Reason(ReasonCode.RootScope));
            var scopeFull = Path.GetFullPath(Path.Combine(root, scope));
            if (!scopes.Contains(scopeFull, Planner.PathComparer)) scopes.Add(scopeFull);
        }

        var expected = new Dictionary<string, SourceFile>(Planner.PathComparer);
        foreach (var file in files)
            expected[Path.GetFullPath(Path.Combine(root, StructureResolver.Relative(file, structure, options.OnlyFiles)))] = file;

        // Lo que sobra: está en el alcance y no es el destino de ningún fichero tirado.
        var extra = new List<(string Path, long Length)>();
        foreach (var scope in scopes.Where(Directory.Exists))
        {
            foreach (var path in Directory.EnumerateFiles(scope, "*", Enumeration))
            {
                if (expected.ContainsKey(path) || IsOwn(path) || busy(path)) continue;
                long length;
                try { length = new FileInfo(path).Length; }
                catch (IOException) { continue; }
                extra.Add((path, length));
            }
        }

        // Lo que falta o cambió (la copia normal lo hará; con Diferencias no se copia nada).
        var missing = expected
            .Where(e => !busy(e.Key) && (e.Value.Length > 0 || copyEmpty)
                && !Planner.IsIdentical(e.Value, e.Key, options.IdenticalTolerance))
            .ToList();

        var moves = new List<(string From, string To, long Length)>();
        if (options.Mode == CopyMode.Sync)
        {
            // Un fichero con el mismo nombre y tamaño que falta en otro sitio se mueve allí en vez de copiarse.
            var wanted = missing
                .Where(e => !File.Exists(e.Key))
                .GroupBy(e => (Name: Path.GetFileName(e.Key).ToUpperInvariant(), e.Value.Length))
                .ToDictionary(g => g.Key, g => new Queue<string>(g.Select(e => e.Key)));
            foreach (var (path, length) in extra.ToList())
            {
                if (!wanted.TryGetValue((Path.GetFileName(path).ToUpperInvariant(), length), out var to) || to.Count == 0) continue;
                moves.Add((path, to.Dequeue(), length));
                extra.Remove((path, length));
            }
            var moved = moves.Select(m => m.To).ToHashSet(Planner.PathComparer);
            missing.RemoveAll(e => moved.Contains(e.Key));
        }

        var copy = options.Mode == CopyMode.Differences ? [] : missing.Select(e => e.Value).ToList();
        return new Work(root, scopes, extra, moves, copy, [.. expected.Keys], null);
    }

    private static Work Refuse(string root, Reason reason) => new(root, [], [], [], [], [], reason);

    /// <summary>Ficheros del propio engine: el .xpart de una copia a medias y la marca de sesión.</summary>
    private static bool IsOwn(string path) =>
        path.EndsWith(FileWriter.PartialExtension, StringComparison.OrdinalIgnoreCase)
        || Planner.PathComparer.Equals(Path.GetFileName(path), SessionMarker.FileName);

    /// <summary>Mueve y borra. Devuelve lo hecho y lo que falló (ruta completa y motivo).</summary>
    public static (List<(string From, string To, long Length)> Moved, List<(string Path, long Length)> Deleted, List<(string Path, Reason Reason)> Failed)
        Apply(Work work, Texts texts)
    {
        var moved = new List<(string, string, long)>();
        var deleted = new List<(string, long)>();
        var failed = new List<(string, Reason)>();
        foreach (var (from, to, length) in work.Move)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(from, to, overwrite: false);
                moved.Add((from, to, length));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed.Add((from, texts.Reason(ReasonCode.MoveFailed, e.Message)));
            }
        }
        foreach (var (path, length) in work.Delete)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Exists && info.IsReadOnly) info.IsReadOnly = false;
                File.Delete(path);
                deleted.Add((path, length));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed.Add((path, texts.Reason(ReasonCode.DeleteFailed, e.Message)));
            }
        }
        // Las carpetas que quedaron vacías dentro del alcance (el alcance se queda).
        foreach (var scope in work.Scopes.Where(Directory.Exists))
        {
            try
            {
                var folders = Directory.EnumerateDirectories(scope, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                    .OrderByDescending(d => d.Length).ToList();
                foreach (var folder in folders)
                {
                    try { if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* se queda: no es un fallo del fichero */ }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* el dispositivo se fue */ }
        }
        return (moved, deleted, failed);
    }
}
