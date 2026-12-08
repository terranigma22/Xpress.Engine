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
        var volumes = VolumeResolver.Snapshot();
        string VolumeFor(string path) => volumes.VolumeOf(path);
        var files = Planner.Expand(list, VolumeFor, FileFilter, Texts);
        return [.. from.Distinct().Select(target => PlanRemovalFor(target, files, options))];
    }

    private RemovalPlan PlanRemovalFor(Target target, List<SourceFile> files, CopyOptions options)
    {
        if (!target.Driver.Capabilities.FileSystem)
            return new RemovalPlan(target.Id, target.Root, [], [], 0, [], Texts.Format(MessageCode.DriverNoFileSystem, target.Root)) { RefusedCode = MessageCode.DriverNoFileSystem };
        if (!target.IsConnected || !target.RootExists)
            return new RemovalPlan(target.Id, target.Root, [], [], 0, [], Texts.Get(MessageCode.DeviceNotConnected)) { RefusedCode = MessageCode.DeviceNotConnected };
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
            || path.StartsWith(folder + Path.DirectorySeparatorChar, ExplorerPaths.PathCase)
            || path.StartsWith(folder + Path.AltDirectorySeparatorChar, ExplorerPaths.PathCase);
    }

    private static int Depth(string relative) => relative.Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar);
}
