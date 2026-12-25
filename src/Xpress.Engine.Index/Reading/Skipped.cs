using System.Text;

namespace Xpress.Engine.Index.Reading;

/// <summary>Lo que nadie busca: lo oculto y lo del sistema.</summary>
internal static class Skipped
{
    private static readonly byte[][] _names = [.. new[] { "$RECYCLE.BIN", "System Volume Information", "FOUND.000", "lost+found" }.Select(Encoding.UTF8.GetBytes)];

    /// <summary>No entra, por sus atributos de Windows. Un enlace a una carpeta no es una carpeta: entrar en él repetiría lo de otro sitio, o no acabaría nunca.</summary>
    public static bool IsMarked(FileAttributes attributes, bool isFolder) =>
        (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || isFolder && IsLink(attributes);

    public static bool IsLink(FileAttributes attributes) => (attributes & FileAttributes.ReparsePoint) != 0;

    /// <summary>No entra en el índice, por su nombre. Un <c>.xpart</c> es un fichero a medio copiar.</summary>
    public static bool IsName(ReadOnlySpan<byte> name)
    {
        if (name.StartsWith("."u8) || name.EndsWith(".xpart"u8))
        {
            return true;
        }

        foreach (var one in _names)
        {
            if (Ascii.EqualsIgnoreCase(name, one))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsName(string name) => IsName(Encoding.UTF8.GetBytes(name));

    /// <summary>Las carpetas en las que no se entra desde otra: las del sistema, y los demás discos que cuelgan de esta.</summary>
    public static HashSet<string> Folders()
    {
        IEnumerable<string> system = OperatingSystem.IsWindows()
            ? [.. new[]
              {
                  Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                  Environment.SpecialFolder.CommonApplicationData,
              }.Select(Environment.GetFolderPath)]
            : ["/System", "/Library", "/private", "/usr", "/bin", "/sbin", "/lib", "/lib64", "/etc", "/var", "/opt", "/cores", "/dev", "/proc", "/sys", "/run", "/boot"];
        var disks = DriveInfo.GetDrives().Select(d => Path.TrimEndingDirectorySeparator(d.Name));
        return new HashSet<string>([.. system, .. disks], OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
    }
}
