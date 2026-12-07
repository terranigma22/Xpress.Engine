using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// Quitar tirando: lo contrario de una tirada. Con lo mismo que se tiraría (rutas y opciones), quita
/// de cada destino los ficheros que esa tirada habría dejado allí, solo si son el mismo fichero
/// (tamaño y fecha, la regla de <see cref="CopyOptions.IdenticalTolerance"/>). Lo distinto se deja.
/// </summary>
public sealed partial class CopyEngine
{
    /// <summary>
    /// Lo que quitaría de cada destino, sin tocar nada: para confirmar antes, porque borrar no se
    /// deshace. Recorre el origen y el destino: llamar fuera del hilo de la interfaz.
    /// </summary>
    public IReadOnlyList<RemovalPlan> PlanRemoval(IEnumerable<string> paths, IEnumerable<Target> from, CopyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var list = paths.ToList();
        var mounts = VolumeOf is null ? Volumes.Mounts() : [];
        string VolumeFor(string path) => VolumeOf?.Invoke(path) ?? Volumes.Of(path, mounts);
        var files = Planner.Expand(list, VolumeFor);
        return [.. from.Distinct().Select(target => PlanRemovalFor(target, files, options))];
    }

    private static RemovalPlan PlanRemovalFor(Target target, List<SourceFile> files, CopyOptions options)
    {
        if (!target.IsConnected || !target.RootExists)
            return new RemovalPlan(target.Id, target.Root, [], [], 0, [], "El dispositivo no está conectado.");
        var structure = StructureFor(options, target);
        var root = Path.GetFullPath(target.Root);
        // La carpeta donde cae la tirada (la del explorador, o la base de la estructura) no es de la
        // tirada: se queda aunque se vacíe. Solo se quitan las carpetas que la tirada habría creado.
        var kept = Path.Combine(structure.Base, structure.Mode == StructureMode.Inside ? structure.Folder! : "");
        var remove = new List<SyncFile>();
        var different = new List<SyncFile>();
        var folders = new HashSet<string>(Planner.PathComparer);
        var missing = 0;
        foreach (var file in files)
        {
            var relative = StructureResolver.Relative(file, structure, options.OnlyFiles);
            var full = Path.GetFullPath(Path.Combine(root, relative));
            var info = new FileInfo(full);
            if (!info.Exists) { missing++; continue; }
            if (!Planner.IsIdentical(file, full, options.IdenticalTolerance))
            {
                different.Add(new SyncFile(relative, info.Length));
                continue;
            }
            remove.Add(new SyncFile(relative, info.Length));
            for (var dir = Path.GetDirectoryName(relative); !string.IsNullOrEmpty(dir) && !Contains(dir, kept); dir = Path.GetDirectoryName(dir))
                folders.Add(dir);
        }
        // De la más honda hacia arriba: así una carpeta se vacía antes de mirar la que la contiene.
        var order = folders.OrderByDescending(Depth).ThenBy(d => d, Planner.PathComparer).ToList();
        return new RemovalPlan(target.Id, target.Root, remove, different, missing, order, null);
    }

    /// <summary><paramref name="folder"/> es <paramref name="path"/> o la contiene.</summary>
    private static bool Contains(string folder, string path)
    {
        folder = Path.TrimEndingDirectorySeparator(folder);
        path = Path.TrimEndingDirectorySeparator(path);
        return Planner.PathComparer.Equals(folder, path)
            || path.StartsWith(folder + Path.DirectorySeparatorChar, PathCase)
            || path.StartsWith(folder + Path.AltDirectorySeparatorChar, PathCase);
    }

    private static int Depth(string relative) => relative.Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar);

    internal DeleteResult RemoveDropped(Target target, RemovalPlan plan, IProgress<DeleteProgress>? progress)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.TargetId != target.Id || !Planner.PathComparer.Equals(Path.GetFullPath(plan.Root), Path.GetFullPath(target.Root)))
            throw new ArgumentException("El plan es de otro destino.", nameof(plan));
        if (plan.Refused is not null) throw new InvalidOperationException(plan.Refused);
        EnsureConnected(target);
        var root = Path.GetFullPath(target.Root);
        var items = plan.Remove.Select(f => ExplorerPath(target, f.Path, allowRoot: false)).Distinct(Planner.PathComparer).ToList();
        return WhileDeleting(target, items, () =>
        {
            var result = DeleteCore(target, root, items, progress);
            RemoveEmptyFolders(target, root, plan.Folders);
            return result;
        });
    }

    /// <summary>
    /// Quita las carpetas que se quedaron vacías. Vacía es sin nada más que ficheros ocultos o de
    /// sistema (.DS_Store, Thumbs.db, desktop.ini, los «._» de macOS), que tampoco se copian.
    /// Nunca la raíz, nunca una carpeta con algo dentro ni una en la que se esté copiando.
    /// </summary>
    private void RemoveEmptyFolders(Target target, string root, IReadOnlyList<string> folders)
    {
        var index = IndexFor(target);
        foreach (var relative in folders)
        {
            string full;
            try { full = ExplorerPath(target, relative, allowRoot: false); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { continue; }   // no es una carpeta que se pueda tocar
            if (!Directory.Exists(full)) continue;
            lock (Sync) if (IsBusy(target, full)) continue;
            try
            {
                if (Directory.EnumerateDirectories(full).Any()) continue;
                var junk = Directory.EnumerateFiles(full).ToList();
                if (junk.Any(f => (File.GetAttributes(f) & (FileAttributes.Hidden | FileAttributes.System)) == 0
                    && !Path.GetFileName(f).StartsWith('.'))) continue;
                foreach (var file in junk)
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
                Directory.Delete(full);
                var rel = Path.GetRelativePath(root, full);
                index?.Removed(rel);
                index?.MarkStale(Path.GetDirectoryName(rel) ?? "");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Se queda la carpeta: no es lo que se tiró, y un fallo aquí no tumba lo ya quitado.
                index?.MarkStale(Path.GetRelativePath(root, full));
            }
        }
    }
}
