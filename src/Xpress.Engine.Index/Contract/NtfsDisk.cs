namespace Xpress.Engine.Index;

/// <summary>Los discos de Windows que guardan todos sus nombres en una tabla y apuntan lo que cambia.</summary>
internal static class NtfsDisk
{
    /// <summary>Esa ruta es la raíz de uno. Una carpeta suelta no: su disco tiene la tabla, pero leerla entera por ella no compensa.</summary>
    public static bool Is(string path)
    {
        if (!OperatingSystem.IsWindows() || Path.GetPathRoot(path) is not { Length: 3 } root || Path.TrimEndingDirectorySeparator(path) != Path.TrimEndingDirectorySeparator(root))
        {
            return false;
        }

        try
        {
            var drive = new DriveInfo(root);
            return drive.DriveType is DriveType.Fixed or DriveType.Removable && drive.IsReady && drive.DriveFormat == "NTFS";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
