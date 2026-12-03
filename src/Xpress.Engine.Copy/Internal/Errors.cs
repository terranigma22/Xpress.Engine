namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Clasifica errores de E/S. Los "definitivos" fallan sin reintentar: repetir la copia escribiría
/// GB que van a fallar igual. Se decide por el código de error, nunca por el tipo de dispositivo.
/// </summary>
internal static class Errors
{
    // Windows (HResult = 0x8007xxxx con el código Win32 en los 16 bits bajos).
    private const int ErrorHandleDiskFull = 39;   // ERROR_HANDLE_DISK_FULL
    private const int ErrorDiskFull = 112;        // ERROR_DISK_FULL
    private const int ErrorInvalidName = 123;     // ERROR_INVALID_NAME
    private const int ErrorFileTooLarge = 223;    // ERROR_FILE_TOO_LARGE

    // Unix (.NET pone el errno en HResult). ENOSPC y EFBIG valen lo mismo en Linux y macOS.
    private const int Efbig = 27;
    private const int Enospc = 28;

    /// <summary>Mensaje para el cliente si el error es definitivo; null si merece reintento.</summary>
    public static string? Permanent(Exception error)
    {
        if (error is PathTooLongException)
            return "La ruta es demasiado larga para el destino.";
        if (error is not IOException io)
            return null;

        var code = io.HResult;
        if (OperatingSystem.IsWindows())
        {
            if ((uint)code >> 16 != 0x8007) return null;
            return (code & 0xFFFF) switch
            {
                ErrorDiskFull or ErrorHandleDiskFull => DiskFull,
                ErrorFileTooLarge => TooLarge,
                ErrorInvalidName => "El nombre del fichero no es válido en el destino.",
                _ => null,
            };
        }

        return code switch
        {
            Enospc => DiskFull,
            Efbig => TooLarge,
            _ => null,
        };
    }

    public const string DiskFull = "No hay espacio en el destino.";
    public const string TooLarge = "El fichero es demasiado grande para el sistema de ficheros del destino.";
    public const string SourceChanged = "El origen cambió durante la copia.";
    public const string EmptyFile = "Fichero vacío (0 bytes): no se copia.";
}
