namespace Xpress.Copy.Internal;

/// <summary>Convierte un <see cref="Source"/> en la lista de ficheros a copiar.</summary>
internal static class Planner
{
    private static readonly EnumerationOptions Enumeration = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        // Por defecto se saltan ocultos y de sistema (Thumbs.db, desktop.ini, .DS_Store...).
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    public static List<SourceFile> Expand(Source source, Structure structure)
    {
        var files = new List<SourceFile>();
        foreach (var item in source.Items)
        {
            var full = Path.GetFullPath(item);
            if (File.Exists(full))
            {
                files.Add(Describe(full, Path.GetFileName(full)));
            }
            else if (Directory.Exists(full))
            {
                var root = Path.TrimEndingDirectorySeparator(full);
                var folderName = Path.GetFileName(root);
                foreach (var path in Directory.EnumerateFiles(root, "*", Enumeration))
                {
                    var relative = structure switch
                    {
                        Structure.FilesOnly => Path.GetFileName(path),
                        _ => Path.Combine(folderName, Path.GetRelativePath(root, path)),
                    };
                    files.Add(Describe(path, relative));
                }
            }
            else
            {
                throw new FileNotFoundException($"No existe el origen '{item}'.", item);
            }
        }

        files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));
        return files;
    }

    private static SourceFile Describe(string path, string relative)
    {
        var info = new FileInfo(path);
        return new SourceFile(info.FullName, relative, info.Length, info.LastWriteTimeUtc);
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
