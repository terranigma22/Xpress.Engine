namespace Xpress.Engine.Host.Services;

/// <summary>Rutas dentro de un destino, sin dejar salir de él.</summary>
public static class TargetPaths
{
    /// <summary>Ruta completa de algo dentro del destino, o null si sale de él.</summary>
    public static string? Inside(Target target, string? relative)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.Root));
        if (string.IsNullOrWhiteSpace(relative)) return root;
        if (Path.IsPathRooted(relative) || relative.Split('/', '\\').Any(p => p == "..")) return null;
        var full = Path.GetFullPath(Path.Combine(root, relative));
        return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
    }
}
