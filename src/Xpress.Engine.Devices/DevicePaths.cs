using Xpress.Engine.Copy;

namespace Xpress.Engine.Devices;

/// <summary>Qué ruta está dentro de qué dispositivo o destino.</summary>
public static class DevicePaths
{
    /// <summary>
    /// ¿Es una carpeta del sistema de ficheros? Un teléfono por MTP tiene raíz <c>mtp://…</c>: sale
    /// en la lista, pero no se puede usar como destino hasta que haya un driver para él.
    /// </summary>
    public static bool IsFolder(string root) => !root.Contains("://", StringComparison.Ordinal);

    /// <summary>¿<paramref name="path"/> es <paramref name="root"/> o está dentro?</summary>
    public static bool IsUnder(string path, string root)
    {
        // «/» y «C:\» ya acaban en separador; el resto, se le añade.
        var r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var prefix = Path.EndsInDirectorySeparator(r) ? r : r + Path.DirectorySeparatorChar;
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return path.Equals(r, cmp) || path.StartsWith(prefix, cmp);
    }

    /// <summary>Destinos cuya carpeta está dentro de ese dispositivo.</summary>
    public static IEnumerable<Target> TargetsIn(IReadOnlyList<Target> targets, string root)
    {
        var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        return targets.Where(t =>
            (Path.TrimEndingDirectorySeparator(t.Root) + Path.DirectorySeparatorChar).StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }
}
