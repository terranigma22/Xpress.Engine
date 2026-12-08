namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Rutas del explorador: todo lo que se pide va dentro del dispositivo, nunca su raíz (salvo para
/// mirar) ni fuera de él.
/// </summary>
internal static class ExplorerPaths
{
    /// <summary>Cómo se comparan las rutas de un destino.</summary>
    public const StringComparison PathCase = StringComparison.OrdinalIgnoreCase;

    /// <summary>Lo que el explorador muestra al recorrer: sin ocultos ni de sistema.</summary>
    public static readonly EnumerationOptions Enumeration = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    /// <summary>Lanza si el dispositivo no está, o si no es una carpeta de este equipo (de momento, el explorador solo sabe de carpetas).</summary>
    public static void EnsureConnected(Target target, Texts texts)
    {
        if (!target.Driver.Capabilities.FileSystem)
            throw texts.Error(m => new NotSupportedException(m), MessageCode.DriverNoFileSystem, target.Root);
        if (!target.IsConnected || !target.RootExists) throw texts.Error(m => new InvalidOperationException(m), MessageCode.DeviceNotConnected);
    }

    /// <summary>
    /// Ruta completa de una ruta dentro del destino. Rechaza rutas absolutas, «..» y todo lo que
    /// salga del dispositivo; sin <paramref name="allowRoot"/>, también la raíz.
    /// </summary>
    public static string Resolve(Target target, string? relative, bool allowRoot, Texts texts)
    {
        relative ??= "";
        if (Path.IsPathRooted(relative)) throw texts.Error(m => new ArgumentException(m), MessageCode.PathOutsideDevice);
        var parts = relative.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p is "." or "..")) throw texts.Error(m => new ArgumentException(m), MessageCode.InvalidPath);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.Root));
        var full = Path.GetFullPath(Path.Combine([root, .. parts]));
        if (Planner.PathComparer.Equals(Path.TrimEndingDirectorySeparator(full), root))
            return allowRoot ? root : throw texts.Error(m => new InvalidOperationException(m), MessageCode.RootUntouchable);
        if (!full.StartsWith(WithSeparator(root), PathCase)) throw texts.Error(m => new ArgumentException(m), MessageCode.PathOutsideDevice);
        return full;
    }

    /// <summary>La ruta con un separador al final (una raíz como <c>D:\</c> ya lo tiene).</summary>
    public static string WithSeparator(string path) =>
        Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;

    /// <summary>La ruta de una carpeta relativa a la raíz: «» para la propia raíz.</summary>
    public static string RelativeFolder(string root, string dir) =>
        Path.GetRelativePath(root, dir) is "." ? "" : Path.GetRelativePath(root, dir);

    /// <summary>Un nombre de fichero o carpeta válido, sin separadores ni «..».</summary>
    public static string ValidName(string? name, Texts texts)
    {
        name = name?.Trim() ?? "";
        if (name.Length == 0) throw texts.Error(m => new ArgumentException(m), MessageCode.NameMissing);
        if (name is "." or ".." || name.IndexOfAny(['/', '\\']) >= 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw texts.Error(m => new ArgumentException(m), MessageCode.InvalidName, name);
        return name;
    }
}
