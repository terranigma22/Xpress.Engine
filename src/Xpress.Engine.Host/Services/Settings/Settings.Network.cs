namespace Xpress.Engine.Host.Services;

// Carpetas de red registradas por el usuario (\\servidor\recurso o un recurso ya montado).
public sealed partial class Settings
{
    public List<string> NetworkShares { get; set; } = [];

    /// <summary>Las carpetas de red registradas (copia: se puede leer desde otro hilo).</summary>
    public IReadOnlyList<string> NetworkShareList()
    {
        lock (_sync) return [.. NetworkShares];
    }

    /// <summary>Registra una carpeta de red. Devuelve el error (en español) o null si todo fue bien.</summary>
    public string? AddNetworkShare(string? path)
    {
        var clean = path?.Trim() ?? "";
        if (clean.Length == 0) return "Escribe la ruta de la carpeta de red.";
        if (clean.Contains("://", StringComparison.Ordinal))
            return OperatingSystem.IsWindows()
                ? @"Escribe la ruta como \\servidor\recurso."
                : "Monta antes el recurso en el sistema y escribe la carpeta donde quedó (por ejemplo /Volumes/recurso).";
        if (!Path.IsPathFullyQualified(clean)) return "La ruta tiene que ser completa.";
        clean = Path.TrimEndingDirectorySeparator(clean);
        // Al arrastrar puede llegar un fichero: solo valen carpetas.
        if (File.Exists(clean)) return "Eso es un fichero: arrastra o escribe una carpeta.";
        lock (_sync)
        {
            if (NetworkShares.Contains(clean, StringComparer.OrdinalIgnoreCase)) return "Esa carpeta de red ya está registrada.";
            NetworkShares.Add(clean);
            Save();
        }
        return null;
    }

    /// <summary>Quita una carpeta de red registrada. False si no estaba.</summary>
    public bool RemoveNetworkShare(string? path)
    {
        var clean = Path.TrimEndingDirectorySeparator(path?.Trim() ?? "");
        lock (_sync)
        {
            if (NetworkShares.RemoveAll(s => string.Equals(s, clean, StringComparison.OrdinalIgnoreCase)) == 0) return false;
            Save();
            return true;
        }
    }
}
