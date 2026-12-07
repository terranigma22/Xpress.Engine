namespace Xpress.Engine.Server.Services;

/// <summary>Rutas dentro de un destino o de un dispositivo, sin dejar salir de él.</summary>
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

    /// <summary>¿<paramref name="path"/> es <paramref name="root"/> o está dentro?</summary>
    public static bool IsUnder(string path, string root)
    {
        // «/» y «C:\» ya acaban en separador; el resto, se le añade.
        var r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var prefix = Path.EndsInDirectorySeparator(r) ? r : r + Path.DirectorySeparatorChar;
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return path.Equals(r, cmp) || path.StartsWith(prefix, cmp);
    }
}
