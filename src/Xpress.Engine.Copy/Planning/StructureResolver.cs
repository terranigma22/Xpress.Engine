namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Ruta de un fichero dentro de un destino según la estructura. Misma fórmula que el Copier de la
/// suite (<c>FileMetadata._GetPathToWrite</c>): lo tirado se trata igual sea fichero o carpeta.
/// Ejemplo, tirando <c>E:\Peliculas\Accion\Saga</c> (con <c>2001\x.mkv</c>):
///   Estructura → Peliculas\Accion\Saga\2001\x.mkv · Carpetas → Saga\2001\x.mkv · Ficheros → x.mkv
///   Personalizada → Xpress_Copy\Saga\2001\x.mkv · Sin estructura → Saga\2001\x.mkv
///   Carpeta superior → Accion\Saga\2001\x.mkv
/// </summary>
internal static class StructureResolver
{
    public static string Relative(SourceFile file, Structure structure, bool onlyFiles)
    {
        var relative = Resolve(file, structure, onlyFiles);
        return structure.Base.Length == 0 ? relative : Path.Combine(structure.Base, relative);
    }

    private static string Resolve(SourceFile file, Structure structure, bool onlyFiles)
    {
        // El clic derecho fuerza «Ficheros», salvo con Carpeta personalizada (que se respeta).
        if (onlyFiles && structure.Mode is not (StructureMode.CustomFolder or StructureMode.Inside)) return file.Name;

        return structure.Mode switch
        {
            StructureMode.Preserve => FromVolumeRoot(file),
            StructureMode.KeepFolder => KeepFolder(file),
            StructureMode.OnlyFiles => file.Name,
            StructureMode.CustomFolder => Path.Combine(structure.Folder!, onlyFiles ? file.Name : KeepFolder(file)),
            StructureMode.NoStructure => file.DropFolder is null ? file.Name : KeepFolder(file),
            StructureMode.TopFolder => Join(Parent(file), KeepFolder(file)),
            StructureMode.Inside => Path.Combine(structure.Folder!, onlyFiles || file.DropFolder is null ? file.Name : KeepFolder(file)),
            _ => FromVolumeRoot(file),
        };
    }

    /// <summary>«Estructura»: todo el camino desde la raíz del volumen de origen.</summary>
    private static string FromVolumeRoot(SourceFile file) => Path.GetRelativePath(file.VolumeRoot, file.FullPath);

    /// <summary>
    /// «Carpetas»: si se tiró una carpeta, esa carpeta y lo que hay dentro; si se tiró un fichero,
    /// la carpeta en la que estaba (ninguna si estaba en la raíz del volumen).
    /// </summary>
    private static string KeepFolder(SourceFile file)
    {
        if (file.DropFolder is null)
            return Join(NameUnlessRoot(Path.GetDirectoryName(file.FullPath), file.VolumeRoot), file.Name);
        var drop = Path.TrimEndingDirectorySeparator(file.DropFolder);
        return Join(NameUnlessRoot(drop, file.VolumeRoot), Path.GetRelativePath(drop, file.FullPath));
    }

    /// <summary>
    /// La carpeta que contiene a lo tirado: la madre de la carpeta tirada, o la abuela del fichero
    /// tirado. Ninguna si esa carpeta es la raíz del volumen.
    /// </summary>
    private static string Parent(SourceFile file)
    {
        var of = file.DropFolder is null ? Path.GetDirectoryName(file.FullPath) : Path.TrimEndingDirectorySeparator(file.DropFolder);
        // Lo tirado ya está en la raíz del volumen: no hay nada por encima.
        if (of is null || IsSame(of, file.VolumeRoot)) return "";
        return NameUnlessRoot(Path.GetDirectoryName(of), file.VolumeRoot);
    }

    private static string NameUnlessRoot(string? folder, string volumeRoot)
    {
        if (string.IsNullOrEmpty(folder) || IsSame(folder, volumeRoot)) return "";
        return Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
    }

    private static bool IsSame(string a, string b) =>
        Planner.PathComparer.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b));

    private static string Join(string folder, string rest) => folder.Length == 0 ? rest : Path.Combine(folder, rest);
}
