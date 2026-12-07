namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Dice en qué volumen está una ruta (<c>D:\</c>, <c>\\servidor\carpeta\</c>, o el punto de
/// montaje en macOS y Linux). Es información del sistema de ficheros, no del dispositivo: el engine
/// sigue sin saber qué es un USB. Todo lo que se lee de un mismo volumen pasa por un único lector.
/// </summary>
internal static class Volumes
{
    /// <summary>Puntos de montaje actuales, del más largo al más corto (solo Unix).</summary>
    public static IReadOnlyList<string> Mounts()
    {
        if (OperatingSystem.IsWindows()) return [];
        try
        {
            return [.. DriveInfo.GetDrives()
                .Select(d => d.RootDirectory.FullName)
                .Distinct(StringComparer.Ordinal)
                .OrderByDescending(m => m.Length)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ["/"];
        }
    }

    /// <summary>Volumen de una ruta completa.</summary>
    public static string Of(string fullPath, IReadOnlyList<string> mounts)
    {
        if (OperatingSystem.IsWindows())
            return Path.GetPathRoot(fullPath) ?? fullPath;

        foreach (var mount in mounts)
        {
            if (mount == "/") return mount;
            var root = Path.TrimEndingDirectorySeparator(mount);
            if (fullPath.Equals(root, StringComparison.Ordinal)
                || fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                return mount;
        }
        return "/";
    }
}
