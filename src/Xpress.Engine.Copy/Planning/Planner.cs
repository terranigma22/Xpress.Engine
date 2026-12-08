using System.IO.Enumeration;

namespace Xpress.Engine.Copy.Internal;

/// <summary>Convierte las rutas a copiar en la lista de ficheros.</summary>
internal static class Planner
{
    // Qué se salta lo decide el filtro (IFileFilter), no el sistema.
    private static readonly EnumerationOptions Enumeration = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
    };

    /// <summary>
    /// Recorre lo tirado. Cada fichero guarda de dónde viene (volumen y carpeta tirada); la ruta en
    /// cada destino la decide después su estructura (<see cref="StructureResolver"/>).
    /// </summary>
    public static List<SourceFile> Expand(IEnumerable<string> items, Func<string, string> volumeOf, IFileFilter filter, Texts texts)
    {
        var files = new List<SourceFile>();
        foreach (var item in items)
        {
            var full = Path.GetFullPath(item);
            if (File.Exists(full))
            {
                files.Add(Describe(full, volumeOf(full), dropFolder: null));
            }
            else if (Directory.Exists(full))
            {
                var root = Path.TrimEndingDirectorySeparator(full);
                var volume = volumeOf(root);
                foreach (var path in FilesIn(root, filter))
                    files.Add(Describe(path, volume, root));
            }
            else
            {
                throw texts.Error(m => new FileNotFoundException(m, item), MessageCode.SourceNotFound, item);
            }
        }
        return files;
    }

    /// <summary>Los ficheros de una carpeta y sus subcarpetas que deja pasar el filtro.</summary>
    private static IEnumerable<string> FilesIn(string root, IFileFilter filter) =>
        new FileSystemEnumerable<string>(root, (ref entry) => entry.ToFullPath(), Enumeration)
        {
            ShouldIncludePredicate = (ref entry) => !entry.IsDirectory
                && filter.IncludeFile(entry.ToFullPath(), entry.Attributes, entry.Length),
            ShouldRecursePredicate = (ref entry) => filter.IncludeFolder(entry.ToFullPath(), entry.Attributes),
        };

    /// <summary>Vuelve a leer tamaño y fecha del origen (al empezar cada intento).</summary>
    public static SourceFile Refresh(SourceFile file)
    {
        var info = new FileInfo(file.FullPath);
        if (!info.Exists)
        {
            // Si tampoco está la raíz de su volumen (una carpeta de red caída), no se fue el fichero:
            // no se llega al origen. Espera a que vuelva sin gastar intentos.
            if (!Directory.Exists(file.VolumeRoot)) throw new ReasonIOException(ReasonCode.SourceUnavailable);
            throw new ReasonIOException(ReasonCode.SourceGone, file.FullPath);
        }
        return file with { Length = info.Length, LastWriteUtc = info.LastWriteTimeUtc };
    }

    /// <summary>Lanza si el origen cambió respecto a lo que se empezó a copiar.</summary>
    public static void EnsureUnchanged(SourceFile file)
    {
        var info = new FileInfo(file.FullPath);
        if (!info.Exists || info.Length != file.Length || info.LastWriteTimeUtc != file.LastWriteUtc)
            throw new ReasonIOException(ReasonCode.SourceChanged);
    }

    /// <summary>Rutas comparadas sin distinguir mayúsculas: FAT y exFAT tampoco las distinguen.</summary>
    public static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

    private static SourceFile Describe(string path, string volumeRoot, string? dropFolder)
    {
        var info = new FileInfo(path);
        return new SourceFile(info.FullName, info.Length, info.LastWriteTimeUtc, volumeRoot, dropFolder);
    }

    /// <summary>True si el destino ya tiene ese fichero con el mismo tamaño y fecha (± tolerancia).</summary>
    public static bool IsIdentical(SourceFile file, string destination, TimeSpan tolerance)
    {
        var info = new FileInfo(destination);
        return info.Exists
            && info.Length == file.Length
            && (info.LastWriteTimeUtc - file.LastWriteUtc).Duration() <= tolerance;
    }

    /// <summary>Espacio libre del volumen que contiene <paramref name="root"/>, o null si no se sabe.</summary>
    public static long? FreeSpace(string root)
    {
        try
        {
            DriveInfo? best = null;
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady) continue;
                var mount = drive.RootDirectory.FullName;
                if (!root.StartsWith(mount, OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) continue;
                if (best is null || mount.Length > best.RootDirectory.FullName.Length) best = drive;
            }
            return best?.AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
